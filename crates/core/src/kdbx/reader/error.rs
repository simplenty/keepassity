// SPDX-License-Identifier: GPL-3.0-or-later
//! The read error type and the panic guard around the keepass parser.

use super::*;

/// Error returned by the KDBX reader.
#[derive(Debug)]
pub enum KdbxReadError {
    /// Wrong password/key (or a key-like failure).
    BadPassword,
    /// Corrupt/truncated data, bad HMAC, or unparsable content.
    Corrupt(String),
    /// Unsupported KDBX version or format feature.
    Unsupported(String),
    /// Header is missing/unknown.
    Header(String),
}

impl fmt::Display for KdbxReadError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::BadPassword => write!(f, "bad password or key (database could not be decrypted)"),
            Self::Corrupt(message) => write!(f, "corrupt KDBX database: {message}"),
            Self::Unsupported(message) => write!(f, "unsupported KDBX database: {message}"),
            Self::Header(message) => write!(f, "invalid KDBX header: {message}"),
        }
    }
}

impl std::error::Error for KdbxReadError {}

pub(crate) fn classify_open_error(error: &impl fmt::Debug) -> KdbxReadError {
    let raw = format!("{error:?}");
    if raw.contains("IncorrectKey") || raw.contains("EmptyKey") {
        KdbxReadError::BadPassword
    } else if raw.contains("UnsupportedVersion") || raw.contains("VersionParse") {
        KdbxReadError::Unsupported(raw)
    } else if raw.contains("UnexpectedEof") {
        KdbxReadError::Corrupt("unexpected end of file".to_string())
    } else {
        KdbxReadError::Corrupt(raw)
    }
}

/// Run one upstream `keepass` reader call and turn a panic into a parse error.
///
/// The upstream `keepass` crate (0.17) panics instead of returning an error for
/// a few malformed header shapes (for example a variant dictionary whose length
/// field points past the end of the buffer: `byteorder::read_u64` indexes out of
/// bounds). A KDBX file is untrusted input - it arrives from WebDAV, a shared
/// folder or the file manager - so a malformed file must surface as a normal
/// read error, not abort the application or the fuzzer. The panic message
/// carries no secret material; it is dropped here and the reason is reported as
/// "malformed header" instead.
pub(crate) fn guard_keepass<T>(
    call: impl FnOnce() -> Result<T, keepass::error::DatabaseOpenError>,
) -> Result<T, KdbxReadError> {
    match std::panic::catch_unwind(std::panic::AssertUnwindSafe(call)) {
        Ok(Ok(value)) => Ok(value),
        Ok(Err(error)) => Err(classify_open_error(&error)),
        Err(_) => Err(KdbxReadError::Corrupt(
            "malformed KDBX header (the upstream reader panicked; file rejected)".to_string(),
        )),
    }
}
