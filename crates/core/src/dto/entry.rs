// SPDX-License-Identifier: GPL-3.0-or-later
//! Entry payloads: summaries, the full record and its custom fields.

use super::*;

/// Summary row used by `list_entries`/`search`.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct EntrySummary {
    /// Entry UUID (32 hex).
    pub uuid: String,
    /// Title.
    pub title: String,
    /// Username (may be empty).
    pub username: String,
    /// URL (may be empty).
    pub url: String,
    /// Parent group UUID (32 hex).
    pub group_uuid: String,
    /// Any TOTP field present.
    pub has_totp: bool,
    /// Last modification as Unix seconds when parseable.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub modified_unix: Option<i64>,
}

impl EntrySummary {
    /// Build a summary from a model entry.
    pub fn from_model(entry: &Entry, group_uuid: Uuid) -> Self {
        Self {
            uuid: entry.uuid.to_hex(),
            title: entry.field("Title").unwrap_or("").to_string(),
            username: entry.field("UserName").unwrap_or("").to_string(),
            url: entry.field("URL").unwrap_or("").to_string(),
            group_uuid: group_uuid.to_hex(),
            has_totp: entry.has_totp(),
            modified_unix: entry.times.modified_unix(),
        }
    }
}

/// Times DTO (Unix seconds).
#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct TimesDto {
    /// Creation time.
    pub created_unix: i64,
    /// Last modification time.
    pub modified_unix: i64,
    /// Last access time.
    pub accessed_unix: i64,
    /// Expiry time (`null` when the entry does not expire).
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub expires_unix: Option<i64>,
}

impl TimesDto {
    /// Build from the model times block.
    pub fn from_times(times: &Times) -> Self {
        Self {
            created_unix: times.created_unix().unwrap_or(0),
            modified_unix: times.modified_unix().unwrap_or(0),
            accessed_unix: times.accessed_unix().unwrap_or(0),
            expires_unix: times.expires_unix(),
        }
    }
}

/// One custom field.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct CustomField {
    /// Field key.
    pub key: String,
    /// Field value.
    pub value: String,
    /// `Protected="True"` flag.
    pub protected: bool,
}

/// Full entry DTO (`get_entry`).
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct EntryFull {
    /// Entry UUID.
    pub uuid: String,
    /// Parent group UUID.
    pub group_uuid: String,
    /// Title.
    pub title: String,
    /// Username.
    pub username: String,
    /// URL.
    pub url: String,
    /// Any TOTP field present.
    pub has_totp: bool,
    /// Last modification as Unix seconds.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub modified_unix: Option<i64>,
    /// SECRET: password value; never log.
    pub password_secret: String,
    /// Notes.
    pub notes: String,
    /// Tags.
    pub tags: Vec<String>,
    /// Non-standard fields.
    pub custom_fields: Vec<CustomField>,
    /// Numeric icon id.
    pub icon: u32,
    /// Times.
    pub times: TimesDto,
    /// Number of history entries.
    pub history_count: usize,
    /// TOTP configuration (filled in M1-05/M1-06).
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub totp: Option<TotpConfig>,
}

impl EntryFull {
    /// Build the full DTO from a model entry (TOTP config is filled later).
    pub fn from_model(entry: &Entry, group_uuid: Uuid) -> Self {
        let standard = ["Title", "UserName", "Password", "URL", "Notes"];
        let custom_fields = entry
            .strings
            .iter()
            .filter(|field| !standard.contains(&field.key.as_str()))
            .map(|field| CustomField {
                key: field.key.clone(),
                value: field.value.clone(),
                protected: field.protected,
            })
            .collect();
        Self {
            uuid: entry.uuid.to_hex(),
            group_uuid: group_uuid.to_hex(),
            title: entry.field("Title").unwrap_or("").to_string(),
            username: entry.field("UserName").unwrap_or("").to_string(),
            url: entry.field("URL").unwrap_or("").to_string(),
            has_totp: entry.has_totp(),
            modified_unix: entry.times.modified_unix(),
            password_secret: entry.field("Password").unwrap_or("").to_string(),
            notes: entry.field("Notes").unwrap_or("").to_string(),
            tags: entry.tags.clone(),
            custom_fields,
            icon: entry.icon_id,
            times: TimesDto::from_times(&entry.times),
            history_count: entry.history.len(),
            totp: None,
        }
    }
}
