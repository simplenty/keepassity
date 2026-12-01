// SPDX-License-Identifier: GPL-3.0-or-later
//! Sync payloads: remote metadata, the decision, conflicts and backups.

use super::*;

/// Remote metadata reliability.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum Reliability {
    /// Full ETag/metadata available.
    Full,
    /// Degraded (mtime/size/hash only).
    Degraded,
}

/// Remote metadata used by `sync_decide`.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct SyncRemoteMeta {
    /// ETag, if the server provides one.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub etag: Option<String>,
    /// Remote byte size.
    pub size: u64,
    /// Remote modified time.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub modified_unix: Option<i64>,
    /// Reliability of the metadata.
    pub reliability: Reliability,
}

/// Sync decision action.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub enum SyncActionKind {
    /// No action.
    UpToDate,
    /// Upload local changes.
    Upload,
    /// Download remote changes.
    Download,
    /// Download and merge.
    DownloadAndMerge,
    /// Conflict: needs a three-way choice.
    Conflict,
    /// Offline (defer).
    Offline,
}

/// `sync_decide` result.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct SyncAction {
    /// Action to take.
    pub action: SyncActionKind,
    /// Human-readable reason.
    pub reason: String,
    /// Degraded (no ETag) decision.
    pub degraded: bool,
}

/// Kind of conflict item.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum ConflictKind {
    /// Entry conflict.
    Entry,
    /// Group conflict.
    Group,
}

/// One conflict item.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct ConflictItem {
    /// UUID of the conflicting object.
    pub uuid: String,
    /// Entry/group.
    pub kind: ConflictKind,
    /// Local modification time.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub local_modified_unix: Option<i64>,
    /// Remote modification time.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub remote_modified_unix: Option<i64>,
    /// Conflicting field names.
    pub fields: Vec<String>,
}

impl From<&crate::merge::MergeConflict> for ConflictItem {
    fn from(conflict: &crate::merge::MergeConflict) -> Self {
        Self {
            uuid: conflict.uuid.to_hex(),
            kind: match conflict.kind {
                crate::merge::ConflictKind::Entry => ConflictKind::Entry,
                crate::merge::ConflictKind::Group => ConflictKind::Group,
            },
            local_modified_unix: xml_datetime_to_unix(&conflict.local_modified),
            remote_modified_unix: xml_datetime_to_unix(&conflict.remote_modified),
            fields: conflict.fields.clone(),
        }
    }
}

/// Backup record.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct BackupInfo {
    /// Backup file path (platform-provided).
    pub path: String,
    /// Size in bytes.
    pub size: u64,
    /// Creation time.
    pub created_unix: i64,
}
