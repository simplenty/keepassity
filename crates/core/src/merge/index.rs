// SPDX-License-Identifier: GPL-3.0-or-later
//! Indexing one side of a merge: groups, entries and their parent links.

use super::*;

pub(crate) struct Side {
    pub(crate) root: Uuid,
    pub(crate) groups: BTreeMap<Uuid, Group>,
    pub(crate) group_parent: BTreeMap<Uuid, Option<Uuid>>,
    pub(crate) entries: BTreeMap<Uuid, Entry>,
    pub(crate) entry_parent: BTreeMap<Uuid, Uuid>,
    pub(crate) group_order: BTreeMap<Uuid, Vec<Uuid>>,
    pub(crate) entry_order: BTreeMap<Uuid, Vec<Uuid>>,
}

pub(crate) fn index(db: &Database) -> Side {
    let mut side = Side {
        root: db.root.uuid,
        groups: BTreeMap::new(),
        group_parent: BTreeMap::new(),
        entries: BTreeMap::new(),
        entry_parent: BTreeMap::new(),
        group_order: BTreeMap::new(),
        entry_order: BTreeMap::new(),
    };
    walk(&db.root, None, &mut side);
    side
}

pub(crate) fn walk(group: &Group, parent: Option<Uuid>, side: &mut Side) {
    let uuid = group.uuid;
    let mut clean = group.clone();
    clean.groups.clear();
    clean.entries.clear();
    side.groups.insert(uuid, clean);
    side.group_parent.insert(uuid, parent);
    if let Some(parent) = parent {
        side.group_order.entry(parent).or_default().push(uuid);
    }
    for entry in &group.entries {
        side.entries.insert(entry.uuid, entry.clone());
        side.entry_parent.insert(entry.uuid, uuid);
        side.entry_order.entry(uuid).or_default().push(entry.uuid);
    }
    for child in &group.groups {
        walk(child, Some(uuid), side);
    }
}

pub(crate) fn build_group(
    uuid: Uuid,
    groups: &BTreeMap<Uuid, Group>,
    group_order: &BTreeMap<Uuid, Vec<Uuid>>,
    entry_order: &BTreeMap<Uuid, Vec<Uuid>>,
    entries: &BTreeMap<Uuid, Entry>,
    visited: &mut BTreeSet<Uuid>,
) -> Group {
    if !visited.insert(uuid) {
        let mut group = groups.get(&uuid).cloned().unwrap_or_default();
        group.groups.clear();
        group.entries.clear();
        return group;
    }
    let mut group = groups.get(&uuid).cloned().unwrap_or_default();
    group.uuid = uuid;
    group.groups = group_order
        .get(&uuid)
        .into_iter()
        .flatten()
        .map(|child| build_group(*child, groups, group_order, entry_order, entries, visited))
        .collect();
    group.entries = entry_order
        .get(&uuid)
        .into_iter()
        .flatten()
        .filter_map(|entry| entries.get(entry).cloned())
        .collect();
    group
}
