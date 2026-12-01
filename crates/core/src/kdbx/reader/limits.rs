// SPDX-License-Identifier: GPL-3.0-or-later
//! KDF and header limits, the little-endian readers and the validation that
//! refuses a database whose KDF parameters would hang or exhaust the machine.

use super::*;

/// Upper bounds for the key-derivation work a KDBX file may ask for.
///
/// The header is untrusted input: it can name arbitrary KDF parameters, and the
/// reader would otherwise spend unbounded time (or memory) deriving a key from a
/// hostile file before even noticing a wrong password. The daily fuzzing job
/// found exactly that shape (a KDBX 3.1 header with ~2e18 AES-KDF rounds made the
/// reader run for minutes). The limits are far above real-world databases - the
/// writer's default is 128 MiB / 6 iterations / 4 lanes, about 0.7 s - and only
/// reject requests that are clearly meant to exhaust the machine.
pub(crate) const MAX_AES_KDF_ROUNDS: u64 = 10_000_000;
pub(crate) const MAX_ARGON2_MEMORY_BYTES: u64 = 2 * 1024 * 1024 * 1024;
pub(crate) const MAX_ARGON2_ITERATIONS: u64 = 64;
pub(crate) const MAX_ARGON2_PARALLELISM: u32 = 16;
/// `memory (MiB) * iterations` bound; about eight times the write default.
pub(crate) const MAX_ARGON2_WORK_MIB_ITERATIONS: u64 = 6_144;

pub(crate) const UUID_AES_KDF: [u8; 16] = [
    0xC9, 0xD9, 0xF3, 0x9A, 0x62, 0x8A, 0x44, 0x60, 0xBF, 0x74, 0x0D, 0x08, 0xC1, 0x8A, 0x4F, 0xEA,
];
pub(crate) const UUID_ARGON2D: [u8; 16] = [
    0xEF, 0x63, 0x6D, 0xDF, 0x8C, 0x29, 0x44, 0x4B, 0x91, 0xF7, 0xA9, 0xA4, 0x03, 0xE3, 0x0A, 0x0C,
];
pub(crate) const UUID_ARGON2ID: [u8; 16] = [
    0x9E, 0x29, 0x8B, 0x19, 0x56, 0xDB, 0x47, 0x73, 0xB2, 0x3D, 0xFC, 0x3E, 0xC6, 0xF0, 0xA1, 0xE6,
];

pub(crate) const CIPHER_AES128: [u8; 16] = [
    0x61, 0xAB, 0x05, 0xA1, 0x94, 0x64, 0x41, 0xC3, 0x8D, 0x74, 0x3A, 0x56, 0x3D, 0xF8, 0xDD, 0x35,
];
pub(crate) const CIPHER_AES256: [u8; 16] = [
    0x31, 0xC1, 0xF2, 0xE6, 0xBF, 0x71, 0x43, 0x50, 0xBE, 0x58, 0x05, 0x21, 0x6A, 0xFC, 0x5A, 0xFF,
];
pub(crate) const CIPHER_TWOFISH: [u8; 16] = [
    0xAD, 0x68, 0xF2, 0x9F, 0x57, 0x6F, 0x4B, 0xB9, 0xA3, 0x6A, 0xD4, 0x7A, 0xF9, 0x65, 0x34, 0x6C,
];
pub(crate) const CIPHER_CHACHA20: [u8; 16] = [
    0xD6, 0x03, 0x8A, 0x2B, 0x8B, 0x6F, 0x4C, 0xB5, 0xA5, 0x24, 0x33, 0x9A, 0x31, 0xDB, 0xB5, 0x9A,
];

/// VariantDictionary value type for a byte array (the KDBX 4 specification's
/// type for `$UUID`). Real files use this, not the Int32 type.
pub(crate) const VARIANT_BYTE_ARRAY: u8 = 0x42;
/// VariantDictionary Int32 value type. Early versions of this validator
/// accepted it for `$UUID`; keep reading it for compatibility.
pub(crate) const VARIANT_INT32: u8 = 0x0C;

pub(crate) fn extreme_kdf_error(detail: impl fmt::Display) -> KdbxReadError {
    KdbxReadError::Unsupported(format!(
        "the database asks for an extreme {detail} (opening it would take a very long \
         time); open it in KeePass and re-save it with normal KDF settings"
    ))
}

pub(crate) fn read_le_u16(bytes: &[u8], offset: usize) -> Option<u16> {
    Some(u16::from_le_bytes(
        bytes.get(offset..offset + 2)?.try_into().ok()?,
    ))
}

pub(crate) fn read_le_u32(bytes: &[u8], offset: usize) -> Option<u32> {
    Some(u32::from_le_bytes(
        bytes.get(offset..offset + 4)?.try_into().ok()?,
    ))
}

pub(crate) fn read_le_u64(bytes: &[u8], offset: usize) -> Option<u64> {
    Some(u64::from_le_bytes(
        bytes.get(offset..offset + 8)?.try_into().ok()?,
    ))
}

