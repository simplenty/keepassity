// SPDX-License-Identifier: GPL-3.0-or-later
//! Model helpers: UUID parsing, lookups, field patches, flattening and
//! the recycle bin rules shared by several commands.

use super::*;

pub(crate) fn action_name(action: SyncActionKind) -> &'static str {
    match action {
        SyncActionKind::UpToDate => "up_to_date",
        SyncActionKind::Upload => "upload",
        SyncActionKind::Download => "download",
        SyncActionKind::DownloadAndMerge => "download_and_merge",
        SyncActionKind::Retry => "retry",
        SyncActionKind::Offline => "offline",
        SyncActionKind::Conflict => "conflict",
    }
}

pub(crate) fn parse_uuid_arg(command: &Value, key: &str) -> Result<Uuid, FfiError> {
    let text = command
        .get(key)
        .and_then(Value::as_str)
        .ok_or_else(|| FfiError::invalid(format!("{key} is required")))?;
    parse_uuid(text).ok_or_else(|| FfiError::invalid(format!("{key} is invalid")))
}

pub(crate) fn parse_uuid(text: &str) -> Option<Uuid> {
    let bytes = text.as_bytes();
    if bytes.len() != 32 {
        return None;
    }
    let mut out = [0u8; 16];
    for index in 0..16 {
        let high = (bytes[index * 2] as char).to_digit(16)?;
        let low = (bytes[index * 2 + 1] as char).to_digit(16)?;
        out[index] = (high * 16 + low) as u8;
    }
    Some(Uuid::from_bytes(out))
}

pub(crate) fn new_uuid() -> Uuid {
    let nanos = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|duration| duration.as_nanos())
        .unwrap_or(0);
    let mut bytes = [0u8; 16];
    bytes[..8].copy_from_slice(&(nanos as u64).to_le_bytes());
    bytes[8..12].copy_from_slice(&std::process::id().to_le_bytes());
    bytes[12..].copy_from_slice(&(nanos >> 64).to_le_bytes()[..4]);
    bytes[6] = (bytes[6] & 0x0f) | 0x40;
    bytes[8] = (bytes[8] & 0x3f) | 0x80;
    Uuid::from_bytes(bytes)
}

pub(crate) fn now_unix() -> i64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|duration| duration.as_secs() as i64)
        .unwrap_or(0)
}

pub(crate) fn touch(entry: &mut Entry, now: i64) {
    let text = xml_datetime_from_unix(now);
    entry.times.last_modification = text.clone();
    entry.times.last_access = text;
}

pub(crate) fn set_field(entry: &mut Entry, key: &str, value: &str, protected: bool) {
    if let Some(field) = entry.strings.iter_mut().find(|field| field.key == key) {
        field.value = value.to_string();
        // An existing protection flag is a property of the file, not of this
        // call: a generic update path must never turn a protected secret into
        // plaintext by passing `false`. New fields take the caller's default.
        return;
    }
    entry.strings.push(StringField {
        key: key.to_string(),
        value: value.to_string(),
        protected,
        unknown: Vec::new(),
    });
}

pub(crate) fn entry_from_fields(uuid: Uuid, fields: &serde_json::Map<String, Value>) -> Entry {
    let now = xml_datetime_from_unix(now_unix());
    let mut entry = Entry {
        uuid,
        times: Times {
            creation: now.clone(),
            last_modification: now.clone(),
            last_access: now.clone(),
            location_changed: now,
            ..Times::default()
        },
        ..Entry::default()
    };
    for (key, value) in fields {
        if let Some(text) = value.as_str() {
            let protected = key == "Password" || key == "otp" || key.starts_with("TimeOtp-");
            set_field(&mut entry, key, text, protected);
        }
    }
    entry
}

pub(crate) fn apply_patch(entry: &mut Entry, patch: &serde_json::Map<String, Value>) {
    for (key, value) in patch {
        if key == "tags" {
            entry.tags = value
                .as_array()
                .map(|values| {
                    values
                        .iter()
                        .filter_map(Value::as_str)
                        .map(str::to_string)
                        .collect()
                })
                .unwrap_or_default();
            continue;
        }
        match value {
            Value::Null => entry.strings.retain(|field| &field.key != key),
            // Existing fields keep their flag (see `set_field`); a field added
            // by a patch is unprotected by default. The create path is what
            // marks Password/OTP fields protected.
            Value::String(text) => set_field(entry, key, text, false),
            _ => {}
        }
    }
}

pub(crate) fn flatten_groups(database: &Database) -> Vec<Value> {
    fn walk(group: &Group, parent: Option<Uuid>, order: &mut usize, out: &mut Vec<Value>) {
        out.push(json!({
            "uuid": group.uuid.to_hex(),
            "parent_uuid": parent.map(|uuid| uuid.to_hex()),
            "name": group.name,
            "icon": group.icon_id,
            "order": *order,
        }));
        *order += 1;
        for child in &group.groups {
            walk(child, Some(group.uuid), order, out);
        }
    }
    let mut out = Vec::new();
    let mut order = 0;
    walk(&database.root, None, &mut order, &mut out);
    out
}

pub(crate) fn all_entries(database: &Database) -> Vec<(&Entry, Uuid)> {
    fn walk<'a>(group: &'a Group, out: &mut Vec<(&'a Entry, Uuid)>) {
        for entry in &group.entries {
            out.push((entry, group.uuid));
        }
        for child in &group.groups {
            walk(child, out);
        }
    }
    let mut out = Vec::new();
    walk(&database.root, &mut out);
    out
}

