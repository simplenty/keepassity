// SPDX-License-Identifier: GPL-3.0-or-later
//! Converting the core model into the backend types.

use super::*;

pub(crate) fn backend_uuid(uuid: Uuid) -> keepassxcr::Uuid {
    keepassxcr::Uuid::from_bytes(*uuid.as_bytes())
}

pub(crate) fn backend_timestamp(text: &str) -> Timestamp {
    Timestamp::parse(text).unwrap_or_else(Timestamp::now)
}

pub(crate) fn backend_times(times: &Times) -> BackendTimes {
    BackendTimes {
        creation: backend_timestamp(&times.creation),
        last_modification: backend_timestamp(&times.last_modification),
        last_access: backend_timestamp(&times.last_access),
        expiry: backend_timestamp(&times.expiry),
        expires: times.expires,
        usage_count: times.usage_count,
        location_changed: backend_timestamp(&times.location_changed),
    }
}

pub(crate) fn to_backend(db: &Database) -> BackendDatabase {
    let name = if db.meta.database_name.is_empty() {
        "keepassity".to_string()
    } else {
        db.meta.database_name.clone()
    };
    let mut backend = BackendDatabase::new(name);
    backend
        .meta_mut()
        .set_description(db.meta.database_description.clone());
    backend
        .meta_mut()
        .set_recycle_bin_enabled(db.meta.recycle_bin_enabled);
    backend.meta_mut().set_history_limits(BackendHistoryLimits {
        max_items: db
            .meta
            .history_max_items
            .clamp(i32::MIN as i64, i32::MAX as i64) as i32,
        max_size: db.meta.history_max_size,
    });
    for extra in meta_extra(&db.meta) {
        backend.meta_mut().extra_mut().push(extra);
    }
    for icon in &db.meta.custom_icons {
        backend
            .meta_mut()
            .custom_icons_mut()
            .push(custom_icon_element(icon));
    }
    if let Some(uuid) = db.meta.recycle_bin_uuid {
        let changed = db
            .meta
            .recycle_bin_changed
            .as_deref()
            .filter(|text| !text.is_empty())
            .map(backend_timestamp)
            .unwrap_or_else(Timestamp::now);
        backend
            .meta_mut()
            .load_recycle_bin(Some(backend_uuid(uuid)), changed);
    }
    for item in &db.deleted_objects {
        backend.deleted_objects_mut().push(BackendDeletedObject {
            uuid: backend_uuid(item.uuid),
            deletion_time: backend_timestamp(&item.deletion_time),
        });
    }
    let root = backend.root_mut();
    fill_backend_group(root, &db.root);
    backend
}

pub(crate) fn fill_backend_group(backend: &mut BackendGroup, group: &Group) {
    backend.set_uuid(backend_uuid(group.uuid));
    backend.set_name(group.name.clone());
    backend.set_tags(group.tags.join(";"));
    *backend.times_mut() = backend_times(&group.times);
    backend.set_previous_parent_group(group.previous_parent_group.map(backend_uuid));
    for extra in group_extra(group) {
        backend.extra_mut().push(extra);
    }
    for entry in &group.entries {
        backend.entries_mut().push(to_backend_entry(entry));
    }
    for child in &group.groups {
        let mut target = BackendGroup::with_uuid(backend_uuid(child.uuid), child.name.clone());
        fill_backend_group(&mut target, child);
        backend.groups_mut().push(target);
    }
}

pub(crate) fn to_backend_entry(entry: &Entry) -> BackendEntry {
    let mut backend = BackendEntry::with_uuid(
        backend_uuid(entry.uuid),
        entry.field("Title").unwrap_or("").to_string(),
    );
    backend.set_username(entry.field("UserName").unwrap_or("").to_string());
    backend.set_password(entry.field("Password").unwrap_or("").to_string().into());
    backend.set_url(entry.field("URL").unwrap_or("").to_string());
    backend.set_notes(entry.field("Notes").unwrap_or("").to_string());
    backend.set_tags(&entry.tags.join(";"));
    *backend.times_mut() = backend_times(&entry.times);
    backend.set_previous_parent_group(entry.previous_parent_group.map(backend_uuid));
    for extra in entry_extra(entry) {
        backend.extra_mut().push(extra);
    }
    for field in &entry.strings {
        if matches!(
            field.key.as_str(),
            "Title" | "UserName" | "Password" | "URL" | "Notes"
        ) {
            if field.protected {
                backend.set_protected(&field.key, true);
            }
            continue;
        }
        backend.set_custom_field(field.key.clone(), field.value.clone(), field.protected);
    }
    for binary in &entry.binaries {
        backend
            .attachments_mut()
            .push(BackendAttachment::with_protection(
                binary.key.clone(),
                binary.value.clone(),
                binary.protected,
            ));
    }
    for history in &entry.history {
        backend.history_mut().push(to_backend_entry(history));
    }
    backend
}
