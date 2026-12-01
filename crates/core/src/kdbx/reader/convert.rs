// SPDX-License-Identifier: GPL-3.0-or-later
//! Converting the parser's groups, entries and metadata into the core model.

use super::*;

/// Rejects headers whose KDF parameters would make key derivation take far too
/// long. Called before the third-party reader runs; a file that fails here is a
/// normal read error (never a panic and never a multi-minute stall).
pub(crate) fn validate_kdf_cost(bytes: &[u8], version: KdbxVersion) -> Result<(), KdbxReadError> {
    match version {
        KdbxVersion::V3_1 => validate_kdbx3_kdf(bytes),
        KdbxVersion::V4_0 | KdbxVersion::V4_1 => validate_kdbx4_kdf(bytes),
    }
}

/// Format a `chrono::NaiveDateTime` (or any displayable time) as KDBX XML text.
///
/// The concrete type comes from the `keepass` API, so this module does not need
/// a direct `chrono` dependency. `Display` for `NaiveDateTime` is
/// `YYYY-MM-DD HH:MM:SS`; KDBX uses `T` and a trailing `Z`.
pub(crate) fn format_time<T: fmt::Display>(value: T) -> String {
    let text = value.to_string();
    let text = text.replacen(' ', "T", 1);
    format!("{text}Z")
}

pub(crate) fn uuid_from_display(value: impl fmt::Display) -> Uuid {
    value.to_string().parse().unwrap_or_default()
}

pub(crate) fn icon_id(icon: Option<&Icon>) -> u32 {
    match icon {
        Some(Icon::BuiltIn(index)) => u32::try_from(*index).unwrap_or(0),
        _ => 0,
    }
}

pub(crate) fn custom_icon_uuid(icon: Option<&Icon>) -> Option<Uuid> {
    match icon {
        Some(Icon::Custom(id)) => Some(uuid_from_display(id.uuid())),
        _ => None,
    }
}

pub(crate) fn times_from(times: &KpTimes) -> Times {
    Times {
        creation: times.creation.map(format_time).unwrap_or_default(),
        last_modification: times.last_modification.map(format_time).unwrap_or_default(),
        last_access: times.last_access.map(format_time).unwrap_or_default(),
        expiry: format_time(times.expiry),
        expires: times.expires.unwrap_or(false),
        usage_count: times.usage_count.unwrap_or(0) as u64,
        location_changed: times.location_changed.map(format_time).unwrap_or_default(),
        unknown: Vec::new(),
    }
}

pub(crate) fn custom_data_from(
    map: &std::collections::HashMap<String, KpCustomDataItem>,
) -> CustomData {
    let mut items = BTreeMap::new();
    for (key, item) in map {
        items.insert(
            key.clone(),
            CustomDataItem {
                value: item.value.as_ref().map(|value| match value {
                    KpCustomDataValue::String(text) => CustomDataValue::String(text.clone()),
                    KpCustomDataValue::Binary(bytes) => CustomDataValue::Binary(bytes.clone()),
                }),
                last_modification: item.last_modification_time.map(format_time),
                unknown: Vec::new(),
            },
        );
    }
    CustomData {
        items,
        unknown: Vec::new(),
    }
}

pub(crate) fn memory_protection_from(
    protection: Option<&keepass::db::MemoryProtection>,
) -> MemoryProtection {
    let mut out = MemoryProtection::default();
    if let Some(protection) = protection {
        out.protect_title = protection.protect_title;
        out.protect_username = protection.protect_username;
        out.protect_password = protection.protect_password;
        out.protect_url = protection.protect_url;
        out.protect_notes = protection.protect_notes;
    }
    out
}

pub(crate) fn meta_from(meta: &keepass::db::Meta, db: &KpDatabase) -> Meta {
    let mut custom_icons = Vec::new();
    for icon in db.iter_all_custom_icons() {
        custom_icons.push(crate::model::CustomIcon {
            uuid: uuid_from_display(icon.id().uuid()),
            data: icon.data.clone(),
            name: icon.name.clone(),
            last_modification: icon.last_modification_time.map(format_time),
            unknown: Vec::new(),
        });
    }
    custom_icons.sort_by_key(|a| a.uuid);
    Meta {
        generator: meta.generator.clone().unwrap_or_default(),
        database_name: meta.database_name.clone().unwrap_or_default(),
        database_description: meta.database_description.clone().unwrap_or_default(),
        default_username: meta.default_username.clone().unwrap_or_default(),
        memory_protection: memory_protection_from(meta.memory_protection.as_ref()),
        // Omitted `<Meta>` elements use the KeePass defaults, not zero: a file
        // without these elements still has the recycle bin on and bounded
        // history (10 items / 6 MiB). Reading them as 0 silently disabled both.
        recycle_bin_enabled: meta.recyclebin_enabled.unwrap_or(true),
        recycle_bin_uuid: meta.recyclebin_uuid.map(uuid_from_display),
        recycle_bin_changed: meta.recyclebin_changed.map(format_time),
        history_max_items: meta
            .history_max_items
            .map(|value| value as i64)
            .unwrap_or(crate::model::DEFAULT_HISTORY_MAX_ITEMS),
        history_max_size: meta
            .history_max_size
            .map(|value| value as i64)
            .unwrap_or(crate::model::DEFAULT_HISTORY_MAX_SIZE),
        custom_data: custom_data_from(&meta.custom_data),
        custom_icons,
        unknown: Vec::new(),
    }
}

