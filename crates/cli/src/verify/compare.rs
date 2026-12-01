// SPDX-License-Identifier: GPL-3.0-or-later
//! Comparing two dumps and reporting their differences.

use super::*;

pub(crate) fn compare(
    original: &Dump,
    output: &Dump,
    expect_title: Option<(String, String)>,
    allow_empty_standard_fields: bool,
) -> Vec<String> {
    let mut failures = Vec::new();

    let original_groups: BTreeMap<&str, &str> = original
        .groups
        .iter()
        .map(|g| (g.uuid.as_str(), g.name.as_str()))
        .collect();
    let output_groups: BTreeMap<&str, &str> = output
        .groups
        .iter()
        .map(|g| (g.uuid.as_str(), g.name.as_str()))
        .collect();
    for uuid in original_groups.keys() {
        if !output_groups.contains_key(uuid) {
            failures.push(format!("group {uuid} missing from output"));
        }
    }
    for uuid in output_groups.keys() {
        if !original_groups.contains_key(uuid) {
            failures.push(format!("group {uuid} added by output"));
        }
    }
    for (uuid, name) in &original_groups {
        if let Some(after) = output_groups.get(uuid) {
            if name != after {
                failures.push(format!("group {uuid}: name changed"));
            }
        }
    }

    let original_entries: BTreeMap<&str, &EntryInfo> = original
        .entries
        .iter()
        .map(|e| (e.uuid.as_str(), e))
        .collect();
    let output_entries: BTreeMap<&str, &EntryInfo> = output
        .entries
        .iter()
        .map(|e| (e.uuid.as_str(), e))
        .collect();
    for uuid in original_entries.keys() {
        if !output_entries.contains_key(uuid) {
            failures.push(format!("entry {uuid} missing from output"));
        }
    }
    for uuid in output_entries.keys() {
        if !original_entries.contains_key(uuid) {
            failures.push(format!("entry {uuid} added by output"));
        }
    }

    // Work out which entry is allowed to change title: exactly one entry whose
    // title went old -> new. All other entries must keep their title unchanged.
    let mut title_change_uuid: Option<String> = None;
    if let Some((old, new)) = &expect_title {
        let changed: Vec<&str> = original
            .entries
            .iter()
            .filter(|before| {
                output_entries
                    .get(before.uuid.as_str())
                    .map(|after| &before.title == old && &after.title == new)
                    .unwrap_or(false)
            })
            .map(|e| e.uuid.as_str())
            .collect();
        if changed.len() == 1 {
            title_change_uuid = Some(changed[0].to_string());
        } else {
            failures.push(format!(
                "expected title change not observed exactly once (matches={})",
                changed.len()
            ));
        }
    }

    for (uuid, before) in &original_entries {
        let Some(after) = output_entries.get(*uuid) else {
            continue;
        };
        if before.username != after.username {
            failures.push(format!("entry {uuid}: username changed"));
        }
        if before.password != after.password {
            failures.push(format!("entry {uuid}: password changed"));
        }
        if before.url != after.url {
            failures.push(format!("entry {uuid}: url changed"));
        }
        if before.notes != after.notes {
            failures.push(format!("entry {uuid}: notes changed"));
        }
        if before.tags != after.tags {
            failures.push(format!("entry {uuid}: tags changed"));
        }
        if before.history != after.history {
            failures.push(format!(
                "entry {uuid}: history count {} -> {}",
                before.history, after.history
            ));
        }
        if before.attachments != after.attachments {
            failures.push(format!("entry {uuid}: attachments changed"));
        }
        if before.custom_data_keys != after.custom_data_keys {
            failures.push(format!("entry {uuid}: custom_data keys changed"));
        }

        let title_allowed = match &title_change_uuid {
            Some(changed) if changed == uuid => {
                if let Some((old, new)) = &expect_title {
                    before.title == *old && after.title == *new
                } else {
                    before.title == after.title
                }
            }
            _ => before.title == after.title,
        };
        if !title_allowed {
            failures.push(format!("entry {uuid}: title not as expected"));
        }

        let field_keys: BTreeSet<&String> =
            before.fields.keys().chain(after.fields.keys()).collect();
        for key in field_keys {
            if key == "Title" && title_allowed {
                continue;
            }
            match (before.fields.get(key), after.fields.get(key)) {
                (Some(a), Some(b)) => {
                    if a.value != b.value {
                        failures.push(format!("entry {uuid}: field {key} value changed"));
                    }
                    if a.protected != b.protected {
                        failures.push(format!("entry {uuid}: field {key} protected flag changed"));
                    }
                }
                (Some(_), None) => failures.push(format!("entry {uuid}: field {key} lost")),
                (None, Some(b)) => {
                    // Accepted Q10 deviation: keepassxcr materialises empty
                    // Notes/URL/UserName fields for legacy entries that omitted
                    // them. Only allow that exact, semantics-free addition.
                    let empty_standard = allow_empty_standard_fields
                        && matches!(key.as_str(), "Notes" | "URL" | "UserName")
                        && b.value.is_empty();
                    if !empty_standard {
                        failures.push(format!("entry {uuid}: field {key} added"));
                    }
                }
                (None, None) => {}
            }
        }
    }

    if original.deleted_objects != output.deleted_objects {
        failures.push("deleted_objects changed".to_string());
    }

    let meta_pairs: [(&str, String, String); 7] = [
        (
            "database_name",
            format!("{:?}", original.meta.database_name),
            format!("{:?}", output.meta.database_name),
        ),
        (
            "database_description",
            format!("{:?}", original.meta.database_description),
            format!("{:?}", output.meta.database_description),
        ),
        (
            "default_username",
            format!("{:?}", original.meta.default_username),
            format!("{:?}", output.meta.default_username),
        ),
        (
            "memory_protection",
            format!("{:?}", original.meta.memory_protection),
            format!("{:?}", output.meta.memory_protection),
        ),
        (
            "recyclebin_enabled",
            format!("{:?}", original.meta.recyclebin_enabled),
            format!("{:?}", output.meta.recyclebin_enabled),
        ),
        (
            "history_max_items",
            format!("{:?}", original.meta.history_max_items),
            format!("{:?}", output.meta.history_max_items),
        ),
        (
            "history_max_size",
            format!("{:?}", original.meta.history_max_size),
            format!("{:?}", output.meta.history_max_size),
        ),
    ];
    for (name, a, b) in meta_pairs {
        if a != b {
            failures.push(format!("meta {name} changed"));
        }
    }
    if original.meta.custom_data != output.meta.custom_data {
        failures.push("meta custom_data changed".to_string());
    }

    if original.xml.protected_total != output.xml.protected_total
        || original.xml.protected_by_key != output.xml.protected_by_key
    {
        failures.push("protected fields changed".to_string());
    }

    let _ = (original.bytes, output.bytes);
    failures
}
