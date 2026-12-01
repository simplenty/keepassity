// SPDX-License-Identifier: GPL-3.0-or-later
//! Database metadata: memory protection, custom data, icons and history limits.

use super::*;

/// Memory-protection flags from KDBX `<MemoryProtection>`.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct MemoryProtection {
    /// Protect title field.
    pub protect_title: bool,
    /// Protect username field.
    pub protect_username: bool,
    /// Protect password field.
    pub protect_password: bool,
    /// Protect URL field.
    pub protect_url: bool,
    /// Protect notes field.
    pub protect_notes: bool,
    /// Unknown children.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub unknown: Vec<RawXml>,
}

impl Default for MemoryProtection {
    fn default() -> Self {
        Self {
            protect_title: false,
            protect_username: false,
            protect_password: true,
            protect_url: false,
            protect_notes: false,
            unknown: Vec::new(),
        }
    }
}

/// Value of a custom-data item.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub enum CustomDataValue {
    /// Text value.
    String(String),
    /// Binary value (hex-encoded in JSON to keep dumps readable).
    Binary(#[serde(with = "hex_bytes")] Vec<u8>),
}

/// One `<Item>` inside `<CustomData>`.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct CustomDataItem {
    /// Item value (absent means empty item).
    #[serde(default)]
    pub value: Option<CustomDataValue>,
    /// `LastModificationTime` text.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub last_modification: Option<String>,
    /// Unknown children.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub unknown: Vec<RawXml>,
}

/// `<CustomData>` block (stable key order).
#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct CustomData {
    /// Items keyed by plugin/name.
    #[serde(default, skip_serializing_if = "BTreeMap::is_empty")]
    pub items: BTreeMap<String, CustomDataItem>,
    /// Unknown children.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub unknown: Vec<RawXml>,
}

/// One custom icon from `<Meta><CustomIcons>`.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct CustomIcon {
    /// Icon UUID.
    pub uuid: Uuid,
    /// Raw image bytes.
    #[serde(with = "hex_bytes")]
    pub data: Vec<u8>,
    /// Optional `Name` (KDBX 4.1).
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub name: Option<String>,
    /// Optional `LastModificationTime` (KDBX 4.1).
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub last_modification: Option<String>,
    /// Unknown children.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub unknown: Vec<RawXml>,
}

/// History items kept per entry when the database does not say. KeePass and
/// KeePassXC both default to 10, so an omitted `<HistoryMaxItems>` must not be
/// read as "keep nothing".
pub const DEFAULT_HISTORY_MAX_ITEMS: i64 = 10;
/// Total history size kept per entry when the database does not say (6 MiB,
/// the KeePass default).
pub const DEFAULT_HISTORY_MAX_SIZE: i64 = 6 * 1024 * 1024;

/// `<Meta>` block.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Meta {
    /// Generator string.
    pub generator: String,
    /// Database name.
    pub database_name: String,
    /// Database description.
    pub database_description: String,
    /// Default username for new entries.
    pub default_username: String,
    /// Memory protection flags.
    pub memory_protection: MemoryProtection,
    /// Recycle-bin enabled flag.
    pub recycle_bin_enabled: bool,
    /// Recycle-bin group UUID.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub recycle_bin_uuid: Option<Uuid>,
    /// Recycle-bin changed time.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub recycle_bin_changed: Option<String>,
    /// History max items setting.
    pub history_max_items: i64,
    /// History max size setting.
    pub history_max_size: i64,
    /// Custom data.
    pub custom_data: CustomData,
    /// Custom icons.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub custom_icons: Vec<CustomIcon>,
    /// Unknown children (maintenance history, etc.).
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub unknown: Vec<RawXml>,
}

impl Default for Meta {
    fn default() -> Self {
        // Mirror the KDBX defaults: a new or partially specified database has
        // the recycle bin and bounded history enabled, not everything disabled.
        // `Meta::default()` is also the base of `Database::default()`, so tests
        // and the empty-database writer rely on these values.
        Self {
            generator: String::new(),
            database_name: String::new(),
            database_description: String::new(),
            default_username: String::new(),
            memory_protection: MemoryProtection::default(),
            recycle_bin_enabled: true,
            recycle_bin_uuid: None,
            recycle_bin_changed: None,
            history_max_items: DEFAULT_HISTORY_MAX_ITEMS,
            history_max_size: DEFAULT_HISTORY_MAX_SIZE,
            custom_data: CustomData::default(),
            custom_icons: Vec::new(),
            unknown: Vec::new(),
        }
    }
}

/// How much history an entry keeps, from `<Meta>`.
///
/// A negative value means no limit (KeePass semantics); zero means keep no
/// history at all. The reader fills omitted XML elements with the KeePass
/// defaults, so the values are used verbatim here.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct HistoryLimits {
    /// Most history items per entry.
    pub max_items: i64,
    /// Most bytes of history per entry, counted by [`Entry::approximate_size`].
    pub max_size: i64,
}

impl Default for HistoryLimits {
    fn default() -> Self {
        Self {
            max_items: DEFAULT_HISTORY_MAX_ITEMS,
            max_size: DEFAULT_HISTORY_MAX_SIZE,
        }
    }
}

impl HistoryLimits {
    /// Limits of a database `<Meta>` block.
    pub fn from_meta(meta: &Meta) -> Self {
        Self {
            max_items: meta.history_max_items,
            max_size: meta.history_max_size,
        }
    }

    /// No limits (all history kept).
    pub fn unlimited() -> Self {
        Self {
            max_items: -1,
            max_size: -1,
        }
    }
}
