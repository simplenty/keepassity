// SPDX-License-Identifier: GPL-3.0-or-later
//! The C ABI surface: every extern C entry point.
//! Symbol names and signatures are the contract and must not change.

use super::*;

/// Returns the FFI main version.
#[no_mangle]
pub extern "C" fn kp_api_version() -> u32 {
    API_MAJOR
}

/// Borrowed last-error JSON (valid until the next call on this thread).
#[no_mangle]
pub extern "C" fn kp_last_error_json() -> *const c_char {
    LAST_ERROR.with(|slot| {
        slot.borrow()
            .as_ref()
            .map_or(std::ptr::null(), |error| error.as_ptr())
    })
}

/// Free a `char*` returned by this library.
#[no_mangle]
pub extern "C" fn kp_string_free(pointer: *mut c_char) {
    if pointer.is_null() {
        return;
    }
    unsafe {
        drop(CString::from_raw(pointer));
    }
}

/// Free a byte buffer returned by this library.
#[no_mangle]
pub extern "C" fn kp_buffer_free(pointer: *mut u8, len: usize) {
    if pointer.is_null() {
        return;
    }
    unsafe {
        let slice = std::ptr::slice_from_raw_parts_mut(pointer, len);
        drop(Box::from_raw(slice));
    }
}

/// Open a KDBX byte buffer; `opts_json` must contain `{"password":"..."}`.
#[no_mangle]
pub extern "C" fn kp_open(kdbx: *const u8, len: usize, opts_json: *const c_char) -> *mut KpHandle {
    match catch_unwind(AssertUnwindSafe(|| {
        if kdbx.is_null() {
            return Err(FfiError::invalid("KDBX buffer is null"));
        }
        let bytes = unsafe { std::slice::from_raw_parts(kdbx, len) };
        let password = options_password(opts_json)?;
        let database = open_database(bytes, &password)?;
        clear_last_error();
        Ok(Box::into_raw(Box::new(KpHandle {
            state: Mutex::new(HandleState {
                database: Some(database),
                password: Some(password),
                kdf_cache: None,
                dirty: false,
                baseline: SyncBaseline::default(),
                last_sync_unix: None,
                subscriber: None,
            }),
        })))
    })) {
        Ok(Ok(handle)) => handle,
        Ok(Err(error)) => {
            fail(error);
            std::ptr::null_mut()
        }
        Err(_) => {
            fail(FfiError::internal("panic in kp_open"));
            std::ptr::null_mut()
        }
    }
}

/// Lock and clear the decrypted database.
#[no_mangle]
pub extern "C" fn kp_lock(handle: *mut KpHandle) -> i32 {
    guarded(|| {
        match with_state(handle, |state| {
            state.database = None;
            state.password = None;
            state.kdf_cache = None;
            Ok(())
        }) {
            Ok(()) => success(),
            Err(error) => fail(error),
        }
    })
}

/// Close a handle and free its resources.
#[no_mangle]
pub extern "C" fn kp_close(handle: *mut KpHandle) -> i32 {
    guarded(|| {
        if handle.is_null() {
            return fail(FfiError::invalid("handle is null"));
        }
        unsafe {
            drop(Box::from_raw(handle));
        }
        success()
    })
}

/// Invoke one JSON command (`{"command":"...", ...}`).
#[no_mangle]
pub extern "C" fn kp_call(
    handle: *mut KpHandle,
    cmd_json: *const c_char,
    out_json: *mut *mut c_char,
) -> i32 {
    guarded(|| {
        if cmd_json.is_null() || out_json.is_null() {
            return fail(FfiError::invalid("command or output pointer is null"));
        }
        let text = match unsafe { CStr::from_ptr(cmd_json) }.to_str() {
            Ok(text) => text,
            Err(_) => return fail(FfiError::invalid("command JSON is not UTF-8")),
        };
        let command: Value = match serde_json::from_str(text) {
            Ok(command) => command,
            Err(_) => return fail(FfiError::invalid("command JSON is invalid")),
        };
        match with_state(handle, |state| dispatch(state, &command)) {
            Ok(json_text) => match CString::new(json_text) {
                Ok(value) => {
                    unsafe {
                        *out_json = value.into_raw();
                    }
                    success()
                }
                Err(_) => fail(FfiError::internal("result contains NUL")),
            },
            Err(error) => fail(error),
        }
    })
}

/// Save the current model as KDBX bytes.
#[no_mangle]
pub extern "C" fn kp_save(
    handle: *mut KpHandle,
    out_bytes: *mut *mut u8,
    out_len: *mut usize,
) -> i32 {
    guarded(|| {
        if out_bytes.is_null() || out_len.is_null() {
            return fail(FfiError::invalid("output pointers are null"));
        }
        match with_state(handle, |state| {
            let password = state.password.clone().ok_or_else(FfiError::locked)?;
            let cache = state.kdf_cache.take();
            let database = state.database.as_ref().ok_or_else(FfiError::locked)?;
            let (bytes, cache) = writer::write_model_cached(database, &password, cache.as_ref())
                .map_err(|_| FfiError::new("IoError", "cannot serialize the database"))?;
            // Verify the ciphertext before the caller can write it. The cache
            // makes this a decrypt/parse, not a second KDF run.
            writer::verify_written_with_cache(&bytes, &password, &cache)
                .map_err(|_| FfiError::new("IoError", "the saved database failed verification"))?;
            state.kdf_cache = Some(cache);
            set_buffer(out_bytes, out_len, bytes);
            Ok(())
        }) {
            Ok(()) => success(),
            Err(error) => fail(error),
        }
    })
}

