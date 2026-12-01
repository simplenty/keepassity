// SPDX-License-Identifier: GPL-3.0-or-later
//! In-memory KDBX model (single source of truth for core and UI).
//!
//! The model is deliberately lossless: every collection keeps the original order,
//! raw XML that the parser does not recognise is stored in [`RawXml`], and binary
//! content is kept as bytes. The KDBX parser/writer (M1-02/M1-03) is responsible
//! for filling and consuming these fields; this module is IO-free.

use serde::{Deserialize, Serialize};
use sha2::Digest;
use std::collections::BTreeMap;
use std::fmt;
use std::str::FromStr;

/// Hex encoding for byte arrays in canonical JSON.
mod hex_bytes {
    use serde::{Deserialize, Deserializer, Serializer};

    pub fn serialize<S: Serializer>(bytes: &[u8], serializer: S) -> Result<S::Ok, S::Error> {
        let mut out = String::with_capacity(bytes.len() * 2);
        for byte in bytes {
            out.push_str(&format!("{byte:02x}"));
        }
        serializer.serialize_str(&out)
    }

    pub fn deserialize<'de, D: Deserializer<'de>>(deserializer: D) -> Result<Vec<u8>, D::Error> {
        let value = String::deserialize(deserializer)?;
        if value.len() % 2 != 0 {
            return Err(serde::de::Error::custom("odd hex length"));
        }
        let mut out = Vec::with_capacity(value.len() / 2);
        for index in (0..value.len()).step_by(2) {
            out.push(
                u8::from_str_radix(&value[index..index + 2], 16)
                    .map_err(serde::de::Error::custom)?,
            );
        }
        Ok(out)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn uuid_roundtrip() {
        let uuid: Uuid = "0123456789abcdef0123456789abcdef"
            .parse()
            .expect("valid uuid");
        assert_eq!(uuid.to_string(), "0123456789abcdef0123456789abcdef");
        let json = serde_json::to_string(&uuid).unwrap();
        assert_eq!(json, "\"0123456789abcdef0123456789abcdef\"");
        let back: Uuid = serde_json::from_str(&json).unwrap();
        assert_eq!(back, uuid);
    }

    #[test]
    fn datetime_parser_handles_kdbx_format() {
        // 1970-01-01T00:00:00Z
        assert_eq!(xml_datetime_to_unix("1970-01-01T00:00:00Z"), Some(0));
        // 2026-10-25T10:00:00Z
        assert_eq!(
            xml_datetime_to_unix("2026-10-25T10:00:00Z"),
            Some(1_792_922_400)
        );
        // fractional seconds are ignored
        assert_eq!(
            xml_datetime_to_unix("2026-10-25T10:00:00.1234567Z"),
            Some(1_792_922_400)
        );
        assert_eq!(xml_datetime_to_unix("not a date"), None);
    }

    #[test]
    fn model_json_roundtrip_keeps_unknown_xml() {
        let mut entry = Entry {
            uuid: Uuid::from_bytes([1u8; 16]),
            ..Entry::default()
        };
        entry.strings.push(StringField {
            key: "Password".into(),
            value: "secret".into(),
            protected: true,
            unknown: Vec::new(),
        });
        entry.unknown.push(RawXml::new("PluginData"));
        let db = Database {
            format_version: "4.1".into(),
            root: Group {
                entries: vec![entry],
                ..Group::default()
            },
            ..Database::default()
        };
        let json = serde_json::to_string(&db).unwrap();
        let back: Database = serde_json::from_str(&json).unwrap();
        assert_eq!(back, db);
        assert!(json.contains("PluginData"));
        assert!(json.contains("\"format_version\":\"4.1\""));
        let canonical = db.canonical_json().unwrap();
        assert!(!canonical.contains("\"secret\""));
        assert!(canonical.contains("sha256:"));
    }
}

mod database;
mod entry;
mod group;
mod meta;
mod outer;
mod rawxml;
mod time;
mod uuid;

pub use database::*;
pub use entry::*;
pub use group::*;
pub use meta::*;
pub use outer::*;
pub use rawxml::*;
pub use time::*;
pub use uuid::*;
