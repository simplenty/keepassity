// SPDX-License-Identifier: GPL-3.0-or-later
//! `verify`: independent structural comparison of two KDBX files.
//!
//! Reading uses the project's established read path (`keepass 0.17`). Nothing
//! is written; failure messages contain entry UUIDs and field names only — never
//! field values, passwords or TOTP secrets.

use keepass::db::{CustomDataValue, GroupRef};
use keepass::{Database, DatabaseKey};
use keepassity_core::kdbx::detect_version;
use serde::Serialize;
use sha2::{Digest, Sha256};
use std::collections::{BTreeMap, BTreeSet};
use std::fs::File;
use std::io::Read;

/// Run `keepassity-cli verify <original.kdbx> <modified.kdbx>`.
pub fn run(args: &[String], password: &str) -> Result<i32, String> {
    let original_path = args
        .get(2)
        .ok_or_else(|| "missing <original.kdbx>".to_string())?;
    let modified_path = args
        .get(3)
        .ok_or_else(|| "missing <modified.kdbx>".to_string())?;

    let original = dump(original_path, password)?;
    let modified = dump(modified_path, password)?;
    let expect_title = match (
        crate::arg_value(args, "--expect-title-old"),
        crate::arg_value(args, "--expect-title-new"),
    ) {
        (Some(old), Some(new)) => Some((old, new)),
        _ => None,
    };
    let allow_empty_standard_fields = args.iter().any(|a| a == "--allow-empty-standard-fields");
    let failures = compare(
        &original,
        &modified,
        expect_title,
        allow_empty_standard_fields,
    );
    let pass = failures.is_empty();
    for failure in &failures {
        println!("FAIL: {failure}");
    }
    if pass {
        println!("PASS: all compared fields preserved");
    }
    let summary = serde_json::json!({
        "pass": pass,
        "original_version": original.version,
        "modified_version": modified.version,
        "original_entries": original.entries.len(),
        "modified_entries": modified.entries.len(),
        "original_groups": original.groups.len(),
        "modified_groups": modified.groups.len(),
        "original_attachments": original.entries.iter().map(|e| e.attachments.len()).sum::<usize>(),
        "modified_attachments": modified.entries.iter().map(|e| e.attachments.len()).sum::<usize>(),
        "original_deleted_objects": original.deleted_objects.len(),
        "modified_deleted_objects": modified.deleted_objects.len(),
        "protected_fields": original.xml.protected_total,
        "modified_protected_fields": modified.xml.protected_total,
        "failures": failures,
    });
    println!(
        "{}",
        serde_json::to_string(&summary).map_err(|e| format!("json: {e}"))?
    );
    Ok(if pass { 0 } else { 1 })
}

mod compare;
mod dump;
mod io;

use compare::*;
use dump::*;
use io::*;
