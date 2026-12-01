// SPDX-License-Identifier: GPL-3.0-or-later
//! The C ABI surface itself: open, version, list, save, error handling.

use super::*;

#[test]
pub(crate) fn error_json_is_sanitized_and_cleared() {
    let opts = CString::new(r#"{"password":"wrong"}"#).unwrap();
    let bytes = fixture();
    let handle = kp_open(bytes.as_ptr(), bytes.len(), opts.as_ptr());
    assert!(handle.is_null());
    let error = unsafe { CStr::from_ptr(kp_last_error_json()) }
        .to_str()
        .unwrap();
    assert!(error.contains("BadPassword"));
    assert!(!error.contains("wrong"));
    assert!(!error.contains("demopass"));
}

#[test]
pub(crate) fn open_version_list_save_and_diagnose() {
    let handle = open_fixture();
    let version: Value = serde_json::from_str(&call(handle, r#"{"command":"version"}"#)).unwrap();
    assert_eq!(version["api"], 1);
    let groups: Value =
        serde_json::from_str(&call(handle, r#"{"command":"list_groups"}"#)).unwrap();
    assert!(groups.as_array().is_some_and(|groups| !groups.is_empty()));
    let entries: Value =
        serde_json::from_str(&call(handle, r#"{"command":"list_entries"}"#)).unwrap();
    assert!(entries
        .as_array()
        .is_some_and(|entries| !entries.is_empty()));
    let diagnose: Value = serde_json::from_str(&call(handle, r#"{"command":"diagnose"}"#)).unwrap();
    assert!(diagnose["entries"].as_u64().unwrap() > 0);

    let mut saved = std::ptr::null_mut();
    let mut saved_len = 0usize;
    assert_eq!(kp_save(handle, &mut saved, &mut saved_len), 0);
    assert!(!saved.is_null() && saved_len > 0);
    let verify_opts = CString::new(r#"{"password":"demopass"}"#).unwrap();
    assert_eq!(kp_verify(saved, saved_len, verify_opts.as_ptr()), 0);
    kp_buffer_free(saved, saved_len);
    assert_eq!(kp_close(handle), 0);
}

#[test]
pub(crate) fn null_and_locked_paths_do_not_panic() {
    assert_ne!(kp_close(std::ptr::null_mut()), 0);
    assert_ne!(kp_lock(std::ptr::null_mut()), 0);
    let handle = open_fixture();
    assert_eq!(kp_lock(handle), 0);
    let command = CString::new(r#"{"command":"list_entries"}"#).unwrap();
    let mut output = std::ptr::null_mut();
    assert_ne!(kp_call(handle, command.as_ptr(), &mut output), 0);
    assert_eq!(kp_close(handle), 0);
}

#[test]
pub(crate) fn crud_and_totp_commands_smoke() {
    let handle = open_fixture();
    let groups: Value =
        serde_json::from_str(&call(handle, r#"{"command":"list_groups"}"#)).unwrap();
    let group_uuid = groups[0]["uuid"].as_str().unwrap().to_string();
    let create = format!(
        r#"{{"command":"create_entry","group_uuid":"{}","fields":{{"Title":"ffi-created","UserName":"u","Password":"p"}}}}"#,
        group_uuid
    );
    let created: Value = serde_json::from_str(&call(handle, &create)).unwrap();
    let entry_uuid = created["uuid"].as_str().unwrap().to_string();
    let get = format!(r#"{{"command":"get_entry","uuid":"{}"}}"#, entry_uuid);
    let full: Value = serde_json::from_str(&call(handle, &get)).unwrap();
    assert_eq!(full["title"], "ffi-created");
    let update = format!(
        r#"{{"command":"update_entry","uuid":"{}","patch":{{"Title":"ffi-updated"}}}}"#,
        entry_uuid
    );
    let _: Value = serde_json::from_str(&call(handle, &update)).unwrap();
    let set_totp = format!(
        r#"{{"command":"totp_set","uuid":"{}","config":{{"secret_base32":"JBSWY3DPEHPK3PXP","algorithm":"SHA1","digits":6,"period":30,"encoder":"totp"}}}}"#,
        entry_uuid
    );
    let _: Value = serde_json::from_str(&call(handle, &set_totp)).unwrap();
    let code = format!(
        r#"{{"command":"totp_code","uuid":"{}","at_unix":0}}"#,
        entry_uuid
    );
    let code: Value = serde_json::from_str(&call(handle, &code)).unwrap();
    assert_eq!(code["code"].as_str().unwrap().len(), 6);
    let delete_totp = format!(r#"{{"command":"totp_delete","uuid":"{}"}}"#, entry_uuid);
    let _: Value = serde_json::from_str(&call(handle, &delete_totp)).unwrap();
    let delete = format!(
        r#"{{"command":"delete_entry","uuid":"{}","permanent":true}}"#,
        entry_uuid
    );
    let _: Value = serde_json::from_str(&call(handle, &delete)).unwrap();
    assert_eq!(kp_close(handle), 0);
}
