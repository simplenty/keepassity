// SPDX-License-Identifier: GPL-3.0-or-later
//! KDBX reader: decrypt a KDBX 3.1/4.0/4.1 byte buffer and map it onto the
//! core model.
//!
//! The established `keepass` crate (MIT) performs decryption and KDF work; this
//! module adds the mapping to our model. It performs **no file IO** — callers
//! pass the file bytes. The raw decrypted XML is retained (not serialized) so
//! that unmapped/unknown data is not lost; canonical dumps only expose its
//! SHA-256.

use crate::kdbx::{detect_version, KdbxVersion};
use crate::model::{Argon2Kind, KdfSettings, OuterCipher, OuterCompression, OuterHeader};
use crate::model::{Association, AutoType, Binary, CustomData, CustomDataItem, CustomDataValue};
use crate::model::{Database, DeletedObject, Entry, Group, MemoryProtection, Meta, StringField};
use crate::model::{Times, Uuid};
use keepass::db::{
    AutoType as KpAutoType, CustomDataItem as KpCustomDataItem,
    CustomDataValue as KpCustomDataValue, DataTransferObfuscation, Icon, Times as KpTimes,
};
use keepass::{Database as KpDatabase, DatabaseKey};
use sha2::{Digest, Sha256};
use std::collections::BTreeMap;
use std::fmt;
use std::io::Cursor;
#[cfg(test)]
mod kdf_limit_tests {
    use super::{
        validate_kdbx4_kdf_parameters, validate_kdf_cost, KdbxReadError, KdbxVersion,
        MAX_AES_KDF_ROUNDS, MAX_ARGON2_ITERATIONS, MAX_ARGON2_MEMORY_BYTES, MAX_ARGON2_PARALLELISM,
        VARIANT_BYTE_ARRAY, VARIANT_INT32,
    };

    const UUID_AES: [u8; 16] = [
        0xC9, 0xD9, 0xF3, 0x9A, 0x62, 0x8A, 0x44, 0x60, 0xBF, 0x74, 0x0D, 0x08, 0xC1, 0x8A, 0x4F,
        0xEA,
    ];
    const UUID_ARGON2ID: [u8; 16] = [
        0x9E, 0x29, 0x8B, 0x19, 0x56, 0xDB, 0x47, 0x73, 0xB2, 0x3D, 0xFC, 0x3E, 0xC6, 0xF0, 0xA1,
        0xE6,
    ];

    fn variant_entry(value_type: u8, key: &[u8], value: &[u8]) -> Vec<u8> {
        let mut entry = vec![value_type];
        entry.extend_from_slice(&(key.len() as u32).to_le_bytes());
        entry.extend_from_slice(key);
        entry.extend_from_slice(&(value.len() as u32).to_le_bytes());
        entry.extend_from_slice(value);
        entry
    }

    fn u64_entry(key: &[u8], value: u64) -> Vec<u8> {
        variant_entry(0x05, key, &value.to_le_bytes())
    }

    fn u32_entry(key: &[u8], value: u32) -> Vec<u8> {
        variant_entry(0x04, key, &value.to_le_bytes())
    }

    fn variant_dictionary(entries: &[Vec<u8>]) -> Vec<u8> {
        let mut dictionary = vec![0x00, 0x01];
        for entry in entries {
            dictionary.extend_from_slice(entry);
        }
        dictionary.push(0);
        dictionary
    }

    fn kdbx3_header(rounds: u64) -> Vec<u8> {
        kdbx3_header_with_rounds(&[rounds])
    }

    fn kdbx3_header_with_rounds(rounds: &[u64]) -> Vec<u8> {
        let mut bytes = vec![
            0x03, 0xD9, 0xA2, 0x9A, 0x67, 0xFB, 0x4B, 0xB5, 0x01, 0x00, 0x03, 0x00,
        ];
        for rounds in rounds {
            bytes.push(0x06);
            bytes.extend_from_slice(&8u16.to_le_bytes());
            bytes.extend_from_slice(&rounds.to_le_bytes());
        }
        bytes.push(0x00);
        bytes.extend_from_slice(&4u16.to_le_bytes());
        bytes.extend_from_slice(&[0x0D, 0x0A, 0x0D, 0x0A]);
        bytes
    }

    fn kdbx4_header(dictionary: Vec<u8>) -> Vec<u8> {
        kdbx4_header_with_dictionaries(std::slice::from_ref(&dictionary))
    }

    fn kdbx4_header_with_dictionaries(dictionaries: &[Vec<u8>]) -> Vec<u8> {
        let mut bytes = vec![
            0x03, 0xD9, 0xA2, 0x9A, 0x67, 0xFB, 0x4B, 0xB5, 0x00, 0x00, 0x04, 0x00,
        ];
        for dictionary in dictionaries {
            bytes.push(0x0B);
            bytes.extend_from_slice(&(dictionary.len() as u32).to_le_bytes());
            bytes.extend_from_slice(dictionary);
        }
        bytes.push(0x00);
        bytes.extend_from_slice(&4u32.to_le_bytes());
        bytes.extend_from_slice(&[0x0D, 0x0A, 0x0D, 0x0A]);
        bytes
    }

