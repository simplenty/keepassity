// SPDX-License-Identifier: GPL-3.0-or-later

use super::*;
use crate::model::{DeletedObject, Entry, StringField, Times};

fn uuid(byte: u8) -> Uuid {
    Uuid::from_bytes([byte; 16])
}

fn time(second: u8) -> String {
    format!("2026-10-25T10:00:{second:02}Z")
}

fn entry(byte: u8, title: &str, modified: u8, location: u8) -> Entry {
    let mut entry = Entry {
        uuid: uuid(byte),
        icon_id: 1,
        tags: vec!["tag".to_string()],
        times: Times {
            creation: time(1),
            last_modification: time(modified),
            last_access: time(modified),
            location_changed: time(location),
            ..Times::default()
        },
        ..Entry::default()
    };
    entry.strings.push(StringField {
        key: "Title".to_string(),
        value: title.to_string(),
        protected: false,
        unknown: Vec::new(),
    });
    entry
}

fn database(entries: Vec<Entry>) -> Database {
    Database {
        format_version: "4.0".to_string(),
        root: Group {
            uuid: uuid(1),
            name: "Root".to_string(),
            entries,
            ..Group::default()
        },
        ..Database::default()
    }
}

#[test]
fn same_database_is_idempotent() {
    let a = database(vec![entry(2, "one", 2, 2)]);
    let (result, report) = merge(&a, &a);
    assert_eq!(result, a);
    assert_eq!(report.conflicts, 0);
    assert_eq!(report.entries_added, 0);
}

#[test]
fn newer_entry_wins_and_loser_goes_to_history() {
    let local = database(vec![entry(2, "old", 2, 2)]);
    let remote = database(vec![entry(2, "new", 3, 2)]);
    let (result, report) = merge(&local, &remote);
    let merged = &result.root.entries[0];
    assert_eq!(merged.field("Title"), Some("new"));
    assert_eq!(report.entries_updated, 1);
    assert_eq!(merged.history.len(), 1);
    assert_eq!(merged.history[0].field("Title"), Some("old"));
}

#[test]
fn deleted_objects_prevent_resurrection() {
    let mut remote = database(vec![entry(2, "deleted", 3, 3)]);
    remote.deleted_objects = vec![DeletedObject {
        uuid: uuid(2),
        deletion_time: time(3),
    }];
    let local = database(vec![entry(2, "old", 1, 1)]);
    let (result, report) = merge(&local, &remote);
    assert!(result.root.entries.is_empty());
    assert_eq!(result.deleted_objects.len(), 1);
    assert!(report.deleted_skipped >= 1);
}

#[test]
fn newer_location_changed_decides_parent() {
    let entry_uuid = uuid(2);
    let mut local = database(vec![]);
    local.root.groups.push(Group {
        uuid: uuid(3),
        name: "A".to_string(),
        entries: vec![entry(2, "x", 2, 2)],
        ..Group::default()
    });
    let mut remote = database(vec![]);
    remote.root.groups.push(Group {
        uuid: uuid(4),
        name: "B".to_string(),
        entries: vec![entry(2, "x", 2, 5)],
        ..Group::default()
    });
    assert_eq!(entry_uuid, local.root.groups[0].entries[0].uuid);
    let (result, report) = merge(&local, &remote);
    let group_b = result
        .root
        .groups
        .iter()
        .find(|group| group.uuid == uuid(4))
        .expect("B");
    assert!(group_b.entries.iter().any(|entry| entry.uuid == entry_uuid));
    let group_a = result
        .root
        .groups
        .iter()
        .find(|group| group.uuid == uuid(3))
        .expect("A");
    assert!(group_a.entries.is_empty());
    assert_eq!(report.moved, 1);
}

#[test]
fn conflict_same_mtime_keeps_both_in_history() {
    let local = database(vec![entry(2, "left", 3, 2)]);
    let remote = database(vec![entry(2, "right", 3, 2)]);
    let (result, report) = merge(&local, &remote);
    assert_eq!(report.conflicts, 1);
    let merged = &result.root.entries[0];
    assert_eq!(merged.history.len(), 1);
}

#[test]
fn union_of_different_entries() {
    let local = database(vec![entry(2, "two", 2, 2)]);
    let remote = database(vec![entry(3, "three", 2, 2)]);
    let (result, report) = merge(&local, &remote);
    assert_eq!(result.root.entries.len(), 2);
    assert_eq!(report.entries_added, 2);
}

#[test]
fn merge_converges_without_duplicate_history() {
    let local = database(vec![entry(2, "old", 2, 2)]);
    let remote = database(vec![entry(2, "new", 3, 2)]);
    let (first, _) = merge(&local, &remote);
    let (second, report) = merge(&first, &remote);
    assert_eq!(first, second);
    assert_eq!(report.history_added, 0);
    assert_eq!(second.root.entries[0].history.len(), 1);
}

#[test]
fn commutativity_preserves_entries_and_parents() {
    let mut local = database(vec![entry(2, "shared", 2, 2)]);
    local.root.groups.push(Group {
        uuid: uuid(3),
        name: "A".to_string(),
        ..Group::default()
    });
    let mut remote = database(vec![entry(4, "remote-only", 2, 2)]);
    remote.root.groups.push(Group {
        uuid: uuid(5),
        name: "B".to_string(),
        ..Group::default()
    });
    let layout = |db: &Database| {
        let mut out = BTreeMap::new();
        fn walk(group: &Group, parent: Option<Uuid>, out: &mut BTreeMap<Uuid, Option<Uuid>>) {
            out.insert(group.uuid, parent);
            for entry in &group.entries {
                out.insert(entry.uuid, Some(group.uuid));
            }
            for child in &group.groups {
                walk(child, Some(group.uuid), out);
            }
        }
        walk(&db.root, None, &mut out);
        out
    };
    let (left, _) = merge(&local, &remote);
    let (right, _) = merge(&remote, &local);
    assert_eq!(layout(&left), layout(&right));
}

#[test]
fn deleted_group_subtree_is_removed() {
    let mut local = database(vec![]);
    local.root.groups.push(Group {
        uuid: uuid(3),
        name: "Doomed".to_string(),
        entries: vec![entry(2, "child", 2, 2)],
        ..Group::default()
    });
    let mut remote = database(vec![entry(9, "live", 2, 2)]);
    remote.deleted_objects.push(DeletedObject {
        uuid: uuid(3),
        deletion_time: time(3),
    });
    let (result, report) = merge(&local, &remote);
    assert!(!result.root.groups.iter().any(|group| group.uuid == uuid(3)));
    assert!(!result
        .root
        .entries
        .iter()
        .any(|entry| entry.uuid == uuid(2)));
    assert!(result
        .root
        .entries
        .iter()
        .any(|entry| entry.uuid == uuid(9)));
    assert!(report.deleted_skipped >= 2);
}