pub(crate) fn set_buffer(out_bytes: *mut *mut u8, out_len: *mut usize, bytes: Vec<u8>) {
    let len = bytes.len();
    let boxed: Box<[u8]> = bytes.into_boxed_slice();
    let pointer = Box::into_raw(boxed) as *mut u8;
    unsafe {
        *out_bytes = pointer;
        *out_len = len;
    }
}

/// Validate that bytes decrypt to a KDBX database (no handle retained).
#[no_mangle]
pub extern "C" fn kp_verify(bytes: *const u8, len: usize, opts_json: *const c_char) -> i32 {
    guarded(|| {
        if bytes.is_null() {
            return fail(FfiError::invalid("KDBX buffer is null"));
        }
        let slice = unsafe { std::slice::from_raw_parts(bytes, len) };
        match options_password(opts_json).and_then(|password| open_database(slice, &password)) {
            Ok(_) => success(),
            Err(error) => fail(error),
        }
    })
}

/// Create a new empty KDBX 4.0 database. `opts_json` is
/// `{"password":"...","name":"...","preset":"keepass-classic|keepassxc|desktop|strong"}`
/// or `{"password":"...","name":"...","kdf":{"type":"argon2id","memory_mib":64,
/// "iterations":3,"parallelism":2}}`; without either KDF field the backend
/// default applies. Output is a caller-owned byte buffer.
#[no_mangle]
pub extern "C" fn kp_create_database(
    opts_json: *const c_char,
    out_bytes: *mut *mut u8,
    out_len: *mut usize,
) -> i32 {
    guarded(|| {
        if opts_json.is_null() || out_bytes.is_null() || out_len.is_null() {
            return fail(FfiError::invalid("options or output pointer is null"));
        }
        let text = match unsafe { CStr::from_ptr(opts_json) }.to_str() {
            Ok(text) => text,
            Err(_) => return fail(FfiError::invalid("options JSON is not UTF-8")),
        };
        let options: Value = match serde_json::from_str(text) {
            Ok(value) => value,
            Err(_) => return fail(FfiError::invalid("options JSON is invalid")),
        };
        let password = match options.get("password").and_then(Value::as_str) {
            Some(value) if !value.is_empty() => value,
            _ => return fail(FfiError::invalid("password is required")),
        };
        let name = options
            .get("name")
            .and_then(Value::as_str)
            .unwrap_or("keepassity");
        let kdf = if options.get("preset").is_some() || options.get("kdf").is_some() {
            match kdf_from_command(&options) {
                Ok(kdf) => Some(kdf),
                Err(error) => return fail(error),
            }
        } else {
            None
        };
        match keepassity_core::kdbx::writer::create_empty_with_kdf(name, password, kdf) {
            Ok(bytes) => {
                set_buffer(out_bytes, out_len, bytes);
                success()
            }
            Err(_) => fail(FfiError::new("IoError", "cannot create database")),
        }
    })
}

/// Decide the next sync action from remote metadata.
#[no_mangle]
pub extern "C" fn kp_sync_decide(
    handle: *mut KpHandle,
    remote_meta_json: *const c_char,
    local_dirty: i32,
    out_json: *mut *mut c_char,
) -> i32 {
    guarded(|| {
        if remote_meta_json.is_null() || out_json.is_null() {
            return fail(FfiError::invalid("metadata or output pointer is null"));
        }
        let text = match unsafe { CStr::from_ptr(remote_meta_json) }.to_str() {
            Ok(text) => text,
            Err(_) => return fail(FfiError::invalid("metadata JSON is not UTF-8")),
        };
        let remote: SyncRemoteMeta = match serde_json::from_str(text) {
            Ok(remote) => remote,
            Err(_) => return fail(FfiError::invalid("metadata JSON is invalid")),
        };
        match with_state(handle, |state| {
            state.dirty = local_dirty != 0;
            let mut sync_state = SyncState::new(state.baseline.clone());
            sync_state.local_dirty = state.dirty;
            let decision = sync_state.decide(&keepassity_core::sync::RemoteMeta {
                etag: remote.etag,
                size: remote.size,
                modified_unix: remote.modified_unix,
                sha256: None,
            });
            Ok(json!({
                "action": action_name(decision.action),
                "reason": decision.reason,
                "degraded": decision.degraded,
                "retry_after_ms": decision.retry_after_ms,
            })
            .to_string())
        }) {
            Ok(text) => match CString::new(text) {
                Ok(value) => {
                    unsafe {
                        *out_json = value.into_raw();
                    }
                    success()
                }
                Err(_) => fail(FfiError::internal("NUL in JSON")),
            },
            Err(error) => fail(error),
        }
    })
}