    fn aes_dictionary(uuid_type: u8, rounds: u64) -> Vec<u8> {
        variant_dictionary(&[
            variant_entry(uuid_type, b"$UUID", &UUID_AES),
            u64_entry(b"R", rounds),
        ])
    }

    fn argon2_dictionary(
        uuid_type: u8,
        uuid: [u8; 16],
        memory: u64,
        iterations: u64,
        parallelism: u32,
    ) -> Vec<u8> {
        variant_dictionary(&[
            variant_entry(uuid_type, b"$UUID", &uuid),
            u64_entry(b"M", memory),
            u64_entry(b"I", iterations),
            u32_entry(b"P", parallelism),
        ])
    }

    fn fixture(name: &str) -> Vec<u8> {
        std::fs::read(format!(
            "{}/../../tests/fixtures/keepass-rs/{name}",
            env!("CARGO_MANIFEST_DIR")
        ))
        .expect("fixture")
    }

    /// Return the payload of KDBX 4 header field 11 from raw file bytes.
    fn kdbx4_kdf_dictionary(bytes: &[u8]) -> &[u8] {
        let mut offset = 12usize;
        while offset < bytes.len() {
            let field = bytes[offset];
            if field == 0 {
                break;
            }
            let length = u32::from_le_bytes(
                bytes[offset + 1..offset + 5]
                    .try_into()
                    .expect("length checked"),
            ) as usize;
            let start = offset + 5;
            let end = start + length;
            if field == 11 {
                return &bytes[start..end];
            }
            offset = end;
        }
        panic!("fixture has no KDF parameters field");
    }

    /// Overwrite the little-endian `u64` value of a key inside a dictionary.
    fn set_dictionary_u64(dictionary: &mut [u8], key: &[u8], value: u64) {
        let mut offset = 2usize;
        while offset < dictionary.len() {
            offset += 1; // value type
            let key_length = u32::from_le_bytes(
                dictionary[offset..offset + 4]
                    .try_into()
                    .expect("length checked"),
            ) as usize;
            offset += 4;
            let key_end = offset + key_length;
            let this_key = &dictionary[offset..key_end];
            offset = key_end;
            let value_length = u32::from_le_bytes(
                dictionary[offset..offset + 4]
                    .try_into()
                    .expect("length checked"),
            ) as usize;
            offset += 4;
            if this_key == key && value_length == 8 {
                dictionary[offset..offset + 8].copy_from_slice(&value.to_le_bytes());
                return;
            }
            offset += value_length;
        }
        panic!("key not found in dictionary");
    }

    #[test]
    fn normal_kdbx31_rounds_pass() {
        assert!(validate_kdf_cost(&kdbx3_header(600_000), KdbxVersion::V3_1).is_ok());
        assert!(validate_kdf_cost(&kdbx3_header(MAX_AES_KDF_ROUNDS), KdbxVersion::V3_1).is_ok());
    }

    #[test]
    fn extreme_kdbx31_rounds_are_rejected() {
        let error = validate_kdf_cost(&kdbx3_header(MAX_AES_KDF_ROUNDS + 1), KdbxVersion::V3_1)
            .expect_err("an extreme round count must be rejected");
        assert!(matches!(error, KdbxReadError::Unsupported(_)));
    }

    #[test]
    fn duplicate_kdbx3_round_fields_are_rejected() {
        let bytes = kdbx3_header_with_rounds(&[600_000, MAX_AES_KDF_ROUNDS + 1]);
        let error = validate_kdf_cost(&bytes, KdbxVersion::V3_1)
            .expect_err("duplicate KDF fields must not be validated selectively");
        assert!(matches!(error, KdbxReadError::Header(_)));
    }

    #[test]
    fn normal_argon2id_parameters_pass() {
        let bytes = kdbx4_header(argon2_dictionary(
            VARIANT_BYTE_ARRAY,
            UUID_ARGON2ID,
            128 * 1024 * 1024,
            6,
            4,
        ));
        assert!(validate_kdf_cost(&bytes, KdbxVersion::V4_0).is_ok());
    }

    #[test]
    fn extreme_argon2_parameters_are_rejected() {
        for (memory, iterations, parallelism) in [
            (MAX_ARGON2_MEMORY_BYTES + 1, 1, 1),
            (128 * 1024 * 1024, MAX_ARGON2_ITERATIONS + 1, 1),
            (128 * 1024 * 1024, 1, MAX_ARGON2_PARALLELISM + 1),
            (2 * 1024 * 1024 * 1024, 8, 4), // within per-field caps, over the work cap
        ] {
            let bytes = kdbx4_header(argon2_dictionary(
                VARIANT_BYTE_ARRAY,
                UUID_ARGON2ID,
                memory,
                iterations,
                parallelism,
            ));
            assert!(
                validate_kdf_cost(&bytes, KdbxVersion::V4_0).is_err(),
                "memory={memory} iterations={iterations} parallelism={parallelism} must be rejected"
            );
        }
    }

