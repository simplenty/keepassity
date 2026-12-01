// SPDX-License-Identifier: GPL-3.0-or-later
//! JSON DTOs shared by FFI, CLI, tests and the WinUI client.
//!
//! Field names follow `V1.0开发方案.md` appendix D and are `snake_case`.
//! Times are Unix seconds (UTC); UUIDs are 32 lowercase hex characters.
//! Secret values live only in fields whose name ends with `_secret`.
//!
//! ## Field table (appendix D)
//!
//! | DTO | Fields |
//! |---|---|
//! | `EntrySummary` | `uuid, title, username, url, group_uuid, has_totp, modified_unix` |
//! | `EntryFull` | summary fields + `password_secret, notes, tags[], custom_fields[{key,value,protected}], icon, times{created,modified,accessed,expires}, history_count, totp?` |
//! | `TotpConfig` | `secret_base32, issuer, account, algorithm, digits, period, encoder, counter?` |
//! | `TotpCode` | `code, remaining, period, digits, algorithm, issuer, account, skew_warning` |
//! | `SyncRemoteMeta` | `etag?, size, modified_unix?, reliability` |
//! | `SyncAction` | `action, reason, degraded` |
//! | `ConflictItem` | `uuid, kind, local_modified_unix?, remote_modified_unix?, fields[]` |
//! | `BackupInfo` | `path, size, created_unix` |
//! | `Error` | `code, message, retryable, detail?` |
//!
//! Note: the internal DTO contract draft (kept with the project process
//! documentation, not shipped in this repository) is not fully
//! aligned with appendix D yet (it lacks `icon`/`has_totp` in `EntryFull` and
//! has an undefined `fields` property). This module follows appendix D, which
//! the M1-01 acceptance criterion names; M2-05 should reconcile the schema via
//! an ADR before the FFI field-name smoke test is frozen.

use crate::model::{xml_datetime_to_unix, Entry, Group, Times, Uuid};
use serde::{Deserialize, Serialize};

/// Build the group UUID string for DTOs.
pub fn group_uuid_string(group: &Group) -> String {
    group.uuid.to_hex()
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::model::{StringField, Times};

    fn sample_entry() -> Entry {
        let mut entry = Entry {
            uuid: "00112233445566778899aabbccddeeff".parse().unwrap(),
            icon_id: 7,
            tags: vec!["tag".to_string()],
            times: Times {
                creation: "2026-10-25T10:00:00Z".into(),
                last_modification: "2026-10-25T10:00:00Z".into(),
                last_access: "2026-10-25T10:00:00Z".into(),
                ..Times::default()
            },
            ..Entry::default()
        };
        entry.strings = vec![
            StringField {
                key: "Title".into(),
                value: "Example".into(),
                protected: false,
                unknown: Vec::new(),
            },
            StringField {
                key: "UserName".into(),
                value: "user".into(),
                protected: false,
                unknown: Vec::new(),
            },
            StringField {
                key: "Password".into(),
                value: "secret".into(),
                protected: true,
                unknown: Vec::new(),
            },
            StringField {
                key: "Custom".into(),
                value: "value".into(),
                protected: false,
                unknown: Vec::new(),
            },
        ];
        entry
    }

    fn keys<T: Serialize>(value: &T) -> Vec<String> {
        let json = serde_json::to_value(value).unwrap();
        let mut keys: Vec<String> = json.as_object().expect("object").keys().cloned().collect();
        keys.sort();
        keys
    }

    #[test]
    fn entry_summary_has_appendix_d_fields() {
        let entry = sample_entry();
        let dto = EntrySummary::from_model(&entry, Uuid::default());
        assert_eq!(
            keys(&dto),
            vec![
                "group_uuid",
                "has_totp",
                "modified_unix",
                "title",
                "url",
                "username",
                "uuid",
            ]
        );
        assert_eq!(dto.title, "Example");
        assert_eq!(dto.uuid, "00112233445566778899aabbccddeeff");
        assert_eq!(dto.modified_unix, Some(1_792_922_400));
    }

    #[test]
    fn entry_full_has_appendix_d_fields() {
        let entry = sample_entry();
        let dto = EntryFull::from_model(&entry, Uuid::default());
        let keys = keys(&dto);
        for expected in [
            "uuid",
            "group_uuid",
            "title",
            "username",
            "url",
            "has_totp",
            "modified_unix",
            "password_secret",
            "notes",
            "tags",
            "custom_fields",
            "icon",
            "times",
            "history_count",
        ] {
            assert!(keys.iter().any(|key| key == expected), "missing {expected}");
        }
        assert!(
            !keys.iter().any(|key| key == "totp"),
            "totp is optional and must be omitted when absent"
        );
        assert_eq!(dto.password_secret, "secret");
        assert_eq!(dto.custom_fields.len(), 1);
        assert_eq!(dto.custom_fields[0].key, "Custom");
    }

    #[test]
    fn times_dto_uses_unix_seconds() {
        let dto = TimesDto::from_times(&sample_entry().times);
        assert_eq!(dto.created_unix, 1_792_922_400);
        assert_eq!(dto.expires_unix, None);
    }

    #[test]
    fn error_dto_serializes_code_names() {
        let dto = DtoError {
            code: ErrorCode::BadPassword,
            message: "wrong password".into(),
            retryable: false,
            detail: None,
        };
        let json = serde_json::to_string(&dto).unwrap();
        assert!(json.contains("\"BadPassword\""));
        assert!(!json.contains("detail"));
    }

    #[test]
    fn conflict_and_sync_dtos_serialize() {
        let action = SyncAction {
            action: SyncActionKind::Conflict,
            reason: "both changed".into(),
            degraded: false,
        };
        let json = serde_json::to_string(&action).unwrap();
        assert!(json.contains("\"Conflict\""));

        let item = ConflictItem {
            uuid: "00112233445566778899aabbccddeeff".into(),
            kind: ConflictKind::Entry,
            local_modified_unix: Some(1),
            remote_modified_unix: None,
            fields: vec!["Title".into()],
        };
        let json = serde_json::to_string(&item).unwrap();
        assert!(json.contains("\"entry\""));
        assert!(!json.contains("remote_modified_unix"));
    }
}

mod entry;
mod error;
mod sync;
mod totp;

pub use entry::*;
pub use error::*;
pub use sync::*;
pub use totp::*;