/// Download remote bytes, merge, write the merged result and return conflicts.
#[no_mangle]
pub extern "C" fn kp_sync_merge(
    handle: *mut KpHandle,
    remote: *const u8,
    len: usize,
    out_bytes: *mut *mut u8,
    out_len: *mut usize,
    conflicts_json: *mut *mut c_char,
) -> i32 {
    guarded(|| {
        if remote.is_null() || out_bytes.is_null() || out_len.is_null() || conflicts_json.is_null()
        {
            return fail(FfiError::invalid("argument pointer is null"));
        }
        let remote_bytes = unsafe { std::slice::from_raw_parts(remote, len) };
        match with_state(handle, |state| {
            let password = state.password.clone().ok_or_else(FfiError::locked)?;
            let remote_db = open_database(remote_bytes, &password)?;
            let merged = {
                let local = state.database.as_ref().ok_or_else(FfiError::locked)?;
                merge_for_sync(local, &remote_db)
            };
            let cache = state.kdf_cache.take();
            let (bytes, cache) =
                writer::write_model_cached(&merged.database, &password, cache.as_ref())
                    .map_err(|_| FfiError::new("IoError", "cannot serialize merged database"))?;
            writer::verify_written_with_cache(&bytes, &password, &cache)
                .map_err(|_| FfiError::new("IoError", "the merged database failed verification"))?;
            let conflicts: Vec<ConflictItem> =
                merged.conflicts.iter().map(ConflictItem::from).collect();
            let conflicts_text = serde_json::to_string(&conflicts)
                .map_err(|_| FfiError::internal("cannot serialize conflicts"))?;
            state.database = Some(merged.database);
            state.kdf_cache = Some(cache);
            state.dirty = true;
            set_buffer(out_bytes, out_len, bytes);
            unsafe {
                *conflicts_json = CString::new(conflicts_text)
                    .map_err(|_| FfiError::internal("NUL in conflicts JSON"))?
                    .into_raw();
            }
            Ok(())
        }) {
            Ok(()) => success(),
            Err(error) => fail(error),
        }
    })
}

/// Record a successful sync baseline.
#[no_mangle]
pub extern "C" fn kp_sync_commit(
    handle: *mut KpHandle,
    etag: *const c_char,
    content_sha256: *const c_char,
) -> i32 {
    guarded(|| {
        let result = (|| {
            let etag = c_string_opt(etag)?.filter(|value| !value.trim().is_empty());
            // A baseline without the content hash is not a baseline: the next
            // sync could not tell whether the remote or local copy changed and
            // would be free to overwrite the local database. Fail closed.
            let sha = c_string_opt(content_sha256)?
                .filter(|value| !value.trim().is_empty())
                .ok_or_else(|| {
                    FfiError::invalid("content SHA-256 is required for a sync baseline")
                })?;
            if sha.len() != 64 || !sha.bytes().all(|byte| byte.is_ascii_hexdigit()) {
                return Err(FfiError::invalid(
                    "content SHA-256 must be 64 hexadecimal characters",
                ));
            }
            with_state(handle, |state| {
                state.baseline = SyncBaseline {
                    etag,
                    sha256: Some(sha),
                    size: None,
                    modified_unix: None,
                };
                state.dirty = false;
                state.last_sync_unix = Some(now_unix());
                Ok(())
            })
        })();
        match result {
            Ok(()) => success(),
            Err(error) => fail(error),
        }
    })
}

/// Mark local state dirty (unsaved/unuploaded edits).
#[no_mangle]
pub extern "C" fn kp_sync_mark_dirty(handle: *mut KpHandle) -> i32 {
    guarded(|| {
        match with_state(handle, |state| {
            state.dirty = true;
            Ok(())
        }) {
            Ok(()) => success(),
            Err(error) => fail(error),
        }
    })
}

/// Subscribe to events (v1 stores the callback; close/unsubscribe first).
#[no_mangle]
pub extern "C" fn kp_subscribe(
    handle: *mut KpHandle,
    callback: KpEventCb,
    user: *mut c_void,
) -> i32 {
    guarded(|| {
        match with_state(handle, |state| {
            state.subscriber = Some(Subscriber {
                _callback: callback,
                _user: user,
            });
            Ok(())
        }) {
            Ok(()) => success(),
            Err(error) => fail(error),
        }
    })
}

/// Remove the event subscription.
#[no_mangle]
pub extern "C" fn kp_unsubscribe(handle: *mut KpHandle) -> i32 {
    guarded(|| {
        match with_state(handle, |state| {
            state.subscriber = None;
            Ok(())
        }) {
            Ok(()) => success(),
            Err(error) => fail(error),
        }
    })
}

pub(crate) fn c_string_opt(pointer: *const c_char) -> Result<Option<String>, FfiError> {
    if pointer.is_null() {
        return Ok(None);
    }
    unsafe { CStr::from_ptr(pointer) }
        .to_str()
        .map(|text| Some(text.to_string()))
        .map_err(|_| FfiError::invalid("argument is not UTF-8"))
}
