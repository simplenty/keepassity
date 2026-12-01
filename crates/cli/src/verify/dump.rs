// SPDX-License-Identifier: GPL-3.0-or-later
//! The canonical model dump: what a database contains, as data.

use super::*;

#[derive(Clone, Debug, Serialize, PartialEq)]
pub(crate) struct FieldInfo {
    pub(crate) value: String,
    pub(crate) protected: bool,
}

#[derive(Clone, Debug, Serialize, PartialEq)]
pub(crate) struct AttachmentInfo {
    pub(crate) name: String,
    pub(crate) size: usize,
    pub(crate) sha256: String,
}

#[derive(Clone, Debug, Serialize, PartialEq)]
pub(crate) struct EntryInfo {
    pub(crate) uuid: String,
    pub(crate) title: String,
    pub(crate) username: String,
    pub(crate) password: String,
    pub(crate) url: String,
    pub(crate) notes: String,
    pub(crate) tags: Vec<String>,
    pub(crate) fields: BTreeMap<String, FieldInfo>,
    pub(crate) history: usize,
    pub(crate) attachments: Vec<AttachmentInfo>,
    pub(crate) custom_data_keys: Vec<String>,
}

#[derive(Clone, Debug, Serialize, PartialEq)]
pub(crate) struct GroupInfo {
    pub(crate) uuid: String,
    pub(crate) name: String,
}

#[derive(Clone, Debug, Serialize, PartialEq)]
pub(crate) struct MemoryProtectionInfo {
    pub(crate) protect_title: bool,
    pub(crate) protect_username: bool,
    pub(crate) protect_password: bool,
    pub(crate) protect_url: bool,
    pub(crate) protect_notes: bool,
}

#[derive(Clone, Debug, Serialize, Default, PartialEq)]
pub(crate) struct MetaInfo {
    pub(crate) database_name: Option<String>,
    pub(crate) database_description: Option<String>,
    pub(crate) default_username: Option<String>,
    pub(crate) memory_protection: Option<MemoryProtectionInfo>,
    pub(crate) recyclebin_enabled: Option<bool>,
    pub(crate) history_max_items: Option<isize>,
    pub(crate) history_max_size: Option<isize>,
    pub(crate) custom_data: BTreeMap<String, String>,
}

#[derive(Clone, Debug, Serialize, Default, PartialEq)]
pub(crate) struct XmlStats {
    pub(crate) protected_total: usize,
    pub(crate) protected_by_key: BTreeMap<String, usize>,
}

#[derive(Clone, Debug)]
pub(crate) struct Dump {
    pub(crate) bytes: u64,
    pub(crate) version: String,
    pub(crate) groups: Vec<GroupInfo>,
    pub(crate) entries: Vec<EntryInfo>,
    pub(crate) deleted_objects: Vec<String>,
    pub(crate) meta: MetaInfo,
    pub(crate) xml: XmlStats,
}

pub(crate) fn walk_groups(group: &GroupRef<'_>, out: &mut Vec<GroupInfo>) {
    out.push(GroupInfo {
        uuid: group.id().uuid().to_string(),
        name: group.name.clone(),
    });
    for sub in group.groups() {
        walk_groups(&sub, out);
    }
}

pub(crate) fn custom_data_map(
    map: &std::collections::HashMap<String, keepass::db::CustomDataItem>,
) -> BTreeMap<String, String> {
    map.iter()
        .map(|(key, item)| {
            let value = match &item.value {
                Some(CustomDataValue::String(s)) => s.clone(),
                Some(CustomDataValue::Binary(b)) => format!("<binary:{} bytes>", b.len()),
                None => String::new(),
            };
            (key.clone(), value)
        })
        .collect()
}

