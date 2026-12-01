// SPDX-License-Identifier: GPL-3.0-or-later
//! Recycle-bin and tombstone semantics for entries and groups.

use super::*;

#[test]
pub(crate) fn deleting_an_entry_creates_and_uses_the_recycle_bin() {
    let options = CString::new(r#"{"password":"recycle-pass","name":"recycle"}"#).unwrap();
    let mut saved = std::ptr::null_mut();
    let mut saved_len = 0usize;
    assert_eq!(
        kp_create_database(options.as_ptr(), &mut saved, &mut saved_len),
        0
    );
    let bytes = unsafe { std::slice::from_raw_parts(saved, saved_len) }.to_vec();
    kp_buffer_free(saved, saved_len);
    let handle = open_bytes(&bytes, "recycle-pass");

    let groups: Value =
        serde_json::from_str(&call(handle, r#"{"command":"list_groups"}"#)).unwrap();
    let root = groups[0]["uuid"].as_str().unwrap();
    let uuid = create_entry_in(handle, root, r#"{"Title":"delete-me","Password":"p"}"#);
    let deleted: Value = serde_json::from_str(&call(
        handle,
        &format!(r#"{{"command":"delete_entry","uuid":"{uuid}"}}"#),
    ))
    .unwrap();
    assert_eq!(deleted["recycled"], true);

    let groups: Value =
        serde_json::from_str(&call(handle, r#"{"command":"list_groups"}"#)).unwrap();
    let recycle = groups
        .as_array()
        .unwrap()
        .iter()
        .find(|group| group["name"] == "Recycle Bin")
        .expect("a recycle-bin group must be created");
    let recycle_uuid = recycle["uuid"].as_str().unwrap();
    let entries: Value = serde_json::from_str(&call(
        handle,
        &format!(
            r#"{{"command":"list_entries","group_uuid":"{recycle_uuid}","include_subgroups":true}}"#
        ),
    ))
    .unwrap();
    assert!(
        entries
            .as_array()
            .unwrap()
            .iter()
            .any(|entry| entry["uuid"] == uuid.as_str()),
        "the deleted entry must live in the recycle bin"
    );
    assert_eq!(kp_close(handle), 0);
}

#[test]
pub(crate) fn permanent_entry_deletion_still_uses_a_tombstone() {
    let handle = open_fixture();
    let groups: Value =
        serde_json::from_str(&call(handle, r#"{"command":"list_groups"}"#)).unwrap();
    let root = groups[0]["uuid"].as_str().unwrap();
    let uuid = create_entry_in(handle, root, r#"{"Title":"gone","Password":"p"}"#);
    let deleted: Value = serde_json::from_str(&call(
        handle,
        &format!(r#"{{"command":"delete_entry","uuid":"{uuid}","permanent":true}}"#),
    ))
    .unwrap();
    assert_eq!(deleted["recycled"], false);
    let full = call_error(
        handle,
        &format!(r#"{{"command":"get_entry","uuid":"{uuid}"}}"#),
    );
    assert!(full.contains("NotFound"), "unexpected error: {full}");
    assert_eq!(kp_close(handle), 0);
}

#[test]
pub(crate) fn deleting_a_group_recycles_the_whole_subtree() {
    let handle = open_fixture();
    let groups: Value =
        serde_json::from_str(&call(handle, r#"{"command":"list_groups"}"#)).unwrap();
    let root = groups[0]["uuid"].as_str().unwrap();
    let created: Value = serde_json::from_str(&call(
        handle,
        &format!(r#"{{"command":"create_group","parent_uuid":"{root}","name":"team"}}"#),
    ))
    .unwrap();
    let group_uuid = created["uuid"].as_str().unwrap();
    let entry_uuid = create_entry_in(handle, group_uuid, r#"{"Title":"inside","Password":"p"}"#);

    let deleted: Value = serde_json::from_str(&call(
        handle,
        &format!(r#"{{"command":"delete_group","uuid":"{group_uuid}"}}"#),
    ))
    .unwrap();
    assert_eq!(deleted["recycled"], true);

    let groups: Value =
        serde_json::from_str(&call(handle, r#"{"command":"list_groups"}"#)).unwrap();
    let recycle = groups
        .as_array()
        .unwrap()
        .iter()
        .find(|group| group["name"] == "Recycle Bin")
        .expect("a recycle-bin group must be created");
    let recycle_uuid = recycle["uuid"].as_str().unwrap();
    let recycled = groups
        .as_array()
        .unwrap()
        .iter()
        .find(|group| group["name"] == "team")
        .expect("the deleted group must still exist");
    assert_eq!(recycled["parent_uuid"].as_str(), Some(recycle_uuid));
    let recycled_uuid = recycled["uuid"].as_str().unwrap();
    let entries: Value = serde_json::from_str(&call(
            handle,
            &format!(
                r#"{{"command":"list_entries","group_uuid":"{recycled_uuid}","include_subgroups":true}}"#
            ),
        ))
        .unwrap();
    assert!(entries
        .as_array()
        .unwrap()
        .iter()
        .any(|entry| entry["uuid"] == entry_uuid.as_str()));
    assert_eq!(kp_close(handle), 0);
}

#[test]
pub(crate) fn permanent_group_deletion_removes_the_subtree() {
    let handle = open_fixture();
    let groups: Value =
        serde_json::from_str(&call(handle, r#"{"command":"list_groups"}"#)).unwrap();
    let root = groups[0]["uuid"].as_str().unwrap();
    let created: Value = serde_json::from_str(&call(
        handle,
        &format!(r#"{{"command":"create_group","parent_uuid":"{root}","name":"gone"}}"#),
    ))
    .unwrap();
    let group_uuid = created["uuid"].as_str().unwrap();
    let entry_uuid = create_entry_in(handle, group_uuid, r#"{"Title":"gone","Password":"p"}"#);
    let deleted: Value = serde_json::from_str(&call(
        handle,
        &format!(r#"{{"command":"delete_group","uuid":"{group_uuid}","permanent":true}}"#),
    ))
    .unwrap();
    assert_eq!(deleted["recycled"], false);
    let error = call_error(
        handle,
        &format!(r#"{{"command":"get_entry","uuid":"{entry_uuid}"}}"#),
    );
    assert!(error.contains("NotFound"), "unexpected error: {error}");
    assert_eq!(kp_close(handle), 0);
}

#[test]
pub(crate) fn recycled_group_stays_in_the_recycle_bin_through_a_merge() {
    let handle = open_fixture();
    let groups: Value =
        serde_json::from_str(&call(handle, r#"{"command":"list_groups"}"#)).unwrap();
    let root = groups[0]["uuid"].as_str().unwrap();
    let created: Value = serde_json::from_str(&call(
        handle,
        &format!(r#"{{"command":"create_group","parent_uuid":"{root}","name":"merge-team"}}"#),
    ))
    .unwrap();
    let group_uuid: Uuid = created["uuid"].as_str().unwrap().parse().unwrap();
    let entry_uuid = create_entry_in(
        handle,
        created["uuid"].as_str().unwrap(),
        r#"{"Title":"merged-inside","Password":"p"}"#,
    );
    let entry_uuid: Uuid = entry_uuid.parse().unwrap();

    // The remote copy still has the group at its original place; the local
    // copy moved it into the recycle bin. A merge must keep the newer
    // location instead of resurrecting the old parent.
    let remote = save_to_vec(handle);
    let deleted: Value = serde_json::from_str(&call(
        handle,
        &format!(
            r#"{{"command":"delete_group","uuid":"{}"}}"#,
            group_uuid.to_hex()
        ),
    ))
    .unwrap();
    assert_eq!(deleted["recycled"], true);

    let merged = sync_merge_to_vec(handle, &remote);
    let database = keepassity_core::kdbx::reader::parse(&merged, "demopass").expect("merged reads");
    let recycle_uuid = database
        .meta
        .recycle_bin_uuid
        .expect("merged database keeps a recycle bin");
    let recycle = find_group(&database, recycle_uuid).expect("recycle bin exists");
    assert!(
        recycle.groups.iter().any(|group| group.uuid == group_uuid),
        "the deleted group must stay under the recycle bin"
    );
    let (entry, parent) = find_entry(&database, entry_uuid).expect("entry survives merge");
    assert_eq!(
        entry
            .strings
            .iter()
            .find(|field| field.key == "Title")
            .map(|field| field.value.as_str()),
        Some("merged-inside")
    );
    assert_eq!(parent, group_uuid);
    assert_eq!(kp_close(handle), 0);
}