pub(crate) fn group_from(group: &keepass::db::GroupRef<'_>, db: &KpDatabase) -> Group {
    let _ = db;
    Group {
        uuid: uuid_from_display(group.id()),
        name: group.name.clone(),
        notes: group.notes.clone().unwrap_or_default(),
        icon_id: icon_id(group.icon()),
        custom_icon_uuid: custom_icon_uuid(group.icon()),
        times: times_from(&group.times),
        is_expanded: group.is_expanded,
        default_auto_type: group.enable_autotype.unwrap_or(false),
        default_autotype_sequence: group.default_autotype_sequence.clone().unwrap_or_default(),
        enable_auto_type: group.enable_autotype.unwrap_or(false),
        enable_searching: group.enable_searching.unwrap_or(false),
        last_top_visible_entry: None,
        tags: group.tags.clone(),
        previous_parent_group: None,
        custom_data: custom_data_from(&group.custom_data),
        groups: group.groups().map(|child| group_from(&child, db)).collect(),
        entries: group
            .entries()
            .map(|entry| entry_from(&entry, db))
            .collect(),
        unknown: Vec::new(),
    }
}

pub(crate) fn entry_from(entry: &keepass::db::EntryRef<'_>, db: &KpDatabase) -> Entry {
    let _ = db;
    let strings = {
        let mut fields = entry
            .fields
            .iter()
            .map(|(key, value)| StringField {
                key: key.clone(),
                value: value.get().clone(),
                protected: value.is_protected(),
                unknown: Vec::new(),
            })
            .collect::<Vec<_>>();
        fields.sort_by(|a, b| a.key.cmp(&b.key));
        fields
    };
    let binaries = {
        let mut binaries = entry
            .attachments_named()
            .map(|(name, attachment)| Binary {
                key: name.to_string(),
                value: attachment.data.get().clone(),
                protected: attachment.data.is_protected(),
                unknown: Vec::new(),
            })
            .collect::<Vec<_>>();
        binaries.sort_by(|a, b| a.key.cmp(&b.key));
        binaries
    };
    let mut history = Vec::new();
    let mut index = 0usize;
    while let Some(previous) = entry.historical(index) {
        history.push(entry_from(&previous, db));
        index += 1;
    }
    Entry {
        uuid: uuid_from_display(entry.id()),
        icon_id: icon_id(entry.icon()),
        custom_icon_uuid: custom_icon_uuid(entry.icon()),
        foreground_color: entry
            .foreground_color
            .as_ref()
            .map(ToString::to_string)
            .unwrap_or_default(),
        background_color: entry
            .background_color
            .as_ref()
            .map(ToString::to_string)
            .unwrap_or_default(),
        override_url: entry.override_url.clone().unwrap_or_default(),
        tags: entry.tags.clone(),
        previous_parent_group: None,
        times: times_from(&entry.times),
        strings,
        binaries,
        auto_type: entry.autotype.as_ref().map(auto_type_from),
        history,
        custom_data: custom_data_from(&entry.custom_data),
        unknown: Vec::new(),
    }
}

pub(crate) fn auto_type_from(auto_type: &KpAutoType) -> AutoType {
    AutoType {
        enabled: auto_type.enabled,
        data_transfer_obfuscation: matches!(
            auto_type.data_transfer_obfuscation,
            DataTransferObfuscation::UseClipboard
        ),
        default_sequence: auto_type.default_sequence.clone().unwrap_or_default(),
        associations: auto_type
            .associations
            .iter()
            .map(|association| Association {
                window: association.window.clone(),
                keystroke_sequence: association.sequence.clone(),
                unknown: Vec::new(),
            })
            .collect(),
        unknown: Vec::new(),
    }
}
