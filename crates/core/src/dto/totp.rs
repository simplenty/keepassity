// SPDX-License-Identifier: GPL-3.0-or-later
//! TOTP payloads: the wire config and the generated code.

use super::*;

/// TOTP hash algorithm.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "UPPERCASE")]
pub enum TotpAlgorithm {
    /// HMAC-SHA1.
    Sha1,
    /// HMAC-SHA256.
    Sha256,
    /// HMAC-SHA512.
    Sha512,
}

/// TOTP encoder flavor.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum TotpEncoder {
    /// Standard TOTP.
    Totp,
    /// Steam alphabet.
    Steam,
}

/// TOTP configuration DTO.
#[derive(Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct TotpConfig {
    /// SECRET: Base32 seed; never log.
    pub secret_base32: String,
    /// Issuer (optional).
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub issuer: Option<String>,
    /// Account name (optional).
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub account: Option<String>,
    /// Hash algorithm.
    pub algorithm: TotpAlgorithm,
    /// Code digits (6 or 8).
    pub digits: u32,
    /// Period in seconds.
    pub period: u32,
    /// Encoder flavor.
    pub encoder: TotpEncoder,
    /// Steam/counter value (optional).
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub counter: Option<u64>,
}

impl std::fmt::Debug for TotpConfig {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("TotpConfig")
            .field("secret_base32", &"<redacted>")
            .field("issuer", &self.issuer)
            .field("account", &self.account)
            .field("algorithm", &self.algorithm)
            .field("digits", &self.digits)
            .field("period", &self.period)
            .field("encoder", &self.encoder)
            .field("counter", &self.counter)
            .finish()
    }
}

/// TOTP code DTO.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct TotpCode {
    /// Current code.
    pub code: String,
    /// Seconds until the next code.
    pub remaining: u32,
    /// Period in seconds.
    pub period: u32,
    /// Digits.
    pub digits: u32,
    /// Algorithm name (e.g. `SHA1`).
    pub algorithm: String,
    /// Issuer.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub issuer: Option<String>,
    /// Account.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub account: Option<String>,
    /// Large clock skew warning.
    pub skew_warning: bool,
}
