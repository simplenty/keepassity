// SPDX-License-Identifier: GPL-3.0-or-later
//! Reading a database file and hashing its bytes.

use super::*;

pub(crate) fn sha256_hex(bytes: &[u8]) -> String {
    let digest = Sha256::digest(bytes);
    let mut out = String::with_capacity(digest.len() * 2);
    for byte in digest {
        out.push_str(&format!("{byte:02x}"));
    }
    out
}

pub(crate) fn detect_path(path: &str) -> Result<String, String> {
    let mut header = [0u8; 12];
    let mut file = File::open(path).map_err(|e| format!("cannot open {path}: {e}"))?;
    file.read_exact(&mut header)
        .map_err(|e| format!("cannot read header of {path}: {e}"))?;
    detect_version(&header)
        .map(|v| v.as_str().to_string())
        .map_err(|e| format!("{path}: {e}"))
}

pub(crate) fn open_db(path: &str, password: &str) -> Result<Database, String> {
    let mut file = File::open(path).map_err(|e| format!("cannot open {path}: {e}"))?;
    let key = DatabaseKey::new().with_password(password);
    Database::open(&mut file, key).map_err(|e| format!("cannot read {path}: {e:?}"))
}

pub(crate) fn get_xml(path: &str, password: &str) -> Result<Vec<u8>, String> {
    let mut file = File::open(path).map_err(|e| format!("cannot open {path}: {e}"))?;
    let key = DatabaseKey::new().with_password(password);
    Database::get_xml(&mut file, key).map_err(|e| format!("cannot decrypt {path}: {e:?}"))
}
