// SPDX-License-Identifier: GPL-3.0-or-later
//! Creating a new database.

use super::*;

/// Create a new empty KDBX 4.0 database with a `General` root group.
///
/// This is intentionally a small, IO-free bridge for the app's "new database"
/// flow. It uses the same backend and version policy as [`write_model`].
pub fn create_empty(name: &str, password: &str) -> Result<Vec<u8>, KdbxWriteError> {
    create_empty_with_kdf(name, password, None)
}

/// Create a new empty KDBX 4.0 database with an explicit KDF.
///
/// Without `kdf` the backend default applies (the "new database" parameters).
/// With it the header carries exactly those settings, so the caller does not
/// have to write, re-read and re-save a fresh database just to change them.
pub fn create_empty_with_kdf(
    name: &str,
    password: &str,
    kdf: Option<KdfSettings>,
) -> Result<Vec<u8>, KdbxWriteError> {
    if password.is_empty() {
        return Err(KdbxWriteError::Write(
            "password required to encrypt".to_string(),
        ));
    }
    if let Some(kdf) = kdf.as_ref() {
        kdf.validate()
            .map_err(|error| KdbxWriteError::Write(error.to_string()))?;
    }
    let database_name = if name.trim().is_empty() {
        "keepassity".to_string()
    } else {
        name.trim().to_string()
    };
    let mut backend = BackendDatabase::new(database_name);
    backend.root_mut().set_name("General".to_string());
    let mut file = keepassxcr::KdbxFile::new(backend);
    if let Some(kdf) = kdf {
        file.kdf = backend_kdf(&kdf);
    }
    let credentials = Credentials::password(password);
    write_kdbx_bytes(&file, &credentials)
        .map_err(|error| KdbxWriteError::Write(format!("{error:?}")))
}

/// Version that the backend uses for `KdbxFile::new` (new databases).
pub fn new_database_version() -> &'static str {
    match keepassxcr::KdbxFile::new(keepassxcr::Database::new("keepassity".into())).version {
        keepassxcr::format::KdbxVersion::V4_0 => "4.0",
        keepassxcr::format::KdbxVersion::V4_1 => "4.1",
        keepassxcr::format::KdbxVersion::V3_1 => "3.1",
    }
}
