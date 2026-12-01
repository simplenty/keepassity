// SPDX-License-Identifier: GPL-3.0-or-later
//! Sync merge/commit, save fidelity, KDF and database settings.

use super::*;

pub(crate) fn sync_merge_to_vec(handle: *mut KpHandle, remote: &[u8]) -> Vec<u8> {
    let mut bytes = std::ptr::null_mut();
    let mut len = 0usize;
    let mut conflicts = std::ptr::null_mut();
    assert_eq!(
        kp_sync_merge(
            handle,
            remote.as_ptr(),
            remote.len(),
            &mut bytes,
            &mut len,
            &mut conflicts
        ),
        0
    );
    if !conflicts.is_null() {
        kp_string_free(conflicts);
    }
    let copy = unsafe { std::slice::from_raw_parts(bytes, len) }.to_vec();
    kp_buffer_free(bytes, len);
    copy
}

#[test]
pub(crate) fn save_keeps_the_source_kdbx_header() {
    let direct = keepassity_core::kdbx::reader::parse(&fixture(), "demopass").unwrap();
    let source_version = direct.format_version.clone();
    let handle = open_fixture();
    let mut bytes = std::ptr::null_mut();
    let mut len = 0usize;
    assert_eq!(kp_save(handle, &mut bytes, &mut len), 0);
    let saved = unsafe { std::slice::from_raw_parts(bytes, len) };
    let database =
        keepassity_core::kdbx::reader::parse(saved, "demopass").expect("saved file reads");
    let header = database.outer.expect("saved file keeps its header");
    let version = header.version.clone();
    let kdf = header.kdf.clone();
    assert_eq!(version, source_version, "kdf={kdf:?}");
    assert!(
        matches!(
            header.kdf,
            Some(keepassity_core::model::KdfSettings::Aes { .. })
        ),
        "the AES-KDF fixture must not be rewritten as Argon2id"
    );
    kp_buffer_free(bytes, len);
    assert_eq!(kp_close(handle), 0);
}

#[test]
pub(crate) fn repeated_saves_reuse_the_cached_kdf_and_stay_readable() {
    let handle = open_fixture();
    let first = save_to_vec(handle);
    let second = save_to_vec(handle);
    assert_ne!(
        first, second,
        "a save must still use a fresh master seed/IV"
    );
    keepassity_core::kdbx::reader::parse(&first, "demopass").expect("first save reads");
    keepassity_core::kdbx::reader::parse(&second, "demopass").expect("second save reads");
    assert_eq!(kp_close(handle), 0);
}

pub(crate) fn save_to_vec(handle: *mut KpHandle) -> Vec<u8> {
    let mut bytes = std::ptr::null_mut();
    let mut len = 0usize;
    assert_eq!(kp_save(handle, &mut bytes, &mut len), 0);
    let copy = unsafe { std::slice::from_raw_parts(bytes, len) }.to_vec();
    kp_buffer_free(bytes, len);
    copy
}

#[test]
pub(crate) fn api_version_matches_core() {
    assert_eq!(kp_api_version(), keepassity_core::API_MAJOR);
}

#[test]
pub(crate) fn sync_commit_rejects_an_incomplete_baseline() {
    let handle = open_fixture();
    // A null/null commit used to succeed and clear the dirty flag, which let
    // the next sync overwrite local edits without a baseline.
    assert_ne!(
        kp_sync_commit(handle, std::ptr::null(), std::ptr::null()),
        0
    );
    let empty_etag = CString::new("").unwrap();
    assert_ne!(
        kp_sync_commit(handle, empty_etag.as_ptr(), std::ptr::null()),
        0
    );
    let short_sha = CString::new("abc").unwrap();
    assert_ne!(
        kp_sync_commit(handle, std::ptr::null(), short_sha.as_ptr()),
        0
    );
    let valid_sha = CString::new("a".repeat(64)).unwrap();
    assert_eq!(
        kp_sync_commit(handle, std::ptr::null(), valid_sha.as_ptr()),
        0
    );
    assert_eq!(kp_close(handle), 0);
}

pub(crate) fn header_kdf(bytes: &[u8]) -> keepassity_core::model::KdfSettings {
    keepassity_core::kdbx::reader::parse(bytes, "demopass")
        .expect("the saved database reads")
        .outer
        .expect("KDBX 4 header")
        .kdf
        .expect("header carries a KDF")
}

