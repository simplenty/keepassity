// SPDX-License-Identifier: GPL-3.0-or-later
//! JSON projections: KDF and outer-header facts, database settings and stats.

use super::*;

pub(crate) fn parse_group_name(command: &Value) -> Result<String, FfiError> {
    let name = command
        .get("name")
        .and_then(Value::as_str)
        .map(str::trim)
        .filter(|name| !name.is_empty())
        .ok_or_else(|| FfiError::invalid("group name is required"))?;
    Ok(name.to_string())
}

pub(crate) fn kdf_info_json(database: &Database) -> String {
    let header = database.outer.as_ref();
    json!({
        "format_version": database.format_version.clone(),
        // The root group UUID is the stable identity of a KDBX database; the
        // format has no database-level UUID.
        "vault_uuid": database.root.uuid.to_string(),
        "name": database.meta.database_name.clone(),
        "cipher": header.map(|header| cipher_name(&header.cipher)),
        "compression": header.map(|header| compression_name(&header.compression)),
        "kdf": header.and_then(|header| header.kdf.as_ref()).map(kdf_json),
    })
    .to_string()
}

pub(crate) fn database_settings_json(database: &Database) -> String {
    json!({
        "recycle_bin_enabled": database.meta.recycle_bin_enabled,
        "history_max_items": database.meta.history_max_items,
        "history_max_size": database.meta.history_max_size,
    })
    .to_string()
}

/// Fields of `set_database_settings`; unset fields stay as they are.
pub(crate) fn parse_database_settings(
    command: &Value,
) -> Result<(Option<bool>, Option<i64>), FfiError> {
    let recycle = command.get("recycle_bin_enabled").and_then(Value::as_bool);
    let history = command.get("history_max_items").and_then(Value::as_i64);
    if let Some(items) = history {
        if !(0..=10_000).contains(&items) {
            return Err(FfiError::invalid(
                "history_max_items must be between 0 and 10000",
            ));
        }
    }
    if recycle.is_none() && history.is_none() {
        return Err(FfiError::invalid(
            "set_database_settings needs recycle_bin_enabled or history_max_items",
        ));
    }
    Ok((recycle, history))
}

pub(crate) fn kdf_json(kdf: &KdfSettings) -> Value {
    match kdf {
        KdfSettings::Aes { rounds } => json!({
            "type": "aes-kdf",
            "rounds": rounds,
            "mobile_safe": kdf.is_mobile_safe(),
        }),
        KdfSettings::Argon2 {
            kind,
            iterations,
            memory_kib,
            parallelism,
            version,
        } => json!({
            "type": match kind {
                Argon2Kind::D => "argon2d",
                Argon2Kind::Id => "argon2id",
            },
            "memory_kib": memory_kib,
            "memory_mib": memory_kib / 1024,
            "iterations": iterations,
            "parallelism": parallelism,
            "version": version,
            "mobile_safe": kdf.is_mobile_safe(),
        }),
    }
}

pub(crate) fn cipher_name(cipher: &OuterCipher) -> &'static str {
    match cipher {
        OuterCipher::Aes128 => "aes128",
        OuterCipher::Aes256 => "aes256",
        OuterCipher::Twofish => "twofish",
        OuterCipher::ChaCha20 => "chacha20",
    }
}

pub(crate) fn compression_name(compression: &OuterCompression) -> &'static str {
    match compression {
        OuterCompression::None => "none",
        OuterCompression::Gzip => "gzip",
    }
}

/// Parse `{"preset": "..."}` or `{"kdf": {...}}` into KDF settings.
///
/// Validation happens in `Database::set_kdf`, so a custom object that exceeds
/// the reader limits is rejected before anything is written.
pub(crate) fn kdf_from_command(command: &Value) -> Result<KdfSettings, FfiError> {
    if let Some(preset) = command.get("preset").and_then(Value::as_str) {
        return match preset {
            "keepass-classic" | "aes-600k" => Ok(KdfPreset::KeepassClassic.settings()),
            "keepassxc" | "mobile" => Ok(KdfPreset::KeepassXc.settings()),
            "desktop" => Ok(KdfPreset::Desktop.settings()),
            "strong" => Ok(KdfPreset::Strong.settings()),
            other => Err(FfiError::invalid(format!("unknown KDF preset: {other}"))),
        };
    }
    let kdf = command
        .get("kdf")
        .ok_or_else(|| FfiError::invalid("set_kdf needs a preset or a kdf object"))?;
    let kind = kdf
        .get("type")
        .and_then(Value::as_str)
        .unwrap_or("argon2id");
    match kind {
        "aes-kdf" | "aes" => Ok(KdfSettings::Aes {
            rounds: kdf.get("rounds").and_then(Value::as_u64).unwrap_or(600_000),
        }),
        "argon2d" | "argon2id" => {
            let memory_mib = kdf.get("memory_mib").and_then(Value::as_u64).unwrap_or(64);
            let memory_kib = memory_mib.saturating_mul(1024);
            Ok(KdfSettings::Argon2 {
                kind: if kind == "argon2d" {
                    Argon2Kind::D
                } else {
                    Argon2Kind::Id
                },
                iterations: u32::try_from(
                    kdf.get("iterations").and_then(Value::as_u64).unwrap_or(3),
                )
                .unwrap_or(u32::MAX),
                memory_kib: u32::try_from(memory_kib).unwrap_or(u32::MAX),
                parallelism: u32::try_from(
                    kdf.get("parallelism").and_then(Value::as_u64).unwrap_or(2),
                )
                .unwrap_or(u32::MAX),
                version: 0x13,
            })
        }
        other => Err(FfiError::invalid(format!("unknown KDF type: {other}"))),
    }
}

pub(crate) fn database_stats(database: &Database) -> (usize, usize, usize, usize) {
    fn walk(group: &Group, counts: &mut (usize, usize, usize, usize)) {
        counts.0 += 1;
        for entry in &group.entries {
            counts.1 += 1;
            counts.3 += entry.history.len();
            if entry.has_totp() {
                counts.2 += 1;
            }
        }
        for child in &group.groups {
            walk(child, counts);
        }
    }
    let mut counts = (0, 0, 0, 0);
    walk(&database.root, &mut counts);
    counts
}
