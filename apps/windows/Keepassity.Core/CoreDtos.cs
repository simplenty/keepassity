// SPDX-License-Identifier: GPL-3.0-or-later
// Wire types for the keepassity FFI v1 JSON contract. They live in Core so the
// application-service layer (sync orchestration, backups) can depend on them
// without referencing the WinUI shell.
using System.Text.Json.Serialization;

namespace Keepassity.Core;

public sealed class GroupDto
{
    [JsonPropertyName("uuid")] public string Uuid { get; set; } = "";
    [JsonPropertyName("parent_uuid")] public string? ParentUuid { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("icon")] public int Icon { get; set; }
    [JsonPropertyName("order")] public int Order { get; set; }
}

public sealed class EntrySummaryDto
{
    [JsonPropertyName("uuid")] public string Uuid { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("username")] public string Username { get; set; } = "";
    [JsonPropertyName("url")] public string Url { get; set; } = "";
    [JsonPropertyName("group_uuid")] public string GroupUuid { get; set; } = "";
    [JsonPropertyName("has_totp")] public bool HasTotp { get; set; }
    [JsonPropertyName("modified_unix")] public long ModifiedUnix { get; set; }
}

public sealed class EntryFullDto
{
    [JsonPropertyName("uuid")] public string Uuid { get; set; } = "";
    [JsonPropertyName("group_uuid")] public string GroupUuid { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("username")] public string Username { get; set; } = "";
    [JsonPropertyName("password_secret")] public string PasswordSecret { get; set; } = "";
    [JsonPropertyName("url")] public string Url { get; set; } = "";
    [JsonPropertyName("notes")] public string Notes { get; set; } = "";
    [JsonPropertyName("tags")] public List<string> Tags { get; set; } = new();
    [JsonPropertyName("custom_fields")] public List<CustomFieldDto> CustomFields { get; set; } = new();
    [JsonPropertyName("times")] public TimesDto Times { get; set; } = new();
    [JsonPropertyName("history_count")] public int HistoryCount { get; set; }
    [JsonPropertyName("totp")] public TotpConfigDto? Totp { get; set; }
}

public sealed class CustomFieldDto
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("value")] public string Value { get; set; } = "";
    [JsonPropertyName("protected")] public bool Protected { get; set; }
}

public sealed class TimesDto
{
    [JsonPropertyName("created_unix")] public long? CreatedUnix { get; set; }
    [JsonPropertyName("modified_unix")] public long? ModifiedUnix { get; set; }
}

public sealed class TotpConfigDto
{
    [JsonPropertyName("secret_base32")] public string SecretBase32 { get; set; } = "";
    [JsonPropertyName("issuer")] public string? Issuer { get; set; }
    [JsonPropertyName("account")] public string? Account { get; set; }
    [JsonPropertyName("algorithm")] public string Algorithm { get; set; } = "SHA1";
    [JsonPropertyName("digits")] public int Digits { get; set; } = 6;
    [JsonPropertyName("period")] public int Period { get; set; } = 30;
    [JsonPropertyName("encoder")] public string Encoder { get; set; } = "totp";
}

public sealed class TotpCodeDto
{
    [JsonPropertyName("code")] public string Code { get; set; } = "";
    [JsonPropertyName("remaining")] public int Remaining { get; set; }
    [JsonPropertyName("period")] public int Period { get; set; } = 30;
    [JsonPropertyName("digits")] public int Digits { get; set; } = 6;
    [JsonPropertyName("algorithm")] public string Algorithm { get; set; } = "SHA1";
    [JsonPropertyName("issuer")] public string? Issuer { get; set; }
    [JsonPropertyName("account")] public string? Account { get; set; }
}

public sealed class PasswordGenerateDto
{
    [JsonPropertyName("password")] public string Password { get; set; } = "";
    [JsonPropertyName("entropy_bits")] public double EntropyBits { get; set; }
}

public sealed class SearchResponseDto
{
    [JsonPropertyName("matches")] public List<SearchMatchDto> Matches { get; set; } = new();
}

