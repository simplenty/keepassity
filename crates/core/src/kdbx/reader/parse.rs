// SPDX-License-Identifier: GPL-3.0-or-later
//! The public read entry point.

use super::*;

/// Parse a KDBX byte buffer into the core model.
///
/// * `password` is used only to derive the key; it never enters errors/dumps.
/// * The returned model keeps `raw_xml` (not serialized) and its SHA-256 so
///   unknown data can be preserved without leaking plaintext XML in dumps.
pub fn parse(bytes: &[u8], password: &str) -> Result<Database, KdbxReadError> {
    let header = bytes
        .get(..12)
        .ok_or_else(|| KdbxReadError::Header("shorter than 12 bytes".to_string()))?;
    let version = detect_version(header).map_err(|error| match error {
        crate::kdbx::KdbxHeaderError::TooShort => {
            KdbxReadError::Corrupt("header shorter than 12 bytes".to_string())
        }
        crate::kdbx::KdbxHeaderError::BadSignature => {
            KdbxReadError::Corrupt("not a KDBX file (bad signature)".to_string())
        }
        crate::kdbx::KdbxHeaderError::UnknownVersion(version) => {
            KdbxReadError::Unsupported(format!("unknown KDBX version word 0x{version:08X}"))
        }
    })?;

    validate_kdf_cost(bytes, version)?;
    let kp = open_with_keepass(bytes, password)?;
    let xml = xml_with_keepass(bytes, password)?;
    let xml_hash = {
        let digest = Sha256::digest(&xml);
        let mut out = String::with_capacity(digest.len() * 2);
        for byte in digest {
            out.push_str(&format!("{byte:02x}"));
        }
        out
    };

    let meta = meta_from(&kp.meta, &kp);
    let root = group_from(&kp.root(), &kp);
    let outer = parse_outer_header(bytes, version);

    let mut deleted_objects: Vec<DeletedObject> = kp
        .deleted_objects
        .iter()
        .map(|(uuid, time)| DeletedObject {
            uuid: uuid_from_display(uuid),
            deletion_time: time.map(format_time).unwrap_or_default(),
        })
        .collect();
    deleted_objects.sort_by_key(|a| a.uuid);

    Ok(Database {
        format_version: version.as_str().to_string(),
        outer,
        meta,
        root,
        deleted_objects,
        unknown: Vec::new(),
        raw_xml: Some(xml),
        raw_xml_sha256: Some(xml_hash),
    })
}
