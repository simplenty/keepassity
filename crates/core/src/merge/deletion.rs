// SPDX-License-Identifier: GPL-3.0-or-later
//! Deletion resolution: explicit tombstones, inherited group deletions and the
//! per-entry conflict rules that decide whether a deletion wins or loses.

use super::*;

pub(crate) fn merge_deleted(local: &Database, remote: &Database) -> Vec<DeletedObject> {
    let mut deleted: Vec<DeletedObject> = Vec::new();
    for item in local
        .deleted_objects
        .iter()
        .chain(remote.deleted_objects.iter())
    {
        match deleted
            .iter()
            .position(|existing| existing.uuid == item.uuid)
        {
            Some(index) => {
                // A later deletion of the same object supersedes an earlier
                // record; the first record keeps its deterministic position.
                if timestamp(&item.deletion_time) > timestamp(&deleted[index].deletion_time) {
                    deleted[index] = item.clone();
                }
            }
            None => deleted.push(item.clone()),
        }
    }
    deleted
}

pub(crate) fn latest_deleted(database: &Database, uuid: Uuid) -> Option<&DeletedObject> {
    database
        .deleted_objects
        .iter()
        .filter(|item| item.uuid == uuid)
        .max_by_key(|item| timestamp(&item.deletion_time))
}

/// Carry group deletion times down both trees: an unchanged child of a deleted
/// group is covered by the parent's deletion time, but a child changed later
/// keeps its own (later) modification time and can survive.
pub(crate) fn inherit_group_deletions(
    side: &Side,
    deletion_times: &BTreeMap<Uuid, i64>,
    out: &mut BTreeMap<Uuid, i64>,
) {
    pub(crate) fn walk(
        side: &Side,
        uuid: Uuid,
        inherited: Option<i64>,
        deletion_times: &BTreeMap<Uuid, i64>,
        out: &mut BTreeMap<Uuid, i64>,
    ) {
        let own = deletion_times.get(&uuid).copied();
        let effective = match (inherited, own) {
            (Some(inherited), Some(own)) => Some(inherited.max(own)),
            (Some(time), None) | (None, Some(time)) => Some(time),
            (None, None) => None,
        };
        if let Some(time) = effective {
            out.entry(uuid)
                .and_modify(|known| *known = (*known).max(time))
                .or_insert(time);
        }
        for child in side.group_order.get(&uuid).into_iter().flatten() {
            walk(side, *child, effective, deletion_times, out);
        }
    }
    walk(side, side.root, None, deletion_times, out);
}

pub(crate) fn latest_entry_time(a: &Side, b: &Side, uuid: Uuid) -> i64 {
    let mut latest = i64::MIN;
    if let Some(entry) = a.entries.get(&uuid) {
        latest = latest.max(timestamp(&entry.times.last_modification));
    }
    if let Some(entry) = b.entries.get(&uuid) {
        latest = latest.max(timestamp(&entry.times.last_modification));
    }
    latest
}

pub(crate) fn latest_group_time(a: &Side, b: &Side, uuid: Uuid) -> i64 {
    let mut latest = i64::MIN;
    if let Some(group) = a.groups.get(&uuid) {
        latest = latest.max(timestamp(&group.times.last_modification));
    }
    if let Some(group) = b.groups.get(&uuid) {
        latest = latest.max(timestamp(&group.times.last_modification));
    }
    latest
}

/// The parent group after merging, decided by the latest `LocationChanged`.
/// This mirrors the layout rule used when the entry is attached.
pub(crate) fn choose_entry_parent(a: &Side, b: &Side, uuid: Uuid) -> Option<Uuid> {
    let local = a.entry_parent.get(&uuid).copied();
    let remote = b.entry_parent.get(&uuid).copied();
    match (local, remote) {
        (Some(local), Some(remote)) => {
            let local_time = a
                .entries
                .get(&uuid)
                .map(|entry| timestamp(&entry.times.location_changed))
                .unwrap_or(i64::MIN);
            let remote_time = b
                .entries
                .get(&uuid)
                .map(|entry| timestamp(&entry.times.location_changed))
                .unwrap_or(i64::MIN);
            if remote_time > local_time {
                Some(remote)
            } else {
                Some(local)
            }
        }
        (Some(local), None) => Some(local),
        (None, Some(remote)) => Some(remote),
        (None, None) => None,
    }
}

