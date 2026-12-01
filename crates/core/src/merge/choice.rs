// SPDX-License-Identifier: GPL-3.0-or-later
//! Picking a winner between two versions of an entry or a group.

use super::*;

pub(crate) fn choose_group<'a>(
    left: &'a Group,
    right: &'a Group,
) -> (&'a Group, Option<&'a Group>, bool) {
    let left_time = timestamp(&left.times.last_modification);
    let right_time = timestamp(&right.times.last_modification);
    if left_time >= right_time {
        (left, Some(right), true)
    } else {
        (right, Some(left), true)
    }
}

pub(crate) fn choose_parent(
    a: &Side,
    b: &Side,
    parent_from: impl Fn(&Side) -> Option<Uuid>,
    times_from: impl Fn(&Side) -> Option<&Times>,
    root: Uuid,
) -> Uuid {
    let left = parent_from(a);
    let right = parent_from(b);
    match (left, right) {
        (Some(left), Some(right)) => {
            let left_time = times_from(a)
                .map(|times| timestamp(&times.location_changed))
                .unwrap_or(0);
            let right_time = times_from(b)
                .map(|times| timestamp(&times.location_changed))
                .unwrap_or(0);
            if right_time > left_time {
                right
            } else {
                left
            }
        }
        (Some(left), None) => left,
        (None, Some(right)) => right,
        (None, None) => root,
    }
}

pub(crate) fn timestamp(value: &str) -> i64 {
    crate::model::xml_datetime_to_unix(value).unwrap_or(i64::MIN)
}

/// Semantic content of an entry, used for conflict detection.
///
/// Serialization details that different KeePass clients and our own writer
/// normalise differently must not turn into conflicts: field order, tags order,
/// empty placeholder fields, the `Protected` attribute, and unknown XML. What
/// stays in the fingerprint is the actual content the user can change.
pub(crate) fn fingerprint(entry: &Entry) -> String {
    let mut clean = entry.clone();
    clean.history.clear();
    clean.times = Times::default();
    clean.previous_parent_group = None;
    clean
        .strings
        .sort_by(|left, right| left.key.cmp(&right.key));
    clean.strings.retain(|field| !field.value.is_empty());
    for field in &mut clean.strings {
        field.protected = false;
    }
    clean
        .binaries
        .sort_by(|left, right| left.key.cmp(&right.key));
    clean.tags.sort();
    clean.tags.dedup();
    clean.unknown.clear();
    serde_json::to_string(&clean).unwrap_or_default()
}

pub(crate) fn group_fingerprint(group: &Group) -> String {
    let mut clean = group.clone();
    clean.groups.clear();
    clean.entries.clear();
    clean.times = Times::default();
    clean.previous_parent_group = None;
    clean.tags.sort();
    clean.tags.dedup();
    clean.unknown.clear();
    // Expanding a group is a view setting, not content.
    clean.is_expanded = false;
    serde_json::to_string(&clean).unwrap_or_default()
}

/// Fields that describe the entry content, ignoring optional metadata that a
/// writer may drop (icons, colors, auto-type, custom data).
pub(crate) fn entry_content_fingerprint(entry: &Entry) -> String {
    let mut clean = entry.clone();
    clean.icon_id = 0;
    clean.custom_icon_uuid = None;
    clean.foreground_color.clear();
    clean.background_color.clear();
    clean.override_url.clear();
    clean.auto_type = None;
    clean.custom_data = crate::model::CustomData::default();
    fingerprint(&clean)
}

pub(crate) fn entry_metadata_score(entry: &Entry) -> usize {
    usize::from(entry.icon_id != 0)
        + usize::from(entry.custom_icon_uuid.is_some())
        + usize::from(!entry.foreground_color.is_empty())
        + usize::from(!entry.background_color.is_empty())
        + usize::from(!entry.override_url.is_empty())
        + usize::from(entry.auto_type.is_some())
        + entry.custom_data.items.len()
}

/// True when the metadata present on both sides agrees, so a difference can
/// only mean one side lost optional data. A real metadata edit (both sides have
/// different icons or different auto-type settings) is not compatible.
pub(crate) fn entry_metadata_compatible(left: &Entry, right: &Entry) -> bool {
    let optional_equal = |a: &str, b: &str| a.is_empty() || b.is_empty() || a == b;
    if !optional_equal(&left.foreground_color, &right.foreground_color)
        || !optional_equal(&left.background_color, &right.background_color)
        || !optional_equal(&left.override_url, &right.override_url)
    {
        return false;
    }
    if left.icon_id != 0 && right.icon_id != 0 && left.icon_id != right.icon_id {
        return false;
    }
    if let (Some(left_icon), Some(right_icon)) = (left.custom_icon_uuid, right.custom_icon_uuid) {
        if left_icon != right_icon {
            return false;
        }
    }
    if let (Some(left_auto), Some(right_auto)) = (&left.auto_type, &right.auto_type) {
        if auto_type_key(left_auto) != auto_type_key(right_auto) {
            return false;
        }
    }
    for (key, item) in &left.custom_data.items {
        if let Some(other) = right.custom_data.items.get(key) {
            if item != other {
                return false;
            }
        }
    }
    true
}

