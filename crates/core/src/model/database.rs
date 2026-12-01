// SPDX-License-Identifier: GPL-3.0-or-later
//! The database root, its redaction helper and secret-key filtering.

use super::*;

impl Database {
    /// Replace the KDF the next save writes.
    ///
    /// This is the only way this app changes a database's parameters: an
    /// explicit, user-initiated edit. Saving never picks different parameters on
    /// its own, and a rejected value leaves the model untouched.
    pub fn set_kdf(&mut self, kdf: KdfSettings) -> Result<(), KdfError> {
        kdf.validate()?;
        let outer = self.outer.get_or_insert_with(OuterHeader::for_new_database);
        outer.kdf = Some(kdf);
        Ok(())
    }
}

/// Whole database model (everything decrypted).
#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct Database {
    /// Format version as detected by [`crate::kdbx`] (`"3.1"` / `"4.0"` / `"4.1"`).
    pub format_version: String,
    /// KDBX4 outer header settings. Not serialized: it is file metadata, not
    /// vault content, and the writer needs the source values to preserve them.
    #[serde(skip)]
    pub outer: Option<OuterHeader>,
    /// `<Meta>`.
    pub meta: Meta,
    /// Root group.
    pub root: Group,
    /// Deleted-object records.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub deleted_objects: Vec<DeletedObject>,
    /// Unknown database-level XML.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub unknown: Vec<RawXml>,
    /// Raw decrypted XML bytes (not serialized; may contain secrets).
    ///
    /// Kept so M1-02 does not lose data that the reader model does not map yet;
    /// canonical dumps expose only its SHA-256, never the bytes.
    #[serde(skip)]
    pub raw_xml: Option<Vec<u8>>,
    /// SHA-256 of [`Database::raw_xml`], included in canonical dumps as
    /// evidence that unknown XML was preserved without leaking secrets.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub raw_xml_sha256: Option<String>,
}

impl Database {
    /// Canonical JSON dump of the full model.
    ///
    /// Keys are emitted in struct order; deterministic collections use
    /// `BTreeMap`/sorted keys. Structural order (groups/entries/strings) is kept
    /// because it is meaningful for KeePass display and round-trip fidelity.
    ///
    /// Secret values (protected strings, `Password`, TOTP seeds) are replaced by
    /// `sha256:<hex>` so a dump can be compared/logged without leaking them.
    pub fn canonical_json(&self) -> Result<String, serde_json::Error> {
        let mut value = serde_json::to_value(self)?;
        redact_value(&mut value);
        serde_json::to_string_pretty(&value)
    }

    /// Canonical JSON value (useful for tests/tools); secrets are redacted.
    pub fn canonical_value(&self) -> Result<serde_json::Value, serde_json::Error> {
        let mut value = serde_json::to_value(self)?;
        redact_value(&mut value);
        Ok(value)
    }
}

pub(crate) fn is_secret_key(key: &str) -> bool {
    key == "Password"
        || key == "otp"
        || key == "TOTP Seed"
        || key.starts_with("TimeOtp-Secret")
        || key.ends_with("_secret")
}

pub(crate) fn redact_value(value: &mut serde_json::Value) {
    match value {
        serde_json::Value::Array(items) => {
            for item in items {
                redact_value(item);
            }
        }
        serde_json::Value::Object(map) => {
            let secret = map
                .get("key")
                .and_then(|key| key.as_str())
                .is_some_and(is_secret_key)
                || map
                    .get("protected")
                    .and_then(|flag| flag.as_bool())
                    .unwrap_or(false);
            if secret {
                if let Some(serde_json::Value::String(text)) = map.get_mut("value") {
                    let digest = sha2::Sha256::digest(text.as_bytes());
                    let mut hex = String::with_capacity(digest.len() * 2);
                    for byte in digest {
                        hex.push_str(&format!("{byte:02x}"));
                    }
                    *text = format!("sha256:{hex}");
                }
                if let Some(serde_json::Value::String(text)) = map.get_mut("password_secret") {
                    let digest = sha2::Sha256::digest(text.as_bytes());
                    let mut hex = String::with_capacity(digest.len() * 2);
                    for byte in digest {
                        hex.push_str(&format!("{byte:02x}"));
                    }
                    *text = format!("sha256:{hex}");
                }
            }
            for child in map.values_mut() {
                redact_value(child);
            }
        }
        _ => {}
    }
}