pub(crate) fn has_surviving_content(
    a: &Side,
    b: &Side,
    group: Uuid,
    entry_deleted: &BTreeSet<Uuid>,
    group_deleted: &BTreeSet<Uuid>,
) -> bool {
    [a, b].into_iter().any(|side| {
        side.entry_order
            .get(&group)
            .into_iter()
            .flatten()
            .any(|uuid| !entry_deleted.contains(uuid))
            || side
                .group_order
                .get(&group)
                .into_iter()
                .flatten()
                .any(|uuid| !group_deleted.contains(uuid))
    })
}

pub(crate) fn entry_deletion_conflict(
    uuid: Uuid,
    local: Option<&Entry>,
    remote: Option<&Entry>,
    local_deletion: Option<&DeletedObject>,
    remote_deletion: Option<&DeletedObject>,
) -> MergeConflict {
    let deleted_remotely = remote_deletion.is_some() && local.is_some() && local_deletion.is_none();
    let deleted_locally = local_deletion.is_some() && remote.is_some() && remote_deletion.is_none();
    let fields = if deleted_remotely {
        // A readable trace for the UI/log; never a field value.
        vec!["deleted remotely but modified locally".to_string()]
    } else if deleted_locally {
        vec!["deleted locally but modified remotely".to_string()]
    } else {
        vec!["modified after deletion".to_string()]
    };
    // Show the deletion event on the side that deleted the object and the edit
    // time on the side that kept it; a stale copy's timestamp would hide when
    // the deletion actually happened.
    let local_modified = if deleted_remotely {
        local
            .map(|entry| entry.times.last_modification.clone())
            .unwrap_or_default()
    } else if deleted_locally {
        local_deletion
            .map(|item| item.deletion_time.clone())
            .unwrap_or_default()
    } else {
        local
            .map(|entry| entry.times.last_modification.clone())
            .or_else(|| local_deletion.map(|item| item.deletion_time.clone()))
            .unwrap_or_default()
    };
    let remote_modified = if deleted_locally {
        remote
            .map(|entry| entry.times.last_modification.clone())
            .unwrap_or_default()
    } else if deleted_remotely {
        remote_deletion
            .map(|item| item.deletion_time.clone())
            .unwrap_or_default()
    } else {
        remote
            .map(|entry| entry.times.last_modification.clone())
            .or_else(|| remote_deletion.map(|item| item.deletion_time.clone()))
            .unwrap_or_default()
    };
    MergeConflict {
        uuid,
        kind: ConflictKind::Entry,
        local_modified,
        remote_modified,
        fields,
    }
}

pub(crate) fn group_deletion_conflict(
    uuid: Uuid,
    local: Option<&Group>,
    remote: Option<&Group>,
    local_deletion: Option<&DeletedObject>,
    remote_deletion: Option<&DeletedObject>,
) -> MergeConflict {
    let deleted_remotely = remote_deletion.is_some() && local.is_some() && local_deletion.is_none();
    let deleted_locally = local_deletion.is_some() && remote.is_some() && remote_deletion.is_none();
    let fields = if deleted_remotely {
        vec!["deleted remotely but modified locally".to_string()]
    } else if deleted_locally {
        vec!["deleted locally but modified remotely".to_string()]
    } else {
        vec!["modified after deletion".to_string()]
    };
    let local_modified = if deleted_remotely {
        local
            .map(|group| group.times.last_modification.clone())
            .unwrap_or_default()
    } else if deleted_locally {
        local_deletion
            .map(|item| item.deletion_time.clone())
            .unwrap_or_default()
    } else {
        local
            .map(|group| group.times.last_modification.clone())
            .or_else(|| local_deletion.map(|item| item.deletion_time.clone()))
            .unwrap_or_default()
    };
    let remote_modified = if deleted_locally {
        remote
            .map(|group| group.times.last_modification.clone())
            .unwrap_or_default()
    } else if deleted_remotely {
        remote_deletion
            .map(|item| item.deletion_time.clone())
            .unwrap_or_default()
    } else {
        remote
            .map(|group| group.times.last_modification.clone())
            .or_else(|| remote_deletion.map(|item| item.deletion_time.clone()))
            .unwrap_or_default()
    };
    MergeConflict {
        uuid,
        kind: ConflictKind::Group,
        local_modified,
        remote_modified,
        fields,
    }
}