pub(crate) fn select_entries<'a>(
    database: &'a Database,
    group_uuid: Option<&str>,
    include_subgroups: bool,
) -> Vec<(&'a Entry, Uuid)> {
    let Some(text) = group_uuid else {
        return all_entries(database);
    };
    let Some(uuid) = parse_uuid(text) else {
        return Vec::new();
    };
    let Some(group) = find_group(database, uuid) else {
        return Vec::new();
    };
    let mut out = Vec::new();
    if include_subgroups {
        fn walk<'a>(group: &'a Group, out: &mut Vec<(&'a Entry, Uuid)>) {
            for entry in &group.entries {
                out.push((entry, group.uuid));
            }
            for child in &group.groups {
                walk(child, out);
            }
        }
        walk(group, &mut out);
    } else {
        for entry in &group.entries {
            out.push((entry, group.uuid));
        }
    }
    out
}

pub(crate) fn find_group(database: &Database, uuid: Uuid) -> Option<&Group> {
    fn walk(group: &Group, uuid: Uuid) -> Option<&Group> {
        if group.uuid == uuid {
            return Some(group);
        }
        group.groups.iter().find_map(|child| walk(child, uuid))
    }
    walk(&database.root, uuid)
}

pub(crate) fn find_group_mut(database: &mut Database, uuid: Uuid) -> Option<&mut Group> {
    fn walk(group: &mut Group, uuid: Uuid) -> Option<&mut Group> {
        if group.uuid == uuid {
            return Some(group);
        }
        group.groups.iter_mut().find_map(|child| walk(child, uuid))
    }
    walk(&mut database.root, uuid)
}

pub(crate) fn find_entry(database: &Database, uuid: Uuid) -> Option<(&Entry, Uuid)> {
    fn walk(group: &Group, uuid: Uuid) -> Option<(&Entry, Uuid)> {
        if let Some(entry) = group.entries.iter().find(|entry| entry.uuid == uuid) {
            return Some((entry, group.uuid));
        }
        group.groups.iter().find_map(|child| walk(child, uuid))
    }
    walk(&database.root, uuid)
}

pub(crate) fn find_entry_mut(database: &mut Database, uuid: Uuid) -> Option<(&mut Entry, Uuid)> {
    fn walk(group: &mut Group, uuid: Uuid) -> Option<(&mut Entry, Uuid)> {
        let parent = group.uuid;
        if let Some(index) = group.entries.iter().position(|entry| entry.uuid == uuid) {
            return Some((&mut group.entries[index], parent));
        }
        group.groups.iter_mut().find_map(|child| walk(child, uuid))
    }
    walk(&mut database.root, uuid)
}

pub(crate) fn remove_entry(group: &mut Group, uuid: Uuid) -> Option<(Entry, Uuid)> {
    let parent = group.uuid;
    if let Some(index) = group.entries.iter().position(|entry| entry.uuid == uuid) {
        return Some((group.entries.remove(index), parent));
    }
    for child in &mut group.groups {
        if let Some(found) = remove_entry(child, uuid) {
            return Some(found);
        }
    }
    None
}

pub(crate) fn remove_group(group: &mut Group, uuid: Uuid) -> Option<Group> {
    if let Some(index) = group.groups.iter().position(|child| child.uuid == uuid) {
        return Some(group.groups.remove(index));
    }
    for child in &mut group.groups {
        if let Some(found) = remove_group(child, uuid) {
            return Some(found);
        }
    }
    None
}

pub(crate) fn collect_group_tombstones(group: &Group, out: &mut Vec<Uuid>) {
    out.push(group.uuid);
    for entry in &group.entries {
        out.push(entry.uuid);
    }
    for child in &group.groups {
        collect_group_tombstones(child, out);
    }
}

/// True when `uuid` is `group` itself or somewhere in its subtree.
pub(crate) fn group_contains_uuid(group: &Group, uuid: Uuid) -> bool {
    group.uuid == uuid
        || group
            .groups
            .iter()
            .any(|child| group_contains_uuid(child, uuid))
}

/// Return the recycle-bin group, creating it when the database enables the
/// recycle bin but has no usable group UUID. A new database used to have a nil
/// UUID, so deleting an entry silently produced a permanent tombstone while the
/// UI promised a recycle bin.
pub(crate) fn ensure_recycle_bin(database: &mut Database) -> Option<Uuid> {
    if !database.meta.recycle_bin_enabled {
        return None;
    }
    if let Some(uuid) = database.meta.recycle_bin_uuid {
        if uuid != database.root.uuid && find_group(database, uuid).is_some() {
            return Some(uuid);
        }
    }
    // Adopt an existing group with KeePass's standard name instead of creating
    // a second one next to it.
    if let Some(uuid) = database
        .root
        .groups
        .iter()
        .find(|group| group.name == "Recycle Bin")
        .map(|group| group.uuid)
    {
        database.meta.recycle_bin_uuid = Some(uuid);
        return Some(uuid);
    }
    let uuid = new_uuid();
    let now = xml_datetime_from_unix(now_unix());
    database.meta.recycle_bin_uuid = Some(uuid);
    database.meta.recycle_bin_changed = Some(now.clone());
    database.root.groups.push(Group {
        uuid,
        name: "Recycle Bin".to_string(),
        icon_id: 43,
        times: Times {
            creation: now.clone(),
            last_modification: now.clone(),
            last_access: now.clone(),
            expiry: now.clone(),
            location_changed: now,
            ..Times::default()
        },
        is_expanded: false,
        ..Group::default()
    });
    Some(uuid)
}
