// SPDX-License-Identifier: GPL-3.0-or-later
//! The bridge into the vendored keepass parser.

use super::*;

pub(crate) fn open_with_keepass(bytes: &[u8], password: &str) -> Result<KpDatabase, KdbxReadError> {
    guard_keepass(|| {
        let mut cursor = Cursor::new(bytes);
        let key = DatabaseKey::new().with_password(password);
        KpDatabase::open(&mut cursor, key)
    })
}

pub(crate) fn xml_with_keepass(bytes: &[u8], password: &str) -> Result<Vec<u8>, KdbxReadError> {
    guard_keepass(|| {
        let mut cursor = Cursor::new(bytes);
        let key = DatabaseKey::new().with_password(password);
        KpDatabase::get_xml(&mut cursor, key)
    })
}
