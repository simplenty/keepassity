// SPDX-License-Identifier: GPL-3.0-or-later
//! KDBX writer: re-encrypt an existing KDBX byte buffer through the vendored
//! keepassxcr backend.
//!
//! The backend derives a fresh KDF salt, master seed and encryption IV on every
//! save, and preserves unknown XML because it round-trips the whole database
//! model. This module is IO-free: callers pass bytes and receive bytes.
//!
//! Full model-to-database writing (edits, attachments, merges) is M1-04+ work;
//! this task establishes the byte-level write path and its verification.

use crate::kdbx::detect_version;
use crate::model::{
    Argon2Kind, AutoType, CustomData, CustomDataValue, CustomIcon, Database, Entry, Group,
    KdfSettings, Meta, OuterCipher, OuterCompression, Times, Uuid,
};
use keepassxcr::crypto::{CipherId, KdfConfig, KdfType};
use keepassxcr::format::{
    read_kdbx_bytes, write_kdbx_bytes, write_kdbx_bytes_with_cache, Compression, KdbxVersion,
};
use keepassxcr::model::{
    Attachment as BackendAttachment, Database as BackendDatabase,
    DeletedObject as BackendDeletedObject, Entry as BackendEntry, Group as BackendGroup,
    HistoryLimits as BackendHistoryLimits, RawElement, Times as BackendTimes, Timestamp,
};
use keepassxcr::Credentials;
use std::fmt;

pub use keepassxcr::format::KdfCache;

/// Write backend identity (also exposed in diagnostics).
pub const WRITE_BACKEND: &str = "keepassxcr 0.3.1 (vendored, byte API)";

/// Default output version for newly created databases.
pub const DEFAULT_WRITE_VERSION: &str = "4.0";

/// Error returned by the KDBX writer.
#[derive(Debug)]
pub enum KdbxWriteError {
    /// Header missing/unsupported.
    Header(String),
    /// Input could not be decrypted.
    Read(String),
    /// Output could not be encrypted.
    Write(String),
}

impl fmt::Display for KdbxWriteError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Header(message) => write!(f, "invalid KDBX header: {message}"),
            Self::Read(message) => write!(f, "cannot read KDBX: {message}"),
            Self::Write(message) => write!(f, "cannot write KDBX: {message}"),
        }
    }
}

impl std::error::Error for KdbxWriteError {}

mod backend;
mod create;
mod save;
mod xml;

// Re-exported so the public paths stay exactly what they were when this was one
// file: crate::kdbx::writer::<fn>.
use backend::*;
pub use create::*;
pub use save::*;
use xml::*;

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn backend_default_version_is_4_0() {
        assert_eq!(new_database_version(), DEFAULT_WRITE_VERSION);
    }

    #[test]
    fn rejects_truncated_input() {
        assert!(matches!(
            reseal(&[0u8; 4], "x"),
            Err(KdbxWriteError::Header(_))
        ));
    }

    #[test]
    fn creates_empty_database_that_reads_back() {
        let bytes = create_empty("Fresh", "correct horse battery staple").unwrap();
        let credentials = Credentials::password("correct horse battery staple");
        let file = read_kdbx_bytes(&bytes, &credentials).unwrap();
        assert_eq!(file.database.root().name(), "General");
        assert!(file.database.root().entries().is_empty());
    }

    #[test]
    fn create_empty_rejects_empty_password() {
        assert!(matches!(
            create_empty("Fresh", ""),
            Err(KdbxWriteError::Write(_))
        ));
    }
}