#[test]
pub(crate) fn database_info_reports_the_kdf_the_file_carries() {
    let handle = open_fixture();
    let info = parse(&call(handle, r#"{"command":"database_info"}"#));
    assert!(
        info["format_version"] == "4.0" || info["format_version"] == "4.1",
        "unexpected version: {}",
        info["format_version"]
    );
    assert_eq!(info["kdf"]["type"], "aes-kdf");
    assert_eq!(info["kdf"]["mobile_safe"], true);
    assert_eq!(kp_close(handle), 0);
}

#[test]
pub(crate) fn set_kdf_reaches_the_saved_header_even_after_a_cached_save() {
    let handle = open_fixture();
    // The first save fills the KDF cache with the source parameters; the
    // backend would reuse them for the next save unless set_kdf drops them.
    let before = save_to_vec(handle);
    let info = parse(&call(
        handle,
        r#"{"command":"set_kdf","preset":"keepassxc"}"#,
    ));
    assert_eq!(info["kdf"]["type"], "argon2id");
    assert_eq!(info["kdf"]["memory_mib"], 64);

    let after = save_to_vec(handle);
    match header_kdf(&after) {
        keepassity_core::model::KdfSettings::Argon2 {
            memory_kib,
            iterations,
            ..
        } => {
            assert_eq!(memory_kib, 64 * 1024);
            assert_eq!(iterations, 3);
        }
        other => panic!("expected the requested Argon2id, got {other:?}"),
    }
    assert!(
        matches!(
            header_kdf(&before),
            keepassity_core::model::KdfSettings::Aes { .. }
        ),
        "the first save must still carry the source KDF"
    );
    assert_eq!(kp_close(handle), 0);
}

#[test]
pub(crate) fn set_kdf_accepts_exact_values() {
    let handle = open_fixture();
    // The desktop app restores an earlier copy's parameters by sending the
    // values it read back, so the exact-object shape is part of the contract.
    let info = parse(&call(
        handle,
        r#"{"command":"set_kdf","kdf":{"type":"argon2id","memory_mib":32,"iterations":2,"parallelism":2,"rounds":0}}"#,
    ));
    assert_eq!(info["kdf"]["memory_mib"], 32);
    assert_eq!(info["kdf"]["iterations"], 2);

    let saved = save_to_vec(handle);
    match header_kdf(&saved) {
        keepassity_core::model::KdfSettings::Argon2 {
            memory_kib,
            iterations,
            parallelism,
            ..
        } => {
            assert_eq!(memory_kib, 32 * 1024);
            assert_eq!(iterations, 2);
            assert_eq!(parallelism, 2);
        }
        other => panic!("expected the exact Argon2 settings, got {other:?}"),
    }
    assert_eq!(kp_close(handle), 0);
}

#[test]
pub(crate) fn set_database_settings_rejects_an_out_of_range_history() {
    let handle = open_fixture();
    let error = call_error(
        handle,
        r#"{"command":"set_database_settings","history_max_items":100000}"#,
    );
    assert!(error.contains("history_max_items"), "unexpected: {error}");
    assert_eq!(kp_close(handle), 0);
}

#[test]
pub(crate) fn database_info_reports_identity_and_settings_round_trip() {
    let handle = open_fixture();
    let info = parse(&call(handle, r#"{"command":"database_info"}"#));
    assert_eq!(
        info["vault_uuid"].as_str().map(str::len),
        Some(32),
        "the root-group UUID identifies the database"
    );
    let before = parse(&call(handle, r#"{"command":"database_settings"}"#));
    assert!(before["history_max_items"].is_number());

    let changed = parse(&call(
        handle,
        r#"{"command":"set_database_settings","recycle_bin_enabled":false,"history_max_items":25}"#,
    ));
    assert_eq!(changed["recycle_bin_enabled"], false);
    assert_eq!(changed["history_max_items"], 25);

    let saved = save_to_vec(handle);
    let reopened =
        keepassity_core::kdbx::reader::parse(&saved, "demopass").expect("the saved database opens");
    assert!(!reopened.meta.recycle_bin_enabled);
    assert_eq!(reopened.meta.history_max_items, 25);
    assert_eq!(kp_close(handle), 0);
}

#[test]
pub(crate) fn set_kdf_rejects_extreme_custom_parameters() {
    let handle = open_fixture();
    let error = call_error(
        handle,
        r#"{"command":"set_kdf","kdf":{"type":"argon2id","memory_mib":4096,"iterations":1,"parallelism":1}}"#,
    );
    assert!(error.contains("Argon2 memory"), "unexpected error: {error}");
    assert_eq!(kp_close(handle), 0);
}
