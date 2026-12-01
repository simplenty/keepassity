// SPDX-License-Identifier: GPL-3.0-or-later
//! C ABI surface (v1) for the WinUI shell and C harness.
//!
//! Rules: no panic across FFI, all returned pointers are freed by the caller
//! via `kp_string_free` / `kp_buffer_free`, ABI is additive-only.

// The C ABI intentionally exposes safe `extern "C"` functions taking raw
// pointers; validity is the caller's contract (nulls are checked defensively).
#![allow(clippy::not_unsafe_ptr_arg_deref)]

use keepassity_core::dto::{
    ConflictItem, EntryFull, EntrySummary, SyncRemoteMeta, TotpAlgorithm as DtoTotpAlgorithm,
    TotpConfig as DtoTotpConfig, TotpEncoder as DtoTotpEncoder,
};
use keepassity_core::kdbx::writer;
use keepassity_core::model::{
    xml_datetime_from_unix, Argon2Kind, Database, DeletedObject, Entry, Group, HistoryLimits,
    KdfPreset, KdfSettings, OuterCipher, OuterCompression, StringField, Times, Uuid,
};
use keepassity_core::sync::{local_hash, merge_for_sync, SyncActionKind, SyncBaseline, SyncState};
use keepassity_core::totp::fields as totp_fields;
use keepassity_core::totp::{
    base32_decode, base32_encode, generate_at, TotpAlgorithm as CoreTotpAlgorithm,
    TotpConfig as CoreTotpConfig, TotpEncoder as CoreTotpEncoder,
};
use serde_json::{json, Value};
use std::cell::RefCell;
use std::ffi::{c_char, c_void, CStr, CString};
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::sync::Mutex;
use std::time::{SystemTime, UNIX_EPOCH};

/// FFI main version (must match core API_MAJOR).
pub const API_MAJOR: u32 = keepassity_core::API_MAJOR;

/// Event callback type (v1).
pub type KpEventCb = Option<extern "C" fn(user: *mut c_void, event_json: *const c_char)>;

struct Subscriber {
    _callback: KpEventCb,
    _user: *mut c_void,
}

struct HandleState {
    database: Option<Database>,
    password: Option<String>,
    /// Transformed KDF key for the next save. Dropped on lock/close.
    kdf_cache: Option<keepassity_core::kdbx::writer::KdfCache>,
    dirty: bool,
    baseline: SyncBaseline,
    last_sync_unix: Option<i64>,
    subscriber: Option<Subscriber>,
}

/// Opaque handle passed to C callers.
pub struct KpHandle {
    state: Mutex<HandleState>,
}

struct FfiError {
    code: &'static str,
    message: String,
    retryable: bool,
}

impl FfiError {
    fn new(code: &'static str, message: impl Into<String>) -> Self {
        Self {
            code,
            message: message.into(),
            retryable: false,
        }
    }

    fn invalid(message: impl Into<String>) -> Self {
        Self::new("InvalidArgument", message)
    }

    fn not_found() -> Self {
        Self::new("NotFound", "item not found")
    }

    fn locked() -> Self {
        Self::new("Locked", "database is locked")
    }

    fn internal(message: impl Into<String>) -> Self {
        Self::new("Internal", message)
    }

    fn to_json(&self) -> String {
        json!({
            "code": self.code,
            "message": self.message,
            "retryable": self.retryable,
            "detail": Value::Null,
        })
        .to_string()
    }
}

thread_local! {
    static LAST_ERROR: RefCell<Option<CString>> = const { RefCell::new(None) };
}

fn set_last_error(error: &FfiError) {
    let text = error.to_json().replace('\0', "");
    LAST_ERROR.with(|slot| {
        *slot.borrow_mut() = CString::new(text).ok();
    });
}

fn clear_last_error() {
    LAST_ERROR.with(|slot| {
        *slot.borrow_mut() = None;
    });
}

fn fail(error: FfiError) -> i32 {
    set_last_error(&error);
    1
}

fn success() -> i32 {
    clear_last_error();
    0
}

fn guarded(function: impl FnOnce() -> i32) -> i32 {
    match catch_unwind(AssertUnwindSafe(function)) {
        Ok(code) => code,
        Err(_) => fail(FfiError::internal("panic caught at FFI boundary")),
    }
}

fn options_password(opts: *const c_char) -> Result<String, FfiError> {
    if opts.is_null() {
        return Err(FfiError::invalid("missing options JSON"));
    }
    let text = unsafe { CStr::from_ptr(opts) }
        .to_str()
        .map_err(|_| FfiError::invalid("options JSON is not UTF-8"))?;
    let value: Value =
        serde_json::from_str(text).map_err(|_| FfiError::invalid("options JSON is invalid"))?;
    value
        .get("password")
        .and_then(Value::as_str)
        .map(str::to_string)
        .ok_or_else(|| FfiError::invalid("options.password is required"))
}

fn open_database(bytes: &[u8], password: &str) -> Result<Database, FfiError> {
    keepassity_core::kdbx::reader::parse(bytes, password).map_err(|error| match error {
        keepassity_core::kdbx::reader::KdbxReadError::BadPassword => {
            FfiError::new("BadPassword", "incorrect master password")
        }
        keepassity_core::kdbx::reader::KdbxReadError::Corrupt(_) => {
            FfiError::new("CorruptDatabase", "the database file is damaged")
        }
        keepassity_core::kdbx::reader::KdbxReadError::Unsupported(_) => {
            FfiError::new("UnsupportedFormat", "unsupported database format")
        }
        keepassity_core::kdbx::reader::KdbxReadError::Header(_) => {
            FfiError::new("CorruptDatabase", "invalid database header")
        }
    })
}

fn with_state<R>(
    handle: *mut KpHandle,
    function: impl FnOnce(&mut HandleState) -> Result<R, FfiError>,
) -> Result<R, FfiError> {
    if handle.is_null() {
        return Err(FfiError::invalid("handle is null"));
    }
    let handle = unsafe { &*handle };
    let mut state = handle
        .state
        .lock()
        .map_err(|_| FfiError::internal("handle lock poisoned"))?;
    function(&mut state)
}

fn with_database<R>(
    state: &mut HandleState,
    function: impl FnOnce(&mut Database) -> Result<R, FfiError>,
) -> Result<R, FfiError> {
    state
        .database
        .as_mut()
        .ok_or_else(FfiError::locked)
        .and_then(function)
}

/// Run a mutating database command and mark the handle dirty on success.
fn with_database_dirty<R>(
    state: &mut HandleState,
    function: impl FnOnce(&mut Database) -> Result<R, FfiError>,
) -> Result<R, FfiError> {
    let result = {
        let database = state.database.as_mut().ok_or_else(FfiError::locked)?;
        function(database)?
    };
    state.dirty = true;
    Ok(result)
}

mod abi;
mod dispatch;
mod json_helpers;
mod model_helpers;
mod password;
#[cfg(test)]
mod tests;
mod totp_helpers;

// The modules are re-exported inside the crate so the ABI layer, the dispatcher
// and the tests share one flat namespace, exactly as the single file did. None
// of this is public API: the exported C symbols are the contract.
pub(crate) use dispatch::*;
pub(crate) use json_helpers::*;
pub(crate) use model_helpers::*;
pub(crate) use password::*;
pub(crate) use totp_helpers::*;
