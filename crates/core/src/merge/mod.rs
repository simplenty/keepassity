// SPDX-License-Identifier: GPL-3.0-or-later
//! Two-database merge (KeePass semantics; no three-way base snapshot).
//!
//! Five elements: UUID, LastModificationTime, History, DeletedObjects and
//! LocationChanged. The newer entry/group wins; the losing snapshot goes to
//! `History`; deleted UUIDs never resurrect; a newer LocationChanged decides
//! the parent group. The output is deterministic and does not mutate inputs.

use crate::model::{AutoType, Database, DeletedObject, Entry, Group, HistoryLimits, Times, Uuid};
use std::collections::{BTreeMap, BTreeSet};

/// What kind of object conflicts.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum ConflictKind {
    /// Entry conflict.
    Entry,
    /// Group conflict.
    Group,
}

/// One conflict item for the three-way UI and sync status.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct MergeConflict {
    /// Conflicting object UUID.
    pub uuid: Uuid,
    /// Entry or group.
    pub kind: ConflictKind,
    /// Local LastModificationTime text.
    pub local_modified: String,
    /// Remote LastModificationTime text.
    pub remote_modified: String,
    /// Differing field names (`Title`, `Tags`, ...).
    pub fields: Vec<String>,
}

/// Merge counters for sync status / logs. No secret values.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct MergeReport {
    /// Entries present only in one side.
    pub entries_added: usize,
    /// Groups present only in one side.
    pub groups_added: usize,
    /// Entries whose content was replaced by the newer side.
    pub entries_updated: usize,
    /// Groups whose content was replaced by the newer side.
    pub groups_updated: usize,
    /// Older snapshots appended to History.
    pub history_added: usize,
    /// Entries/groups skipped because of DeletedObjects.
    pub deleted_skipped: usize,
    /// Same-mtime content conflicts (winner is deterministic; loser kept in History).
    pub conflicts: usize,
    /// Conflict details for the three-way UI.
    pub conflict_items: Vec<MergeConflict>,
    /// Entries whose parent group changed.
    pub moved: usize,
}