pub(crate) fn validate_kdbx3_kdf(bytes: &[u8]) -> Result<(), KdbxReadError> {
    let mut offset = 12usize;
    let mut rounds: Option<u64> = None;
    let mut saw_rounds = false;
    while let Some(value) = bytes.get(offset) {
        let field = *value;
        if field == 0 {
            break;
        }
        let Some(length) = read_le_u16(bytes, offset + 1) else {
            break;
        };
        let start = offset + 3;
        let end = start + length as usize;
        let Some(payload) = bytes.get(start..end) else {
            break;
        };
        if field == 6 {
            // The header parser uses the last occurrence; a duplicate field
            // would let a hostile file hide one value from this validator.
            if saw_rounds {
                return Err(KdbxReadError::Header(
                    "duplicate KDBX 3 transform-rounds header field".to_string(),
                ));
            }
            saw_rounds = true;
            rounds = read_le_u64(payload, 0);
        }
        offset = end;
    }
    if let Some(rounds) = rounds {
        if rounds > MAX_AES_KDF_ROUNDS {
            return Err(extreme_kdf_error(format_args!(
                "AES-KDF round count ({rounds})"
            )));
        }
    }
    Ok(())
}

pub(crate) fn validate_kdbx4_kdf(bytes: &[u8]) -> Result<(), KdbxReadError> {
    let mut offset = 12usize;
    let mut parameters: Option<&[u8]> = None;
    while let Some(value) = bytes.get(offset) {
        let field = *value;
        if field == 0 {
            break;
        }
        let Some(length) = read_le_u32(bytes, offset + 1) else {
            break;
        };
        let start = offset + 5;
        let end = start + length as usize;
        let Some(payload) = bytes.get(start..end) else {
            break;
        };
        if field == 11 {
            // keepass 0.17 keeps the last KDBX4 KDF-parameters field. Reject
            // duplicates instead of validating one field and using another.
            if parameters.is_some() {
                return Err(KdbxReadError::Header(
                    "duplicate KDBX 4 KDF parameters header field".to_string(),
                ));
            }
            parameters = Some(payload);
        }
        offset = end;
    }
    match parameters {
        Some(payload) => validate_kdbx4_kdf_parameters(payload),
        None => Ok(()),
    }
}

pub(crate) fn validate_kdbx4_kdf_parameters(payload: &[u8]) -> Result<(), KdbxReadError> {
    // VariantDictionary: u16 version, then (type u8, key, value) entries.
    let mut offset = 2usize;
    let mut uuid: Option<[u8; 16]> = None;
    let mut rounds: Option<u64> = None;
    let mut memory_bytes: Option<u64> = None;
    let mut iterations: Option<u64> = None;
    let mut parallelism: Option<u32> = None;
    while offset < payload.len() {
        let value_type = payload[offset];
        offset += 1;
        if value_type == 0 {
            break;
        }
        let Some(key_length) = read_le_u32(payload, offset) else {
            return Ok(());
        };
        offset += 4;
        let key_end = offset + key_length as usize;
        let Some(key) = payload.get(offset..key_end) else {
            return Ok(());
        };
        offset = key_end;
        let Some(value_length) = read_le_u32(payload, offset) else {
            return Ok(());
        };
        offset += 4;
        let value_end = offset + value_length as usize;
        let Some(value) = payload.get(offset..value_end) else {
            return Ok(());
        };
        offset = value_end;
        if key == b"$UUID"
            && matches!(value_type, VARIANT_BYTE_ARRAY | VARIANT_INT32)
            && value.len() == 16
        {
            let mut parsed = [0u8; 16];
            parsed.copy_from_slice(value);
            uuid = Some(parsed);
        } else if key == b"R" && value_type == 0x05 {
            rounds = read_le_u64(value, 0);
        } else if key == b"M" && value_type == 0x05 {
            memory_bytes = read_le_u64(value, 0);
        } else if key == b"I" && value_type == 0x05 {
            iterations = read_le_u64(value, 0);
        } else if key == b"P" && value_type == 0x04 {
            parallelism = read_le_u32(value, 0);
        }
    }
    let Some(uuid) = uuid else {
        return Ok(());
    };
    if uuid == UUID_AES_KDF {
        if let Some(rounds) = rounds {
            if rounds > MAX_AES_KDF_ROUNDS {
                return Err(extreme_kdf_error(format_args!(
                    "AES-KDF round count ({rounds})"
                )));
            }
        }
        return Ok(());
    }
    if uuid != UUID_ARGON2D && uuid != UUID_ARGON2ID {
        // Unknown KDFs are rejected by the reader itself, quickly.
        return Ok(());
    }
    if let Some(memory) = memory_bytes {
        if memory > MAX_ARGON2_MEMORY_BYTES {
            return Err(extreme_kdf_error(format_args!(
                "Argon2 memory size ({memory} bytes)"
            )));
        }
    }
    if let Some(iterations) = iterations {
        if iterations > MAX_ARGON2_ITERATIONS {
            return Err(extreme_kdf_error(format_args!(
                "Argon2 iteration count ({iterations})"
            )));
        }
    }
    if let Some(parallelism) = parallelism {
        if parallelism > MAX_ARGON2_PARALLELISM {
            return Err(extreme_kdf_error(format_args!(
                "Argon2 parallelism ({parallelism})"
            )));
        }
    }
    if let (Some(memory), Some(iterations)) = (memory_bytes, iterations) {
        let work = (memory / (1024 * 1024)).saturating_mul(iterations);
        if work > MAX_ARGON2_WORK_MIB_ITERATIONS {
            return Err(extreme_kdf_error(format_args!(
                "Argon2 work factor ({memory} bytes x {iterations} iterations)"
            )));
        }
    }
    Ok(())
}
