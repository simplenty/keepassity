// SPDX-License-Identifier: GPL-3.0-or-later
//! Locks the Argon2id parameters used for databases this backend creates.
//!
//! They are the interoperable baseline, not a calibration of this machine: a
//! database is shared across devices and the weakest client decides, so a new
//! file starts at 64 MiB / I=3 / P=2, the KeePassXC default order of magnitude.
//! Mobile clients (iOS AutoFill extensions in particular) have far less memory
//! than a desktop, and a database that cannot be opened on the phone is not
//! protected, it is broken. The stronger 128 MiB / 6 / 4 set remains available
//! as an explicit desktop-only choice (ADR-0031).
//!
//! Existing databases keep the parameters recorded in their own header; changing
//! them is an explicit user action, never a side effect of saving
//! (`crates/core/tests/kdf_edit.rs` pins that).
//!
//! `default_argon2id` is the single source of truth in the vendored format
//! crate; this test pins the values the product depends on so an accidental
//! vendor sync cannot silently move them.

use keepassxcr::crypto::{KdfConfig, KdfType};

/// A new database written through the product write path must carry the
/// baseline parameters in its header (the header is what other KeePass clients
/// read), and that header must equal the backend default.
#[test]
fn new_database_header_uses_the_interoperable_argon2id_parameters() {
    let bytes =
        keepassity_core::kdbx::writer::create_empty("kdf-defaults-test", "kdf-defaults-test")
            .expect("create a new database");

    let credentials = keepassxcr::Credentials::password("kdf-defaults-test");
    let file = keepassxcr::format::read_kdbx_bytes(&bytes, &credentials)
        .expect("the written database must be readable");

    match (file.kdf, KdfConfig::default_argon2id()) {
        (
            KdfConfig::Argon2 {
                kind,
                iterations,
                memory_kib,
                parallelism,
                version,
                ..
            },
            KdfConfig::Argon2 {
                kind: default_kind,
                iterations: default_iterations,
                memory_kib: default_memory,
                parallelism: default_parallelism,
                version: default_version,
                ..
            },
        ) => {
            assert_eq!(kind, KdfType::Argon2id, "new databases use Argon2id");
            assert_eq!(kind, default_kind);
            assert_eq!(
                memory_kib,
                64 * 1024,
                "64 MiB: the level mobile clients open, matching KeePassXC"
            );
            assert_eq!(memory_kib, default_memory);
            assert_eq!(iterations, 3, "I=3 keeps the unlock cost modest");
            assert_eq!(iterations, default_iterations);
            assert_eq!(parallelism, 2, "P=2 matches the 64 MiB KeePassXC profile");
            assert_eq!(parallelism, default_parallelism);
            assert_eq!(version, 0x13, "Argon2 version 1.3 (0x13)");
            assert_eq!(version, default_version);
        }
        (written, default) => panic!("expected Argon2id headers, got {written:?} / {default:?}"),
    }
}

/// The presets the UI offers are the same values the core writes.
#[test]
fn presets_match_their_names_and_stay_inside_the_reader_limits() {
    use keepassity_core::model::{KdfPreset, KdfSettings};

    for preset in KdfPreset::ALL {
        preset
            .settings()
            .validate()
            .unwrap_or_else(|error| panic!("{preset:?} is not valid: {error}"));
    }

    assert_eq!(
        KdfPreset::KeepassClassic.settings(),
        KdfSettings::Aes { rounds: 600_000 }
    );
    assert_eq!(
        KdfPreset::KeepassXc.settings(),
        KdfSettings::Argon2 {
            kind: keepassity_core::model::Argon2Kind::Id,
            iterations: 3,
            memory_kib: 64 * 1024,
            parallelism: 2,
            version: 0x13,
        }
    );
    assert!(KdfPreset::KeepassXc.settings().is_mobile_safe());
    assert!(!KdfPreset::Desktop.settings().is_mobile_safe());
}
