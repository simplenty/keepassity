// SPDX-License-Identifier: GPL-3.0-or-later
//! `kdf`: inspect and explicitly change the encryption parameters a file carries.
//!
//! Two modes, both IO-only on top of the core (the core stays IO-free):
//!
//! * `kdf <file>` prints what the header says, so a user can check a file a
//!   phone refused to open.
//! * `kdf <in> --out <out> [--set <spec> | --from-backup <file>]` re-encrypts
//!   with new parameters. Nothing is written until the output has been read
//!   back and its header matches the request.
//!
//! Saving never changes a database's KDF on its own; this command is the
//! explicit path, and `--from-backup` restores the parameters recorded in an
//! earlier copy (for example the app's pre-save backup).

use keepassity_core::kdbx::{reader, writer};
use keepassity_core::model::{Argon2Kind, Database, KdfPreset, KdfSettings};
use serde_json::{json, Value};
use std::path::Path;

/// Run `kdf` with the arguments after the command name.
pub fn run(args: &[String], password: &str) -> Result<i32, String> {
    let input = args
        .get(2)
        .ok_or_else(|| "missing <file.kdbx>".to_string())?
        .clone();
    let set = crate::arg_value(args, "--set");
    let from_backup = crate::arg_value(args, "--from-backup");
    let output = crate::arg_value(args, "--out");

    let bytes = std::fs::read(&input).map_err(|error| format!("cannot open {input}: {error}"))?;
    let database =
        reader::parse(&bytes, password).map_err(|error| format!("cannot open KDBX: {error}"))?;

    let Some(output) = output else {
        if set.is_some() || from_backup.is_some() {
            return Err("--set/--from-backup need --out <file.kdbx>".to_string());
        }
        println!(
            "{}",
            serde_json::to_string_pretty(&report(&input, &database))
                .map_err(|error| error.to_string())?
        );
        return Ok(0);
    };

    if Path::new(&output) == Path::new(&input) {
        return Err("refusing to write: input and output are the same path".to_string());
    }
    if Path::new(&output).exists() && !args.iter().any(|arg| arg == "--overwrite") {
        return Err(format!(
            "refusing to overwrite existing output {output} (pass --overwrite)"
        ));
    }
    if let Some(parent) = Path::new(&output).parent() {
        if !parent.as_os_str().is_empty() && !parent.exists() {
            return Err(format!(
                "output directory does not exist: {}",
                parent.display()
            ));
        }
    }

    let wanted = match (set, from_backup) {
        (Some(_), Some(_)) => {
            return Err("use either --set or --from-backup, not both".to_string());
        }
        (Some(spec), None) => parse_spec(&spec)?,
        (None, Some(backup)) => {
            let backup_bytes =
                std::fs::read(&backup).map_err(|error| format!("cannot open {backup}: {error}"))?;
            let backup_database = reader::parse(&backup_bytes, password)
                .map_err(|error| format!("cannot open KDBX {backup}: {error}"))?;
            current_kdf(&backup_database)
                .ok_or_else(|| format!("{backup} carries no KDF settings in its outer header"))?
        }
        (None, None) => {
            return Err("nothing to change: pass --set <spec> or --from-backup <file>".to_string());
        }
    };

    let before = current_kdf(&database);
    let mut database = database;
    database
        .set_kdf(wanted.clone())
        .map_err(|error| format!("cannot apply KDF: {error}"))?;
    let written = writer::write_model(&database, password)
        .map_err(|error| format!("cannot write KDBX: {error}"))?;

    // Read the result back before it touches the disk: the header is what other
    // clients read, so a mismatch here means the file is not what was asked for.
    let verified = reader::parse(&written, password)
        .map_err(|error| format!("the rewritten database is unreadable: {error}"))?;
    let after = current_kdf(&verified)
        .ok_or_else(|| "the rewritten database lost its KDF header".to_string())?;
    if after != wanted {
        return Err("the rewritten header does not match the requested KDF".to_string());
    }

    std::fs::write(&output, &written).map_err(|error| format!("cannot write {output}: {error}"))?;

    println!(
        "{}",
        serde_json::to_string_pretty(&json!({
            "status": "ok",
            "input": input,
            "output": output,
            "bytes": written.len(),
            "kdf_before": kdf_value(before.as_ref()),
            "kdf_after": kdf_value(Some(&after)),
            "verified": true,
        }))
        .map_err(|error| error.to_string())?
    );
    Ok(0)
}