pub(crate) fn dump_meta(db: &Database) -> MetaInfo {
    let meta = &db.meta;
    MetaInfo {
        database_name: meta.database_name.clone(),
        database_description: meta.database_description.clone(),
        default_username: meta.default_username.clone(),
        memory_protection: meta
            .memory_protection
            .as_ref()
            .map(|p| MemoryProtectionInfo {
                protect_title: p.protect_title,
                protect_username: p.protect_username,
                protect_password: p.protect_password,
                protect_url: p.protect_url,
                protect_notes: p.protect_notes,
            }),
        recyclebin_enabled: meta.recyclebin_enabled,
        history_max_items: meta.history_max_items,
        history_max_size: meta.history_max_size,
        custom_data: custom_data_map(&meta.custom_data),
    }
}

pub(crate) fn xml_stats(xml: &[u8]) -> XmlStats {
    let text = String::from_utf8_lossy(xml);
    let mut protected_total = 0usize;
    let mut protected_by_key: BTreeMap<String, usize> = BTreeMap::new();
    let mut offset = 0usize;
    while let Some(rel) = text[offset..].find("Protected=\"True\"") {
        let pos = offset + rel;
        protected_total += 1;
        if let Some(key_pos) = text[..pos].rfind("<Key>") {
            let after = &text[key_pos + "<Key>".len()..];
            if let Some(end) = after.find("</Key>") {
                *protected_by_key
                    .entry(after[..end].to_string())
                    .or_insert(0) += 1;
            }
        }
        offset = pos + 1;
    }
    XmlStats {
        protected_total,
        protected_by_key,
    }
}

pub(crate) fn dump(path: &str, password: &str) -> Result<Dump, String> {
    let db = open_db(path, password)?;
    let version = detect_path(path)?;
    let bytes = std::fs::metadata(path)
        .map_err(|e| format!("cannot stat {path}: {e}"))?
        .len();

    let mut groups = Vec::new();
    walk_groups(&db.root(), &mut groups);
    groups.sort_by(|a, b| (&a.uuid, &a.name).cmp(&(&b.uuid, &b.name)));

    let mut entries: Vec<EntryInfo> = Vec::new();
    for entry in db.iter_all_entries() {
        let mut fields = BTreeMap::new();
        for (key, value) in entry.fields.iter() {
            fields.insert(
                key.clone(),
                FieldInfo {
                    value: value.get().clone(),
                    protected: value.is_protected(),
                },
            );
        }
        let mut attachments: Vec<AttachmentInfo> = entry
            .attachments_named()
            .map(|(name, att)| {
                let data = att.data.get();
                AttachmentInfo {
                    name: name.to_string(),
                    size: data.len(),
                    sha256: sha256_hex(data),
                }
            })
            .collect();
        attachments.sort_by(|a, b| a.name.cmp(&b.name));
        let mut history = 0usize;
        while entry.historical(history).is_some() {
            history += 1;
        }
        let mut custom_data_keys: Vec<String> = entry.custom_data.keys().cloned().collect();
        custom_data_keys.sort();
        entries.push(EntryInfo {
            uuid: entry.id().uuid().to_string(),
            title: entry.get_title().unwrap_or("").to_string(),
            username: entry.get_username().unwrap_or("").to_string(),
            password: entry.get_password().unwrap_or("").to_string(),
            url: entry.get_url().unwrap_or("").to_string(),
            notes: entry.get("Notes").unwrap_or("").to_string(),
            tags: {
                let mut tags = entry.tags.clone();
                tags.sort();
                tags
            },
            fields,
            history,
            attachments,
            custom_data_keys,
        });
    }
    entries.sort_by(|a, b| a.uuid.cmp(&b.uuid));

    let mut deleted_objects: Vec<String> = db
        .deleted_objects
        .keys()
        .map(|uuid| uuid.to_string())
        .collect();
    deleted_objects.sort();

    let xml = xml_stats(&get_xml(path, password)?);

    Ok(Dump {
        bytes,
        version,
        groups,
        entries,
        deleted_objects,
        meta: dump_meta(&db),
        xml,
    })
}
