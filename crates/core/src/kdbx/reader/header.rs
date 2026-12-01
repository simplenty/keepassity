// SPDX-License-Identifier: GPL-3.0-or-later
//! Parsing the outer header and its KDF settings.

use super::*;

/// Read the KDBX4 outer header fields that the writer must preserve. Returns
/// `None` for KDBX 3.1 (the writer intentionally upgrades it to KDBX 4) or a
/// header whose cipher/compression is unknown to the write backend.
pub(crate) fn parse_outer_header(bytes: &[u8], version: KdbxVersion) -> Option<OuterHeader> {
    if !matches!(version, KdbxVersion::V4_0 | KdbxVersion::V4_1) {
        return None;
    }
    let mut offset = 12usize;
    let mut cipher: Option<OuterCipher> = None;
    let mut compression: Option<OuterCompression> = None;
    let mut kdf: Option<KdfSettings> = None;
    let mut public_custom_data: Option<Vec<u8>> = None;
    while let Some(value) = bytes.get(offset) {
        let field = *value;
        if field == 0 {
            break;
        }
        let length = read_le_u32(bytes, offset + 1)? as usize;
        let start = offset + 5;
        let end = start.checked_add(length)?;
        let payload = bytes.get(start..end)?;
        match field {
            2 if payload.len() == 16 => {
                let mut uuid = [0u8; 16];
                uuid.copy_from_slice(payload);
                cipher = match uuid {
                    CIPHER_AES128 => Some(OuterCipher::Aes128),
                    CIPHER_AES256 => Some(OuterCipher::Aes256),
                    CIPHER_TWOFISH => Some(OuterCipher::Twofish),
                    CIPHER_CHACHA20 => Some(OuterCipher::ChaCha20),
                    _ => return None,
                };
            }
            3 if payload.len() == 4 => {
                compression = match read_le_u32(payload, 0)? {
                    0 => Some(OuterCompression::None),
                    1 => Some(OuterCompression::Gzip),
                    _ => return None,
                };
            }
            11 => kdf = parse_kdf_settings(payload),
            12 => public_custom_data = Some(payload.to_vec()),
            _ => {}
        }
        offset = end;
    }
    Some(OuterHeader {
        version: version.as_str().to_string(),
        cipher: cipher?,
        compression: compression?,
        kdf,
        public_custom_data,
    })
}

/// Parse a KDBX4 VariantDictionary KDF block into the model settings.
pub(crate) fn parse_kdf_settings(payload: &[u8]) -> Option<KdfSettings> {
    let mut offset = 2usize;
    let mut uuid: Option<[u8; 16]> = None;
    let mut rounds: Option<u64> = None;
    let mut memory_bytes: Option<u64> = None;
    let mut iterations: Option<u64> = None;
    let mut parallelism: Option<u32> = None;
    let mut argon_version: Option<u32> = None;
    while offset < payload.len() {
        let value_type = *payload.get(offset)?;
        offset += 1;
        if value_type == 0 {
            break;
        }
        let key_length = read_le_u32(payload, offset)? as usize;
        offset += 4;
        let key_end = offset.checked_add(key_length)?;
        let key = payload.get(offset..key_end)?;
        offset = key_end;
        let value_length = read_le_u32(payload, offset)? as usize;
        offset += 4;
        let value_end = offset.checked_add(value_length)?;
        let value = payload.get(offset..value_end)?;
        offset = value_end;
        match key {
            b"$UUID"
                if matches!(value_type, VARIANT_BYTE_ARRAY | VARIANT_INT32)
                    && value.len() == 16 =>
            {
                let mut parsed = [0u8; 16];
                parsed.copy_from_slice(value);
                uuid = Some(parsed);
            }
            b"R" if value_type == 0x05 => rounds = read_le_u64(value, 0),
            b"M" if value_type == 0x05 => memory_bytes = read_le_u64(value, 0),
            b"I" if value_type == 0x05 => iterations = read_le_u64(value, 0),
            b"P" if value_type == 0x04 => parallelism = read_le_u32(value, 0),
            b"V" if value_type == 0x04 => argon_version = read_le_u32(value, 0),
            _ => {}
        }
    }
    let uuid = uuid?;
    match uuid {
        UUID_AES_KDF => Some(KdfSettings::Aes { rounds: rounds? }),
        UUID_ARGON2D | UUID_ARGON2ID => {
            let memory_bytes = memory_bytes?;
            if memory_bytes % 1024 != 0 {
                // The backend represents Argon2 memory in KiB; do not round a
                // user's KDF silently.
                return None;
            }
            let memory_kib = u32::try_from(memory_bytes / 1024).ok()?;
            let iterations = u32::try_from(iterations?).ok()?;
            Some(KdfSettings::Argon2 {
                kind: if uuid == UUID_ARGON2ID {
                    Argon2Kind::Id
                } else {
                    Argon2Kind::D
                },
                iterations,
                memory_kib,
                parallelism: parallelism?,
                version: argon_version.unwrap_or(0x13),
            })
        }
        _ => None,
    }
}
