// SPDX-License-Identifier: GPL-3.0-or-later
//! Shared fixtures and call helpers for the ABI tests.

use super::*;

pub(crate) fn fixture() -> Vec<u8> {
    std::fs::read(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../../tests/fixtures/keepass-rs/test_db_kdbx4_with_password_aes.kdbx"
    ))
    .expect("fixture")
}

pub(crate) fn open_fixture() -> *mut KpHandle {
    let bytes = fixture();
    let opts = CString::new(r#"{"password":"demopass"}"#).unwrap();
    let handle = kp_open(bytes.as_ptr(), bytes.len(), opts.as_ptr());
    assert!(!handle.is_null());
    handle
}

pub(crate) fn fixture_bytes(name: &str) -> Vec<u8> {
    std::fs::read(format!(
        "{}/../../tests/fixtures/keepass-rs/{name}",
        env!("CARGO_MANIFEST_DIR")
    ))
    .expect("fixture")
}

pub(crate) fn open_bytes(bytes: &[u8], password: &str) -> *mut KpHandle {
    let opts = CString::new(format!(r#"{{"password":"{password}"}}"#)).unwrap();
    let handle = kp_open(bytes.as_ptr(), bytes.len(), opts.as_ptr());
    assert!(!handle.is_null());
    handle
}

pub(crate) fn parse(json_text: &str) -> Value {
    serde_json::from_str(json_text).expect("valid command JSON")
}

/// Assert a command fails and return its error JSON.
pub(crate) fn call_error(handle: *mut KpHandle, command: &str) -> String {
    let command = CString::new(command).unwrap();
    let mut output = std::ptr::null_mut();
    assert_ne!(
        kp_call(handle, command.as_ptr(), &mut output),
        0,
        "command should fail: {command:?}"
    );
    assert!(output.is_null());
    let error = unsafe { CStr::from_ptr(kp_last_error_json()) }
        .to_str()
        .expect("error JSON")
        .to_string();
    assert!(!error.contains("demopass"), "error leaks the password");
    error
}

pub(crate) fn call(handle: *mut KpHandle, command: &str) -> String {
    let command = CString::new(command).unwrap();
    let mut output = std::ptr::null_mut();
    assert_eq!(kp_call(handle, command.as_ptr(), &mut output), 0);
    assert!(!output.is_null());
    let text = unsafe { CStr::from_ptr(output) }
        .to_str()
        .unwrap()
        .to_string();
    kp_string_free(output);
    text
}
