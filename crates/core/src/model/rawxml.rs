// SPDX-License-Identifier: GPL-3.0-or-later
//! Opaque XML kept verbatim so unknown elements survive a save.

use super::*;

/// Raw XML element preserved verbatim for unknown tags/attributes.
#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct RawXml {
    /// Element name (e.g. `CustomPluginData`).
    pub name: String,
    /// Attributes in deterministic order.
    #[serde(default, skip_serializing_if = "BTreeMap::is_empty")]
    pub attributes: BTreeMap<String, String>,
    /// Direct text content, if any.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub text: Option<String>,
    /// Nested elements.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub children: Vec<RawXml>,
}

impl RawXml {
    /// Empty element with a name.
    pub fn new(name: impl Into<String>) -> Self {
        Self {
            name: name.into(),
            ..Self::default()
        }
    }
}
