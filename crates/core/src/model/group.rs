// SPDX-License-Identifier: GPL-3.0-or-later
//! Groups and deletion tombstones.

use super::*;

/// One `<Group>` (root group included).
#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct Group {
    /// UUID.
    pub uuid: Uuid,
    /// Name.
    pub name: String,
    /// Notes.
    pub notes: String,
    /// Numeric icon id.
    pub icon_id: u32,
    /// Custom icon UUID (KDBX 4.x); set when the group uses one of the
    /// database's custom icons instead of a built-in one.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub custom_icon_uuid: Option<Uuid>,
    /// Times.
    pub times: Times,
    /// UI expand flag.
    pub is_expanded: bool,
    /// Default auto-type enabled.
    pub default_auto_type: bool,
    /// Default auto-type sequence for the group.
    pub default_autotype_sequence: String,
    /// Auto-type enabled.
    pub enable_auto_type: bool,
    /// Searching enabled.
    pub enable_searching: bool,
    /// Last visible top entry.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub last_top_visible_entry: Option<Uuid>,
    /// Tags.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub tags: Vec<String>,
    /// Previous parent group UUID.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub previous_parent_group: Option<Uuid>,
    /// Custom data.
    pub custom_data: CustomData,
    /// Child groups (order preserved).
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub groups: Vec<Group>,
    /// Entries (order preserved).
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub entries: Vec<Entry>,
    /// Unknown children.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub unknown: Vec<RawXml>,
}

/// One `<DeletedObject>`.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct DeletedObject {
    /// UUID of the deleted object.
    pub uuid: Uuid,
    /// Deletion time text.
    pub deletion_time: String,
}
