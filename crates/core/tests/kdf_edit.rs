// SPDX-License-Identifier: GPL-3.0-or-later
//! Changing a database's KDF is an explicit edit that must reach the header.
//!
//! The write backend takes the KDF from the save cache, so a save that reuses a
//! cache derived for the old parameters would silently keep them. These tests
//! pin both paths (change then save with and without a stale cache), the
//! untouched preserve path, and the validation gate that keeps this backend from
//! writing a file its own reader would refuse.

use keepassity_core::kdbx::{reader, writer};
use keepassity_core::model::{Argon2Kind, Database, KdfError, KdfPreset, KdfSettings};

const PASSWORD: &str = "kdf-edit-test";
/// The parameters a new database starts with (ADR-0031 interoperable baseline).
const DEFAULT_ARGON2ID: KdfSettings = KdfSettings::Argon2 {
    kind: Argon2Kind::Id,
    iterations: 3,
    memory_kib: 64 * 1024,
    parallelism: 2,
    version: 0x13,
};

fn new_database() -> Database {
    let bytes = writer::create_empty("kdf-edit", PASSWORD).expect("create a database");
    reader::parse(&bytes, PASSWORD).expect("parse the new database")
}

fn header_kdf(db: &Database) -> KdfSettings {
    db.outer
        .as_ref()
        .and_then(|header| header.kdf.clone())
        .expect("a KDBX 4 database carries a KDF in its header")
}

#[test]
fn every_preset_reaches_the_saved_header() {
    for preset in KdfPreset::ALL {
        let mut db = new_database();
        let wanted = preset.settings();
        db.set_kdf(wanted.clone()).expect("preset is valid");
        let bytes = writer::write_model(&db, PASSWORD).expect("write");
        let reopened = reader::parse(&bytes, PASSWORD).expect("reopen");
        assert_eq!(header_kdf(&reopened), wanted, "preset {preset:?}");
    }
}

#[test]
fn a_stale_cache_does_not_override_a_new_kdf() {
    let mut db = new_database();
    db.set_kdf(KdfPreset::KeepassXc.settings()).expect("valid");
    let (_, cache) = writer::write_model_cached(&db, PASSWORD, None).expect("first save");

    let wanted = KdfPreset::Strong.settings();
    db.set_kdf(wanted.clone()).expect("valid");
    // Hand the writer the cache derived for the previous parameters: it must let
    // go of it and derive again, otherwise the header keeps the old 64 MiB.
    let (bytes, _) = writer::write_model_cached(&db, PASSWORD, Some(&cache)).expect("second save");

    let reopened = reader::parse(&bytes, PASSWORD).expect("reopen");
    assert_eq!(
        header_kdf(&reopened),
        wanted,
        "a stale KDF cache must not win over an explicit edit"
    );
}

#[test]
fn an_unchanged_kdf_keeps_reusing_the_cache() {
    let mut db = new_database();
    db.set_kdf(KdfPreset::KeepassXc.settings()).expect("valid");
    let (_, cache) = writer::write_model_cached(&db, PASSWORD, None).expect("first save");
    let (bytes, _) = writer::write_model_cached(&db, PASSWORD, Some(&cache)).expect("second save");
    let reopened = reader::parse(&bytes, PASSWORD).expect("reopen");
    assert_eq!(header_kdf(&reopened), KdfPreset::KeepassXc.settings());
}

#[test]
fn saving_without_an_edit_preserves_the_source_parameters() {
    let mut db = new_database();
    db.set_kdf(KdfSettings::Aes { rounds: 600_000 })
        .expect("valid");
    let bytes = writer::write_model(&db, PASSWORD).expect("write");
    let reopened = reader::parse(&bytes, PASSWORD).expect("reopen");
    assert_eq!(header_kdf(&reopened), KdfSettings::Aes { rounds: 600_000 });

    let second = writer::write_model(&reopened, PASSWORD).expect("second write");
    let reopened_again = reader::parse(&second, PASSWORD).expect("reopen again");
    assert_eq!(
        header_kdf(&reopened_again),
        KdfSettings::Aes { rounds: 600_000 },
        "a save without an edit must not rewrite the KDF"
    );
}

#[test]
fn extreme_parameters_are_rejected_before_they_can_be_written() {
    let mut db = new_database();
    let error = db
        .set_kdf(KdfSettings::Argon2 {
            kind: Argon2Kind::Id,
            iterations: 1,
            memory_kib: 3 * 1024 * 1024,
            parallelism: 2,
            version: 0x13,
        })
        .expect_err("3 GiB exceeds the reader limit");
    assert!(matches!(error, KdfError::Argon2Memory { .. }));
    assert_eq!(
        header_kdf(&db),
        DEFAULT_ARGON2ID,
        "a rejected edit must leave the model untouched"
    );
}

/// The owner's database shape: KDBX 4.1 with AES-KDF. Restoring that profile and
/// switching to the mobile profile must both keep the 4.1 outer format, which is
/// what an older save of the real vault destroyed.
#[test]
fn a_kdbx41_source_keeps_its_version_while_the_kdf_changes() {
    let bytes = std::fs::read(format!(
        "{}/../../tests/fixtures/keepass-rs/test_db_kdbx41_with_password_aes.kdbx",
        env!("CARGO_MANIFEST_DIR")
    ))
    .expect("4.1 fixture");
    let mut db = reader::parse(&bytes, "demopass").expect("fixture opens");
    assert_eq!(db.format_version, "4.1");

    db.set_kdf(KdfPreset::KeepassClassic.settings())
        .expect("600 000 AES-KDF rounds are valid");
    let restored = writer::write_model(&db, "demopass").expect("write");
    let reopened = reader::parse(&restored, "demopass").expect("reopen");
    assert_eq!(
        reopened.format_version, "4.1",
        "restoring the parameters must not downgrade the outer format"
    );
    assert_eq!(header_kdf(&reopened), KdfPreset::KeepassClassic.settings());

    let mut db = reopened;
    db.set_kdf(KdfPreset::KeepassXc.settings()).expect("valid");
    let mobile = writer::write_model(&db, "demopass").expect("write");
    let reopened = reader::parse(&mobile, "demopass").expect("reopen");
    assert_eq!(reopened.format_version, "4.1");
    assert_eq!(header_kdf(&reopened), KdfPreset::KeepassXc.settings());
}