fn report(path: &str, database: &Database) -> Value {
    json!({
        "status": "ok",
        "file": path,
        "format_version": database.format_version,
        "cipher": database.outer.as_ref().map(|header| cipher_name(header)),
        "compression": database.outer.as_ref().map(|header| compression_name(header)),
        "kdf": kdf_value(current_kdf(database).as_ref()),
    })
}

fn current_kdf(database: &Database) -> Option<KdfSettings> {
    database
        .outer
        .as_ref()
        .and_then(|header| header.kdf.clone())
}

fn kdf_value(kdf: Option<&KdfSettings>) -> Value {
    let Some(kdf) = kdf else {
        return Value::Null;
    };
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
            "memory_mib": memory_kib / 1024,
            "iterations": iterations,
            "parallelism": parallelism,
            "version": version,
            "mobile_safe": kdf.is_mobile_safe(),
        }),
    }
}

fn cipher_name(header: &keepassity_core::model::OuterHeader) -> &'static str {
    use keepassity_core::model::OuterCipher;
    match header.cipher {
        OuterCipher::Aes128 => "aes128",
        OuterCipher::Aes256 => "aes256",
        OuterCipher::Twofish => "twofish",
        OuterCipher::ChaCha20 => "chacha20",
    }
}

fn compression_name(header: &keepassity_core::model::OuterHeader) -> &'static str {
    use keepassity_core::model::OuterCompression;
    match header.compression {
        OuterCompression::None => "none",
        OuterCompression::Gzip => "gzip",
    }
}

/// Parse `keepass-classic`, `keepassxc`, `desktop`, `strong`, `aes:<rounds>` or
/// `argon2id:<mib>:<iterations>:<parallelism>`.
fn parse_spec(spec: &str) -> Result<KdfSettings, String> {
    let kdf = match spec {
        "keepass-classic" | "aes" | "aes-600k" | "legacy" => KdfPreset::KeepassClassic.settings(),
        "keepassxc" | "mobile" => KdfPreset::KeepassXc.settings(),
        "desktop" => KdfPreset::Desktop.settings(),
        "strong" => KdfPreset::Strong.settings(),
        other => {
            let parts: Vec<&str> = other.split(':').collect();
            match parts.as_slice() {
                ["aes", rounds] => KdfSettings::Aes {
                    rounds: rounds
                        .parse()
                        .map_err(|_| format!("{other}: rounds must be a number"))?,
                },
                [kind @ ("argon2id" | "argon2d"), memory, iterations, parallelism] => {
                    let memory_mib: u64 = memory
                        .parse()
                        .map_err(|_| format!("{other}: memory must be MiB as a number"))?;
                    KdfSettings::Argon2 {
                        kind: if *kind == "argon2d" {
                            Argon2Kind::D
                        } else {
                            Argon2Kind::Id
                        },
                        memory_kib: u32::try_from(memory_mib.saturating_mul(1024))
                            .map_err(|_| format!("{other}: memory is too large"))?,
                        iterations: iterations
                            .parse()
                            .map_err(|_| format!("{other}: iterations must be a number"))?,
                        parallelism: parallelism
                            .parse()
                            .map_err(|_| format!("{other}: parallelism must be a number"))?,
                        version: 0x13,
                    }
                }
                _ => {
                    return Err(format!(
                        "unknown KDF spec {other}: use keepass-classic, keepassxc, desktop, \
                         strong, aes:<rounds> or argon2id:<mib>:<iterations>:<parallelism>"
                    ));
                }
            }
        }
    };
    kdf.validate()
        .map_err(|error| format!("{spec} is not a usable KDF: {error}"))?;
    Ok(kdf)
}
