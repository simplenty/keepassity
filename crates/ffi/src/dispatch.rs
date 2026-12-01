// SPDX-License-Identifier: GPL-3.0-or-later
//! Command dispatch: one JSON command in, one JSON result out.

use super::*;

pub(crate) fn dispatch(state: &mut HandleState, command: &Value) -> Result<String, FfiError> {
    let name = command
        .get("command")
        .or_else(|| command.get("cmd"))
        .and_then(Value::as_str)
        .ok_or_else(|| FfiError::invalid("command name is required"))?;
    match name {
        "version" => Ok(json!({
            "api": API_MAJOR,
            "core_version": keepassity_core::version(),
            "write_kdbx_version": writer::DEFAULT_WRITE_VERSION,
        })
        .to_string()),
        "list_groups" => with_database(state, |database| {
            Ok(json!(flatten_groups(database)).to_string())
        }),
        "create_group" => with_database_dirty(state, |database| {
            let parent_uuid = parse_uuid_arg(command, "parent_uuid")?;
            let name = parse_group_name(command)?;
            let parent = find_group_mut(database, parent_uuid).ok_or_else(FfiError::not_found)?;
            let uuid = new_uuid();
            let now = now_unix();
            let stamp = xml_datetime_from_unix(now);
            let group = Group {
                uuid,
                name,
                icon_id: 48,
                times: Times {
                    creation: stamp.clone(),
                    last_modification: stamp.clone(),
                    last_access: stamp.clone(),
                    expiry: stamp.clone(),
                    location_changed: stamp,
                    ..Times::default()
                },
                is_expanded: true,
                ..Group::default()
            };
            parent.groups.push(group);
            Ok(json!({"uuid": uuid.to_hex()}).to_string())
        }),
        "rename_group" => with_database_dirty(state, |database| {
            let uuid = parse_uuid_arg(command, "uuid")?;
            let name = parse_group_name(command)?;
            let group = find_group_mut(database, uuid).ok_or_else(FfiError::not_found)?;
            group.name = name;
            group.times.last_modification = xml_datetime_from_unix(now_unix());
            Ok(json!({"uuid": uuid.to_hex()}).to_string())
        }),
        "delete_group" => with_database_dirty(state, |database| {
            let uuid = parse_uuid_arg(command, "uuid")?;
            if uuid == database.root.uuid {
                return Err(FfiError::invalid("the root group cannot be deleted"));
            }
            if database.meta.recycle_bin_uuid == Some(uuid) {
                return Err(FfiError::invalid("the recycle bin group cannot be deleted"));
            }
            let permanent = command
                .get("permanent")
                .and_then(Value::as_bool)
                .unwrap_or(false);

            // A group is recycled like an entry: move the whole subtree under
            // the recycle bin instead of destroying it. If the recycle bin is
            // disabled (or would end up inside the removed subtree), fall back
            // to a permanent delete with tombstones so a remote merge does not
            // resurrect the group.
            let recycle_target = if permanent {
                None
            } else {
                ensure_recycle_bin(database)
            };
            let can_recycle = recycle_target.is_some_and(|target| {
                find_group(database, uuid).is_some_and(|group| !group_contains_uuid(group, target))
            });
            let mut tombstones = Vec::new();
            if !can_recycle {
                let group = find_group(database, uuid).ok_or_else(FfiError::not_found)?;
                collect_group_tombstones(group, &mut tombstones);
            }
            let mut removed =
                remove_group(&mut database.root, uuid).ok_or_else(FfiError::not_found)?;
            let recycled = can_recycle && recycle_target.is_some();
            if recycled {
                let target = recycle_target.expect("checked above");
                removed.times.location_changed = xml_datetime_from_unix(now_unix());
                find_group_mut(database, target)
                    .expect("recycle bin checked above")
                    .groups
                    .push(removed);
            } else {
                let deletion_time = xml_datetime_from_unix(now_unix());
                for deleted_uuid in tombstones {
                    database.deleted_objects.push(DeletedObject {
                        uuid: deleted_uuid,
                        deletion_time: deletion_time.clone(),
                    });
                }
            }
            Ok(json!({"deleted": true, "recycled": recycled}).to_string())
        }),
        "list_entries" => with_database(state, |database| {
            let entries = select_entries(
                database,
                command.get("group_uuid").and_then(Value::as_str),
                command
                    .get("include_subgroups")
                    .and_then(Value::as_bool)
                    .unwrap_or(true),
            );
            let summaries: Vec<EntrySummary> = entries
                .into_iter()
                .map(|(entry, group)| EntrySummary::from_model(entry, group))
                .collect();
            Ok(json!(summaries).to_string())
        }),
        "get_entry" => with_database(state, |database| {
            let uuid = parse_uuid_arg(command, "uuid")?;
            let (entry, parent) = find_entry(database, uuid).ok_or_else(FfiError::not_found)?;
            let mut full = EntryFull::from_model(entry, parent);
            if let Ok(Some(read)) = totp_fields::read_entry(entry) {
                full.totp = Some(core_totp_to_dto(&read.spec));
            }
            Ok(json!(full).to_string())
        }),
        "search" => with_database(state, |database| {
            let query = command
                .get("query")
                .and_then(Value::as_str)
                .ok_or_else(|| FfiError::invalid("query is required"))?
                .to_lowercase();
            let limit = command
                .get("limit")
                .and_then(Value::as_u64)
                .unwrap_or(100)
                .min(1_000) as usize;
            let fields = command
                .get("fields")
                .and_then(Value::as_array)
                .map(|values| values.iter().filter_map(Value::as_str).collect::<Vec<_>>())
                .unwrap_or_else(|| vec!["Title", "UserName", "URL", "Notes"]);
            let mut matches = Vec::new();
            for (entry, parent) in all_entries(database) {
                let mut matched = Vec::new();
                for field in &fields {
                    if entry
                        .field(field)
                        .is_some_and(|value| value.to_lowercase().contains(&query))
                    {
                        matched.push((*field).to_string());
                    }
                }
                if !matched.is_empty() {
                    matches.push(json!({
                        "entry": EntrySummary::from_model(entry, parent),
                        "matched_fields": matched,
                    }));
                    if matches.len() >= limit {
                        break;
                    }
                }
            }
            Ok(json!({"matches": matches}).to_string())
        }),
        "create_entry" => with_database_dirty(state, |database| {
            let group_uuid = parse_uuid_arg(command, "group_uuid")?;
            let fields = command
                .get("fields")
                .and_then(Value::as_object)
                .ok_or_else(|| FfiError::invalid("fields object is required"))?;
            let group = find_group_mut(database, group_uuid).ok_or_else(FfiError::not_found)?;
            let uuid = new_uuid();
            let entry = entry_from_fields(uuid, fields);
            group.entries.push(entry);
            Ok(json!({"uuid": uuid.to_hex()}).to_string())
        }),
        "update_entry" => with_database_dirty(state, |database| {
            let uuid = parse_uuid_arg(command, "uuid")?;
            let patch = command
                .get("patch")
                .and_then(Value::as_object)
                .ok_or_else(|| FfiError::invalid("patch object is required"))?;
            let limits = HistoryLimits::from_meta(&database.meta);
            let (entry, _) = find_entry_mut(database, uuid).ok_or_else(FfiError::not_found)?;
            // Keep the previous version recoverable before changing anything;
            // KeePass expects history to grow on every edit, bounded by the
            // database's own retention settings.
            entry.push_history_snapshot(limits);
            apply_patch(entry, patch);
            let now = now_unix();
            touch(entry, now);
            Ok(json!({"uuid": uuid.to_hex(), "modified_unix": now}).to_string())
        }),
        "delete_entry" => with_database_dirty(state, |database| {
            let uuid = parse_uuid_arg(command, "uuid")?;
            let permanent = command
                .get("permanent")
                .and_then(Value::as_bool)
                .unwrap_or(false);
            let (mut entry, _) =
                remove_entry(&mut database.root, uuid).ok_or_else(FfiError::not_found)?;
            let mut recycled = false;
            if !permanent {
                if let Some(target) = ensure_recycle_bin(database) {
                    if let Some(group) = find_group_mut(database, target) {
                        entry.times.location_changed = xml_datetime_from_unix(now_unix());
                        group.entries.push(entry);
                        recycled = true;
                    }
                }
            }
            if !recycled {
                database.deleted_objects.push(DeletedObject {
                    uuid,
                    deletion_time: xml_datetime_from_unix(now_unix()),
                });
            }
            Ok(json!({"deleted": true, "recycled": recycled}).to_string())
        }),
        "move_entry" => with_database_dirty(state, |database| {
            let uuid = parse_uuid_arg(command, "uuid")?;
            let target = parse_uuid_arg(command, "group_uuid")?;
            // Validate the destination before removing the entry: a failed
            // move must leave the in-memory model unchanged.
            if find_group(database, target).is_none() {
                return Err(FfiError::not_found());
            }
            let (mut entry, old_parent) =
                remove_entry(&mut database.root, uuid).ok_or_else(FfiError::not_found)?;
            let target_group = find_group_mut(database, target).ok_or_else(FfiError::not_found)?;
            entry.previous_parent_group = Some(old_parent);
            entry.times.location_changed = xml_datetime_from_unix(now_unix());
            target_group.entries.push(entry);
            Ok(json!({"moved": true}).to_string())
        }),
        "totp_code" => with_database(state, |database| {
            let uuid = parse_uuid_arg(command, "uuid")?;
            let at = command
                .get("at_unix")
                .and_then(Value::as_u64)
                .unwrap_or_else(|| now_unix() as u64);
            let (entry, _) = find_entry(database, uuid).ok_or_else(FfiError::not_found)?;
            let read = totp_fields::read_entry(entry)
                .map_err(|error| FfiError::invalid(error.to_string()))?
                .ok_or_else(|| FfiError::new("NotFound", "entry has no TOTP configuration"))?;
            let code = generate_at(&read.spec.config, at)
                .map_err(|error| FfiError::invalid(error.to_string()))?;
            let spec = read.spec;
            Ok(json!({
                "code": code.code,
                "remaining": code.remaining,
                "period": code.period,
                "digits": code.digits,
                "algorithm": algorithm_name(code.algorithm),
                "issuer": spec.issuer,
                "account": spec.account,
                "skew_warning": false,
            })
            .to_string())
        }),
        "totp_parse_uri" => {
            let uri = command
                .get("uri")
                .and_then(Value::as_str)
                .ok_or_else(|| FfiError::invalid("uri is required"))?;
            let spec = totp_fields::parse_uri(uri)
                .map_err(|error| FfiError::invalid(error.to_string()))?;
            Ok(json!(core_totp_to_dto(&spec)).to_string())
        }
        "totp_set" => with_database_dirty(state, |database| {
            let uuid = parse_uuid_arg(command, "uuid")?;
            let config = command
                .get("config")
                .ok_or_else(|| FfiError::invalid("config is required"))?;
            let spec = dto_to_totp_spec(config)?;
            let (entry, _) = find_entry_mut(database, uuid).ok_or_else(FfiError::not_found)?;
            let update = totp_fields::dual_write(&spec)
                .map_err(|error| FfiError::invalid(error.to_string()))?;
            for key in &update.remove {
                entry.strings.retain(|field| &field.key != key);
            }
            for field in update.set {
                set_field(entry, &field.key, &field.value, field.protected);
            }
            Ok(json!({"ok": true}).to_string())
        }),
        "totp_delete" => with_database_dirty(state, |database| {
            let uuid = parse_uuid_arg(command, "uuid")?;
            let (entry, _) = find_entry_mut(database, uuid).ok_or_else(FfiError::not_found)?;
            entry.strings.retain(|field| {
                field.key != "otp"
                    && field.key != "TOTP Seed"
                    && field.key != "TOTP Settings"
                    && !field.key.starts_with("TimeOtp-")
            });
            Ok(json!({"ok": true}).to_string())
        }),
        "password_generate" => {
            let length = command
                .get("length")
                .and_then(Value::as_u64)
                .unwrap_or(20)
                .clamp(1, 256) as usize;
            let classes = command.get("classes");
            let exclude_ambiguous = command
                .get("exclude_ambiguous")
                .and_then(Value::as_bool)
                .unwrap_or(true);
            let (password, entropy_bits) = generate_password(length, classes, exclude_ambiguous)?;
            Ok(json!({"password": password, "entropy_bits": entropy_bits}).to_string())
        }
        "sync_state" => Ok(json!({
            "dirty": state.dirty,
            "last_sync_unix": state.last_sync_unix,
            "baseline_present": state.baseline.etag.is_some() || state.baseline.sha256.is_some(),
        })
        .to_string()),
        "export_model_json" => with_database(state, |database| {
            let dump = database
                .canonical_json()
                .map_err(|error| FfiError::internal(error.to_string()))?;
            let sha = local_hash(dump.as_bytes());
            Ok(json!({"model": dump, "sha256": sha}).to_string())
        }),
        "diagnose" => with_database(state, |database| {
            let (groups, entries, totp_entries, history) = database_stats(database);
            Ok(json!({
                "format_version": database.format_version.clone(),
                "groups": groups,
                "entries": entries,
                "totp_entries": totp_entries,
                "history_entries": history,
                "write_backend": writer::WRITE_BACKEND,
                "kdf": database.outer.as_ref().and_then(|header| header.kdf.as_ref()).map(kdf_json),
            })
            .to_string())
        }),
        // Read-only view of the encryption parameters the file carries. The app
        // shows them verbatim; it never derives its own opinion from them.
        "database_info" => with_database(state, |database| Ok(kdf_info_json(database))),
        // Explicit, user-initiated KDF change. The cached transformed key belongs
        // to the previous parameters and must not survive.
        "set_kdf" => {
            let wanted = kdf_from_command(command)?;
            let info = with_database_dirty(state, |database| {
                database
                    .set_kdf(wanted)
                    .map_err(|error| FfiError::invalid(error.to_string()))?;
                Ok(kdf_info_json(database))
            })?;
            state.kdf_cache = None;
            Ok(info)
        }
        // KDBX built-in settings (Meta) shown on the database settings page.
        // Changing them marks the model dirty; they reach the file on the next save.
        "database_settings" => {
            with_database(state, |database| Ok(database_settings_json(database)))
        }
        "set_database_settings" => {
            let (recycle, history) = parse_database_settings(command)?;
            let info = with_database_dirty(state, |database| {
                if let Some(enabled) = recycle {
                    database.meta.recycle_bin_enabled = enabled;
                }
                if let Some(items) = history {
                    database.meta.history_max_items = items;
                }
                Ok(database_settings_json(database))
            })?;
            Ok(info)
        }
        other => Err(FfiError::invalid(format!("unknown command: {other}"))),
    }
}