/// Merge `remote` into `local` and return the result plus a report.
pub fn merge(local: &Database, remote: &Database) -> (Database, MergeReport) {
    let a = index(local);
    let b = index(remote);
    let mut report = MergeReport::default();
    // The database that receives the merge owns the history retention policy.
    let limits = HistoryLimits::from_meta(&local.meta);

    // Deletion records are a union by UUID; when either side has several
    // records for the same object, the latest deletion wins. The root group is
    // never deletable, even if a corrupt remote says so.
    let mut deleted = merge_deleted(local, remote);
    deleted.retain(|item| item.uuid != a.root && item.uuid != b.root);
    let mut deletion_times: BTreeMap<Uuid, i64> = BTreeMap::new();
    for item in &deleted {
        let time = timestamp(&item.deletion_time);
        deletion_times
            .entry(item.uuid)
            .and_modify(|known| *known = (*known).max(time))
            .or_insert(time);
    }

    let all_group_uuids: BTreeSet<Uuid> = a.groups.keys().chain(b.groups.keys()).copied().collect();
    let all_entry_uuids: BTreeSet<Uuid> =
        a.entries.keys().chain(b.entries.keys()).copied().collect();

    // A deleted group also covers its subtree. Carry the latest deletion time
    // down each side's tree so an unchanged child is removed with its parent,
    // while a child changed after the deletion can still survive.
    let mut group_deletion_times: BTreeMap<Uuid, i64> = BTreeMap::new();
    inherit_group_deletions(&a, &deletion_times, &mut group_deletion_times);
    inherit_group_deletions(&b, &deletion_times, &mut group_deletion_times);

    // Only an object that was not modified after the deletion may be removed.
    // A newer local/remote edit wins and is surfaced as a conflict, so the user
    // can see that one side deleted data the other side had modified.
    let mut entry_deleted: BTreeSet<Uuid> = BTreeSet::new();
    for uuid in &all_entry_uuids {
        let modified = latest_entry_time(&a, &b, *uuid);
        let parent = choose_entry_parent(&a, &b, *uuid);
        let own = deletion_times.get(uuid).copied();
        let inherited = parent
            .and_then(|parent| group_deletion_times.get(&parent))
            .copied();
        let effective = match (own, inherited) {
            (Some(own), Some(inherited)) => Some(own.max(inherited)),
            (Some(time), None) | (None, Some(time)) => Some(time),
            (None, None) => None,
        };
        let Some(effective) = effective else {
            continue;
        };
        if modified <= effective {
            entry_deleted.insert(*uuid);
            report.deleted_skipped += 1;
            continue;
        }
        if own.is_some() {
            report.conflicts += 1;
            report.conflict_items.push(entry_deletion_conflict(
                *uuid,
                a.entries.get(uuid),
                b.entries.get(uuid),
                latest_deleted(local, *uuid),
                latest_deleted(remote, *uuid),
            ));
        }
    }

    // Groups are decided to a fixed point, deepest last: a group can only be
    // deleted when nothing inside it survives (a newer entry, a newer subgroup,
    // or a subgroup that itself still has content).
    let mut group_deleted: BTreeSet<Uuid> = BTreeSet::new();
    let mut group_deletable: BTreeSet<Uuid> = BTreeSet::new();
    for uuid in &all_group_uuids {
        if *uuid == a.root || *uuid == b.root {
            continue;
        }
        let Some(effective) = group_deletion_times.get(uuid).copied() else {
            continue;
        };
        let modified = latest_group_time(&a, &b, *uuid);
        if modified <= effective {
            group_deletable.insert(*uuid);
        } else if deletion_times.contains_key(uuid) {
            report.conflicts += 1;
            report.conflict_items.push(group_deletion_conflict(
                *uuid,
                a.groups.get(uuid),
                b.groups.get(uuid),
                latest_deleted(local, *uuid),
                latest_deleted(remote, *uuid),
            ));
        }
    }
    loop {
        let mut changed = false;
        for uuid in &all_group_uuids {
            if group_deleted.contains(uuid) || !group_deletable.contains(uuid) {
                continue;
            }
            if has_surviving_content(&a, &b, *uuid, &entry_deleted, &group_deleted) {
                continue;
            }
            group_deleted.insert(*uuid);
            report.deleted_skipped += 1;
            changed = true;
        }
        if !changed {
            break;
        }
    }

    // A deletion record for a live object was not applied (newer edit or
    // surviving content); drop it. Records for objects that are gone stay, so a
    // stale copy cannot resurrect them.
    deleted.retain(|item| {
        if entry_deleted.contains(&item.uuid) || group_deleted.contains(&item.uuid) {
            return true;
        }
        !(a.entries.contains_key(&item.uuid)
            || b.entries.contains_key(&item.uuid)
            || a.groups.contains_key(&item.uuid)
            || b.groups.contains_key(&item.uuid))
    });

    let root = a.root;
    let mut merged_groups: BTreeMap<Uuid, Group> = BTreeMap::new();
    let mut group_parent: BTreeMap<Uuid, Uuid> = BTreeMap::new();
    for uuid in &all_group_uuids {
        if group_deleted.contains(uuid) {
            continue;
        }
        let (winner, other, both) = match (a.groups.get(uuid), b.groups.get(uuid)) {
            (Some(left), Some(right)) => choose_group(left, right),
            (Some(left), None) => (left, None, false),
            (None, Some(right)) => (right, None, false),
            (None, None) => continue,
        };
        let mut group = winner.clone();
        group.groups.clear();
        group.entries.clear();
        let parent = choose_parent(
            &a,
            &b,
            |side| side.group_parent.get(uuid).copied().flatten(),
            |side| side.groups.get(uuid).map(|group| &group.times),
            root,
        );
        let parent = if group_deleted.contains(&parent) || !all_group_uuids.contains(&parent) {
            root
        } else {
            parent
        };
        group_parent.insert(*uuid, parent);
        if *uuid == root {
            group_parent.insert(*uuid, root);
        }
        if let Some(other) = other {
            let changed = group.times != other.times || group.name != other.name;
            if both && changed {
                report.groups_updated += 1;
            }
        }
        if both {
            if let (Some(left), Some(right)) = (a.groups.get(uuid), b.groups.get(uuid)) {
                if timestamp(&left.times.last_modification)
                    == timestamp(&right.times.last_modification)
                    && group_fingerprint(left) != group_fingerprint(right)
                {
                    if group_content_key(left) == group_content_key(right)
                        && group_metadata_compatible(left, right)
                    {
                        // Same content; only optional metadata (notes, icon,
                        // auto-type flags) exists on one side, e.g. after a
                        // save by a build that dropped it. Keep the richer copy
                        // silently instead of asking about a non-edit.
                        let richer = if group_metadata_score(right) > group_metadata_score(left) {
                            right
                        } else {
                            left
                        };
                        group = richer.clone();
                        group.groups.clear();
                        group.entries.clear();
                    } else {
                        report.conflicts += 1;
                        report.conflict_items.push(MergeConflict {
                            uuid: *uuid,
                            kind: ConflictKind::Group,
                            local_modified: left.times.last_modification.clone(),
                            remote_modified: right.times.last_modification.clone(),
                            fields: group_diff_fields(left, right),
                        });
                    }
                }
            }
        }
        if !a.groups.contains_key(uuid) || !b.groups.contains_key(uuid) {
            report.groups_added += 1;
        }
        merged_groups.insert(*uuid, group);
    }
    if !merged_groups.contains_key(&root) {
        // Degenerate input without local root: fall back to remote root.
        if let Some(group) = b.groups.get(&b.root) {
            let mut group = group.clone();
            group.groups.clear();
            group.entries.clear();
            merged_groups.insert(b.root, group);
            group_parent.insert(b.root, b.root);
        }
    }

    let mut merged_entries: BTreeMap<Uuid, Entry> = BTreeMap::new();
    let mut entry_parent: BTreeMap<Uuid, Uuid> = BTreeMap::new();
    for uuid in &all_entry_uuids {
        if entry_deleted.contains(uuid) {
            continue;
        }
        let (winner, loser) = match (a.entries.get(uuid), b.entries.get(uuid)) {
            (Some(left), Some(right)) => {
                let left_time = timestamp(&left.times.last_modification);
                let right_time = timestamp(&right.times.last_modification);
                let left_fp = fingerprint(left);
                let right_fp = fingerprint(right);
                let (winner, loser) = if left_time > right_time {
                    (left, right)
                } else if right_time > left_time {
                    (right, left)
                } else if left_fp == right_fp {
                    (left, right)
                } else if entry_content_fingerprint(left) == entry_content_fingerprint(right)
                    && entry_metadata_compatible(left, right)
                {
                    // Same content; only optional metadata (icon, colors,
                    // auto-type, custom data) exists on one side. This is what a
                    // save by an older build, or a client that omits those
                    // fields, looks like: keep the richer copy instead of asking
                    // about a change the user never made.
                    if entry_metadata_score(right) > entry_metadata_score(left) {
                        (right, left)
                    } else {
                        (left, right)
                    }
                } else {
                    report.conflicts += 1;
                    report.conflict_items.push(MergeConflict {
                        uuid: *uuid,
                        kind: ConflictKind::Entry,
                        local_modified: left.times.last_modification.clone(),
                        remote_modified: right.times.last_modification.clone(),
                        fields: entry_diff_fields(left, right),
                    });
                    if left_fp >= right_fp {
                        (left, right)
                    } else {
                        (right, left)
                    }
                };
                if fingerprint(winner) != fingerprint(loser) {
                    report.entries_updated += 1;
                }
                (winner, Some(loser))
            }
            (Some(left), None) => {
                report.entries_added += 1;
                (left, None)
            }
            (None, Some(right)) => {
                report.entries_added += 1;
                (right, None)
            }
            (None, None) => continue,
        };

        let mut entry = winner.clone();
        if let Some(loser) = loser {
            let mut seen: Vec<Entry> = Vec::new();
            for candidate in winner.history.iter().chain(loser.history.iter()) {
                let mut candidate = candidate.clone();
                candidate.history.clear();
                candidate.previous_parent_group = None;
                if seen.iter().any(|entry| snapshot_eq(entry, &candidate)) {
                    continue;
                }
                seen.push(candidate);
            }
            if !snapshot_eq(winner, loser) {
                let mut candidate = loser.clone();
                candidate.history.clear();
                candidate.previous_parent_group = None;
                if !seen.iter().any(|entry| snapshot_eq(entry, &candidate)) {
                    seen.push(candidate);
                }
            }
            // KeePass keeps history oldest first; sorting before truncation
            // makes the newest items the ones that survive the limits.
            seen.sort_by_key(|snapshot| timestamp(&snapshot.times.last_modification));
            let added = seen.len().saturating_sub(entry.history.len());
            if !seen.is_empty() {
                entry.history = seen;
            }
            report.history_added += added;
        }
        // The database that receives the merge owns the retention policy.
        entry.truncate_history(limits);

        let local_parent = a.entry_parent.get(uuid).copied();
        // A surviving entry must not disappear just because its chosen parent
        // group was deleted; move it to the root instead of dropping data.
        let parent = choose_entry_parent(&a, &b, *uuid).unwrap_or(root);
        let parent = if group_deleted.contains(&parent) {
            root
        } else if merged_groups.contains_key(&parent) {
            parent
        } else {
            root
        };
        if let (Some(local_parent), Some(parent)) = (local_parent, Some(parent)) {
            if local_parent != parent {
                report.moved += 1;
                if entry.previous_parent_group.is_none() {
                    entry.previous_parent_group = Some(local_parent);
                }
            }
        }
        entry_parent.insert(*uuid, parent);
        merged_entries.insert(*uuid, entry);
    }

    // Group order: local order first, then remote-only; same for entries.
    let mut group_order: BTreeMap<Uuid, Vec<Uuid>> = BTreeMap::new();
    let mut entry_order: BTreeMap<Uuid, Vec<Uuid>> = BTreeMap::new();
    for side in [&a, &b] {
        for (parent, children) in &side.group_order {
            let order = group_order.entry(*parent).or_default();
            for child in children {
                if merged_groups.contains_key(child)
                    && group_parent.get(child) == Some(parent)
                    && !order.contains(child)
                {
                    order.push(*child);
                }
            }
        }
        for (parent, children) in &side.entry_order {
            let order = entry_order.entry(*parent).or_default();
            for child in children {
                if merged_entries.contains_key(child)
                    && entry_parent.get(child) == Some(parent)
                    && !order.contains(child)
                {
                    order.push(*child);
                }
            }
        }
    }
    // Any merged object not present in either side's order list goes last.
    for (uuid, parent) in &group_parent {
        if *uuid == *parent {
            continue;
        }
        let order = group_order.entry(*parent).or_default();
        if !order.contains(uuid) {
            order.push(*uuid);
        }
    }
    for (uuid, parent) in &entry_parent {
        let order = entry_order.entry(*parent).or_default();
        if !order.contains(uuid) {
            order.push(*uuid);
        }
    }

    let mut result = local.clone();
    result.raw_xml = None;
    result.raw_xml_sha256 = None;
    result.root = build_group(
        root,
        &merged_groups,
        &group_order,
        &entry_order,
        &merged_entries,
        &mut BTreeSet::new(),
    );
    result.deleted_objects = deleted;
    (result, report)
}

mod choice;
mod deletion;
mod index;
#[cfg(test)]
mod tests;

// The helpers are private to the merge algorithm; they are re-exported here so
// the merge entry point calls them by their bare names, as the single file did.
use choice::*;
use deletion::*;
use index::*;