pub(crate) fn auto_type_key(auto_type: &AutoType) -> String {
    let mut clean = auto_type.clone();
    clean.unknown.clear();
    serde_json::to_string(&clean).unwrap_or_default()
}

/// Group fields that a writer may drop without touching the content.
pub(crate) fn group_content_key(group: &Group) -> String {
    let mut clean = group.clone();
    clean.groups.clear();
    clean.entries.clear();
    clean.notes.clear();
    clean.icon_id = 0;
    clean.custom_icon_uuid = None;
    clean.is_expanded = false;
    clean.default_autotype_sequence.clear();
    clean.enable_auto_type = false;
    clean.enable_searching = false;
    clean.last_top_visible_entry = None;
    clean.custom_data = crate::model::CustomData::default();
    clean.times = Times::default();
    clean.previous_parent_group = None;
    clean.unknown.clear();
    clean.tags.sort();
    clean.tags.dedup();
    serde_json::to_string(&clean).unwrap_or_default()
}

pub(crate) fn group_metadata_score(group: &Group) -> usize {
    usize::from(!group.notes.is_empty())
        + usize::from(group.icon_id != 0)
        + usize::from(group.custom_icon_uuid.is_some())
        + usize::from(group.is_expanded)
        + usize::from(!group.default_autotype_sequence.is_empty())
        + usize::from(group.enable_auto_type)
        + usize::from(group.enable_searching)
        + group.custom_data.items.len()
}

pub(crate) fn group_metadata_compatible(left: &Group, right: &Group) -> bool {
    if !left.notes.is_empty() && !right.notes.is_empty() && left.notes != right.notes {
        return false;
    }
    if left.icon_id != 0 && right.icon_id != 0 && left.icon_id != right.icon_id {
        return false;
    }
    if let (Some(left_icon), Some(right_icon)) = (left.custom_icon_uuid, right.custom_icon_uuid) {
        if left_icon != right_icon {
            return false;
        }
    }
    if !left.default_autotype_sequence.is_empty()
        && !right.default_autotype_sequence.is_empty()
        && left.default_autotype_sequence != right.default_autotype_sequence
    {
        return false;
    }
    for (key, item) in &left.custom_data.items {
        if let Some(other) = right.custom_data.items.get(key) {
            if item != other {
                return false;
            }
        }
    }
    true
}

pub(crate) fn entry_diff_fields(left: &Entry, right: &Entry) -> Vec<String> {
    let mut fields = BTreeSet::new();
    let mut keys = BTreeSet::new();
    keys.extend(left.strings.iter().map(|field| field.key.clone()));
    keys.extend(right.strings.iter().map(|field| field.key.clone()));
    for key in keys {
        let left_value = left.strings.iter().find(|field| field.key == key);
        let right_value = right.strings.iter().find(|field| field.key == key);
        if left_value.map(|field| &field.value) != right_value.map(|field| &field.value)
            || left_value.map(|field| field.protected) != right_value.map(|field| field.protected)
        {
            fields.insert(key);
        }
    }
    if left.tags != right.tags {
        fields.insert("Tags".to_string());
    }
    if left.auto_type != right.auto_type {
        fields.insert("AutoType".to_string());
    }
    if left.binaries != right.binaries {
        fields.insert("Attachments".to_string());
    }
    if fields.is_empty() {
        fields.insert("<metadata>".to_string());
    }
    fields.into_iter().collect()
}

pub(crate) fn group_diff_fields(left: &Group, right: &Group) -> Vec<String> {
    let mut fields = Vec::new();
    if left.name != right.name {
        fields.push("Name".to_string());
    }
    if left.notes != right.notes {
        fields.push("Notes".to_string());
    }
    if left.tags != right.tags {
        fields.push("Tags".to_string());
    }
    if left.icon_id != right.icon_id {
        fields.push("Icon".to_string());
    }
    if fields.is_empty() {
        fields.push("<metadata>".to_string());
    }
    fields
}

pub(crate) fn snapshot_eq(left: &Entry, right: &Entry) -> bool {
    fingerprint(left) == fingerprint(right)
}