    #[test]
    fn normal_aes_kdf_in_kdbx4_passes() {
        let dictionary = aes_dictionary(VARIANT_BYTE_ARRAY, 600_000);
        assert!(validate_kdf_cost(&kdbx4_header(dictionary), KdbxVersion::V4_0).is_ok());
    }

    #[test]
    fn byte_array_kdf_with_extreme_aes_rounds_is_rejected() {
        // Legal KDBX 4 stores `$UUID` as a ByteArray (0x42). Before the fix
        // this file was not recognised and the AES-KDF limit was skipped.
        let dictionary = aes_dictionary(VARIANT_BYTE_ARRAY, 30_000_000);
        let error = validate_kdf_cost(&kdbx4_header(dictionary), KdbxVersion::V4_0)
            .expect_err("a 30M-round ByteArray KDF must be rejected");
        assert!(matches!(error, KdbxReadError::Unsupported(_)));
    }

    #[test]
    fn legacy_int32_uuid_is_still_validated() {
        let dictionary = aes_dictionary(VARIANT_INT32, 30_000_000);
        let error = validate_kdf_cost(&kdbx4_header(dictionary), KdbxVersion::V4_0)
            .expect_err("the legacy 0x0C shape must be validated too");
        assert!(matches!(error, KdbxReadError::Unsupported(_)));
    }

    #[test]
    fn duplicate_kdbx4_kdf_fields_are_rejected() {
        let first = aes_dictionary(VARIANT_BYTE_ARRAY, 600_000);
        let second = aes_dictionary(VARIANT_BYTE_ARRAY, 30_000_000);
        let bytes = kdbx4_header_with_dictionaries(&[first, second]);
        let error = validate_kdf_cost(&bytes, KdbxVersion::V4_0)
            .expect_err("duplicate KDF-fields must not be validated selectively");
        assert!(matches!(error, KdbxReadError::Header(_)));
    }

    #[test]
    fn real_kdbx4_fixture_headers_pass_validation() {
        for name in [
            "test_db_kdbx4_with_password_aes.kdbx",
            "test_db_kdbx4_with_password_argon2id.kdbx",
            "test_db_kdbx41_with_password_aes.kdbx",
        ] {
            let bytes = fixture(name);
            assert!(
                validate_kdf_cost(&bytes, KdbxVersion::V4_0).is_ok(),
                "{name} must pass the KDF safety limits"
            );
        }
    }

    #[test]
    fn real_fixture_byte_array_uuid_is_seen_and_extremes_are_rejected() {
        let bytes = fixture("test_db_kdbx4_with_password_aes.kdbx");
        let dictionary = kdbx4_kdf_dictionary(&bytes);
        // The real header uses 0x42; the validator must parse it (it had only
        // accepted 0x0C, so every real database silently bypassed the limit).
        validate_kdbx4_kdf_parameters(dictionary).expect("real fixture KDF is normal");
        let mut mutated = dictionary.to_vec();
        set_dictionary_u64(&mut mutated, b"R", 30_000_000);
        let error = validate_kdbx4_kdf_parameters(&mutated)
            .expect_err("an extreme round count in a real header shape must be rejected");
        assert!(matches!(error, KdbxReadError::Unsupported(_)));
    }

    #[test]
    fn unknown_kdf_is_left_to_the_reader() {
        let dictionary =
            variant_dictionary(&[variant_entry(VARIANT_BYTE_ARRAY, b"$UUID", &[0x42; 16])]);
        assert!(validate_kdf_cost(&kdbx4_header(dictionary), KdbxVersion::V4_0).is_ok());
    }
}

#[cfg(test)]
mod meta_default_tests {
    use super::meta_from;
    use crate::model::{DEFAULT_HISTORY_MAX_ITEMS, DEFAULT_HISTORY_MAX_SIZE};

    #[test]
    fn omitted_meta_elements_use_keepass_defaults() {
        let meta = keepass::db::Meta {
            recyclebin_enabled: None,
            history_max_items: None,
            history_max_size: None,
            ..keepass::db::Meta::default()
        };
        let mapped = meta_from(&meta, &keepass::Database::new());
        assert!(mapped.recycle_bin_enabled);
        assert_eq!(mapped.history_max_items, DEFAULT_HISTORY_MAX_ITEMS);
        assert_eq!(mapped.history_max_size, DEFAULT_HISTORY_MAX_SIZE);
    }

    #[test]
    fn explicit_meta_limits_are_preserved() {
        let meta = keepass::db::Meta {
            recyclebin_enabled: Some(false),
            history_max_items: Some(0),
            history_max_size: Some(-1),
            ..keepass::db::Meta::default()
        };
        let mapped = meta_from(&meta, &keepass::Database::new());
        assert!(!mapped.recycle_bin_enabled);
        assert_eq!(mapped.history_max_items, 0);
        assert_eq!(mapped.history_max_size, -1);
    }
}

mod convert;
mod error;
mod header;
mod limits;
mod parse;
mod parser;

use convert::*;
pub use error::*;
use header::*;
use limits::*;
pub use parse::*;
use parser::*;
