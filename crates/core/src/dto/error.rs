// SPDX-License-Identifier: GPL-3.0-or-later
//! The wire error shape and its stable codes.

use super::*;

/// Error code enum (FFI `code`).
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub enum ErrorCode {
    /// Wrong password/key.
    BadPassword,
    /// HMAC/format corruption.
    CorruptDatabase,
    /// Unsupported KDBX version/feature.
    UnsupportedFormat,
    /// Local file IO failure.
    IoError,
    /// Network failure.
    NetworkError,
    /// Sync conflict.
    Conflict,
    /// Object not found.
    NotFound,
    /// Bad argument.
    InvalidArgument,
    /// Database locked.
    Locked,
    /// API version mismatch.
    VersionMismatch,
    /// Internal inconsistency.
    Internal,
}

/// Error DTO returned by FFI/CLI.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct DtoError {
    /// Error code.
    pub code: ErrorCode,
    /// Human-readable message (redacted).
    pub message: String,
    /// Whether a retry may help (sync).
    pub retryable: bool,
    /// Optional diagnostic detail (redacted).
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub detail: Option<String>,
}