public sealed class SearchMatchDto
{
    [JsonPropertyName("entry")] public EntrySummaryDto Entry { get; set; } = new();
    [JsonPropertyName("matched_fields")] public List<string> MatchedFields { get; set; } = new();
}

public sealed class CreateEntryResponse
{
    [JsonPropertyName("uuid")] public string Uuid { get; set; } = "";
}

public sealed class CreateGroupResponse
{
    [JsonPropertyName("uuid")] public string Uuid { get; set; } = "";
}

public sealed class ErrorDto
{
    [JsonPropertyName("code")] public string? Code { get; set; }
    [JsonPropertyName("message")] public string? Message { get; set; }
}

public sealed class SyncDecisionDto
{
    [JsonPropertyName("action")] public string Action { get; set; } = "";
    [JsonPropertyName("reason")] public string Reason { get; set; } = "";
    [JsonPropertyName("degraded")] public bool Degraded { get; set; }
    [JsonPropertyName("retry_after_ms")] public long? RetryAfterMs { get; set; }
}

public sealed class SyncConflictDto
{
    [JsonPropertyName("uuid")] public string Uuid { get; set; } = "";
    [JsonPropertyName("kind")] public string Kind { get; set; } = "";
    [JsonPropertyName("local_modified_unix")] public long? LocalModifiedUnix { get; set; }
    [JsonPropertyName("remote_modified_unix")] public long? RemoteModifiedUnix { get; set; }
    [JsonPropertyName("fields")] public List<string> Fields { get; set; } = new();
}

public sealed record SyncMergeResult(byte[] Bytes, List<SyncConflictDto> Conflicts);

/// <summary>
/// The key-derivation settings a database header carries (read-only fact).
/// The insurance columns the UI shows ("strength", "compatibility") are derived
/// from these numbers, never stored here.
/// </summary>
public sealed class KdfInfoDto
{
    /// <summary><c>aes-kdf</c>, <c>argon2d</c> or <c>argon2id</c>.</summary>
    [JsonPropertyName("type")] public string Type { get; set; } = "";

    [JsonPropertyName("rounds")] public ulong? Rounds { get; set; }
    [JsonPropertyName("memory_kib")] public uint? MemoryKib { get; set; }
    [JsonPropertyName("memory_mib")] public uint? MemoryMib { get; set; }
    [JsonPropertyName("iterations")] public uint? Iterations { get; set; }
    [JsonPropertyName("parallelism")] public uint? Parallelism { get; set; }
    [JsonPropertyName("version")] public uint? Version { get; set; }

    /// <summary>
    /// Whether mobile clients are expected to open this profile: AES-KDF needs no
    /// extra memory, Argon2 at or below 64 MiB is the level they open. A fact
    /// about other clients, not a recommendation.
    /// </summary>
    [JsonPropertyName("mobile_safe")] public bool MobileSafe { get; set; }
}

/// <summary>Outer-header facts for the open database (<c>database_info</c>).</summary>
public sealed class DatabaseInfoDto
{
    [JsonPropertyName("format_version")] public string FormatVersion { get; set; } = "";

    /// <summary>Root-group UUID: the stable identity of the database.</summary>
    [JsonPropertyName("vault_uuid")] public string VaultUuid { get; set; } = "";

    /// <summary>Database name as stored in the file.</summary>
    [JsonPropertyName("name")] public string? Name { get; set; }

    [JsonPropertyName("cipher")] public string? Cipher { get; set; }
    [JsonPropertyName("compression")] public string? Compression { get; set; }
    [JsonPropertyName("kdf")] public KdfInfoDto? Kdf { get; set; }
}

/// <summary>KDBX built-in settings the database settings page may edit.</summary>
public sealed class DatabaseSettingsDto
{
    [JsonPropertyName("recycle_bin_enabled")] public bool RecycleBinEnabled { get; set; }
    [JsonPropertyName("history_max_items")] public long HistoryMaxItems { get; set; }
    [JsonPropertyName("history_max_size")] public long HistoryMaxSize { get; set; }
}
