// SPDX-License-Identifier: GPL-3.0-or-later
//! Entries: fields, binaries, associations and auto-type.

use super::*;

/// One `<String>` entry of an entry.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct StringField {
    /// Field key (`Title`, `UserName`, `Password`, `URL`, `Notes`, custom keys).
    pub key: String,
    /// Plain value (only in memory, inside the encrypted container).
    pub value: String,
    /// `Protected="True"` flag.
    pub protected: bool,
    /// Unknown children/attributes.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub unknown: Vec<RawXml>,
}

/// One `<Binary>` reference on an entry (actual bytes in the inner header).
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Binary {
    /// Attachment key (file name).
    pub key: String,
    /// Attachment bytes (resolved from the inner header).
    #[serde(with = "hex_bytes")]
    pub value: Vec<u8>,
    /// Protected flag (`Flags` in the inner header).
    pub protected: bool,
    /// Unknown children.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub unknown: Vec<RawXml>,
}

/// Auto-type association.
#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct Association {
    /// Window title pattern.
    pub window: String,
    /// Keystroke sequence.
    pub keystroke_sequence: String,
    /// Unknown children.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub unknown: Vec<RawXml>,
}

/// `<AutoType>` block.
#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct AutoType {
    /// Enabled flag.
    pub enabled: bool,
    /// Data transfer obfuscation flag.
    pub data_transfer_obfuscation: bool,
    /// Default sequence.
    pub default_sequence: String,
    /// Associations.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub associations: Vec<Association>,
    /// Unknown children.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub unknown: Vec<RawXml>,
}

/// One `<Entry>` (also used for history entries).
#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct Entry {
    /// UUID.
    pub uuid: Uuid,
    /// Numeric icon id.
    pub icon_id: u32,
    /// Custom icon UUID (KDBX 4.x); set when the entry uses one of the
    /// database's custom icons instead of a built-in one.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub custom_icon_uuid: Option<Uuid>,
    /// Foreground color text (KDBX 4.1).
    pub foreground_color: String,
    /// Background color text (KDBX 4.1).
    pub background_color: String,
    /// Override-URL flag/string.
    pub override_url: String,
    /// Tags.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub tags: Vec<String>,
    /// Previous parent group UUID (merge hint).
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub previous_parent_group: Option<Uuid>,
    /// Times.
    pub times: Times,
    /// String fields (`Title`/`UserName`/... and custom fields).
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub strings: Vec<StringField>,
    /// Attachments.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub binaries: Vec<Binary>,
    /// Auto-type settings.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub auto_type: Option<AutoType>,
    /// History entries, oldest first.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub history: Vec<Entry>,
    /// Custom data.
    pub custom_data: CustomData,
    /// Unknown children.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub unknown: Vec<RawXml>,
}

impl Entry {
    /// Standard field value (e.g. `Title`).
    pub fn field(&self, key: &str) -> Option<&str> {
        self.strings
            .iter()
            .find(|field| field.key == key)
            .map(|field| field.value.as_str())
    }

    /// `true` when the entry has an `otp` or KeePass `TimeOtp-*` field.
    pub fn has_totp(&self) -> bool {
        self.strings.iter().any(|field| {
            field.key == "otp"
                || field.key.starts_with("TimeOtp-")
                || field.key == "TOTP Seed"
                || field.key == "TOTP Settings"
        })
    }

    /// Approximate byte size used for `<HistoryMaxSize>`.
    ///
    /// KeePass limits history by an approximate serialized size. Counting field
    /// names and values, attachment names and bytes, and tags mirrors the
    /// vendored keepassxcr `Entry::size` implementation closely enough for the
    /// limit, without requiring a serializer here (core stays IO-free).
    pub fn approximate_size(&self) -> i64 {
        let fields: usize = self
            .strings
            .iter()
            .map(|field| field.key.len() + field.value.len())
            .sum();
        let binaries: usize = self
            .binaries
            .iter()
            .map(|binary| binary.key.len() + binary.value.len())
            .sum();
        let tags: usize = self.tags.iter().map(String::len).sum();
        i64::try_from(fields + binaries + tags).unwrap_or(i64::MAX)
    }

    /// Drop the oldest history items beyond `limits`.
    ///
    /// This is the KeePass retention rule: a negative limit disables that
    /// dimension, while zero keeps no history. The newest items survive.
    pub fn truncate_history(&mut self, limits: HistoryLimits) {
        if limits.max_items >= 0 {
            let max_items = usize::try_from(limits.max_items).unwrap_or(usize::MAX);
            if self.history.len() > max_items {
                let excess = self.history.len() - max_items;
                self.history.drain(..excess);
            }
        }
        if limits.max_size >= 0 {
            let mut total = 0i64;
            let mut keep = 0usize;
            for item in self.history.iter().rev() {
                total = total.saturating_add(item.approximate_size());
                if total > limits.max_size {
                    break;
                }
                keep += 1;
            }
            let excess = self.history.len() - keep;
            self.history.drain(..excess);
        }
    }

    /// Record the current state as the newest history item, then apply limits.
    ///
    /// Callers change the entry afterwards (and set the new modification time),
    /// so the previous password and fields remain recoverable. The snapshot does
    /// not nest history and does not keep a merge-only previous-parent hint.
    pub fn push_history_snapshot(&mut self, limits: HistoryLimits) {
        let mut snapshot = self.clone();
        snapshot.history.clear();
        snapshot.previous_parent_group = None;
        self.history.push(snapshot);
        self.truncate_history(limits);
    }
}
