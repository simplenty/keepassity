// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Keepassity.Core;

/// <summary>
/// Settings that belong to one database rather than to the application:
/// where its WebDAV source is, and the switches that only make sense for it.
///
/// The WebDAV password is deliberately absent: it lives in the DPAPI store,
/// keyed by URL and user name, so it is machine-bound and never travels with a
/// copied settings file.
/// </summary>
public sealed class VaultProfile
{
    /// <summary>Root-group UUID of the database (the format has no database UUID).</summary>
    [JsonPropertyName("uuid")] public string Uuid { get; set; } = "";

    /// <summary>Display name last reported by the file.</summary>
    [JsonPropertyName("name")] public string? Name { get; set; }

    [JsonPropertyName("webdav_url")] public string? WebDavUrl { get; set; }
    [JsonPropertyName("webdav_username")] public string? WebDavUsername { get; set; }

    /// <summary>Upload after every save.</summary>
    [JsonPropertyName("sync_on_save")] public bool SyncOnSave { get; set; } = true;

    /// <summary>How many pre-save backups this database keeps.</summary>
    [JsonPropertyName("backup_retention")] public int BackupRetention { get; set; } = 20;

    /// <summary>Last successful sync, Unix seconds (display only).</summary>
    [JsonPropertyName("last_sync_unix")] public long? LastSyncUnix { get; set; }
}

/// <summary>
/// The per-vault settings file (<c>vaults.json</c>), keyed by database UUID.
///
/// One file per user, one entry per database, one WebDAV source per entry: the
/// source is a property of the database, not a global switch, which is what kept
/// the second vault from silently syncing to the first one's server.
/// </summary>
public sealed class VaultProfileStore
{
    private const int CurrentSchema = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
    };

    private sealed class FileModel
    {
        [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; } = CurrentSchema;
        [JsonPropertyName("profiles")] public List<VaultProfile> Profiles { get; set; } = new();
    }

    private readonly string _path;
    private readonly Dictionary<string, VaultProfile> _profiles =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// <paramref name="path"/> is for tests and diagnostics; the app uses
    /// <see cref="ApplicationPaths.Root"/>.
    /// </summary>
    public VaultProfileStore(string? path = null)
    {
        _path = string.IsNullOrWhiteSpace(path)
            ? Path.Combine(ApplicationPaths.Root, "vaults.json")
            : Path.GetFullPath(path);
        Load();
    }

    /// <summary>Path of the backing file (diagnostics and tests).</summary>
    public string FilePath => _path;

    /// <summary>Number of stored profiles.</summary>
    public int Count => _profiles.Count;

    /// <summary>Every stored profile, ordered by UUID for stable output.</summary>
    public IReadOnlyList<VaultProfile> All =>
        _profiles.Values.OrderBy(profile => profile.Uuid, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The profile for <paramref name="uuid"/>, or null.</summary>
    public VaultProfile? Get(string? uuid)
    {
        if (string.IsNullOrWhiteSpace(uuid))
        {
            return null;
        }
        return _profiles.TryGetValue(uuid, out VaultProfile? profile) ? profile : null;
    }

    /// <summary>
    /// Return the profile for this database, creating it from the application
    /// defaults when it is opened for the first time. The name is refreshed on
    /// every open; the switches are not.
    /// </summary>
    public VaultProfile Ensure(string uuid, string? name, AppSettings defaults)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uuid);
        ArgumentNullException.ThrowIfNull(defaults);
        if (!_profiles.TryGetValue(uuid, out VaultProfile? profile))
        {
            profile = new VaultProfile
            {
                Uuid = uuid,
                SyncOnSave = defaults.SyncOnSave,
                BackupRetention = Math.Clamp(defaults.BackupRetention, 1, 200),
            };
            _profiles[uuid] = profile;
        }
        if (!string.IsNullOrWhiteSpace(name))
        {
            profile.Name = name;
        }
        return profile;
    }

    /// <summary>Store (or replace) a profile as-is.</summary>
    public void Upsert(VaultProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.Uuid);
        _profiles[profile.Uuid] = profile;
    }

    /// <summary>Forget a database. Returns true when something was removed.</summary>
    public bool Remove(string? uuid) =>
        !string.IsNullOrWhiteSpace(uuid) && _profiles.Remove(uuid);

    /// <summary>Write the file durably; failures are logged, never thrown.</summary>
    public void Save()
    {
        var model = new FileModel
        {
            SchemaVersion = CurrentSchema,
            Profiles = All.ToList(),
        };
        try
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(model, Options);
            AtomicFile.Write(_path, bytes);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"could not write {_path}: {ex.Message}");
        }
    }

    /// <summary>
    /// One-time move of the legacy application-wide WebDAV source onto this
    /// database. <paramref name="url"/> overrides the stored legacy value (the
    /// shell may know the source from the recent entry when the settings field
    /// was already cleared). Returns true when a source was attached. The legacy
    /// fields are cleared afterwards so an old build cannot keep syncing through
    /// a hidden mirror (the owner accepted that trade-off).
    /// </summary>
    public static bool MigrateLegacySource(
        AppSettings settings, VaultProfileStore store, string uuid, string? name,
        string? url = null, string? username = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(store);
        string? source = string.IsNullOrWhiteSpace(url) ? settings.WebDavUrl : url;
        string? sourceUser = string.IsNullOrWhiteSpace(url) ? settings.WebDavUsername : username;
        if (string.IsNullOrWhiteSpace(source))
        {
            return false;
        }
        VaultProfile profile = store.Ensure(uuid, name, settings);
        if (string.IsNullOrWhiteSpace(profile.WebDavUrl))
        {
            profile.WebDavUrl = source;
            profile.WebDavUsername = sourceUser;
        }
        settings.WebDavUrl = null;
        settings.WebDavUsername = null;
        store.Save();
        return true;
    }

    private void Load()
    {
        if (!File.Exists(_path))
        {
            return;
        }
        try
        {
            string json = File.ReadAllText(_path);
            FileModel? model = JsonSerializer.Deserialize<FileModel>(json, Options);
            if (model is null)
            {
                return;
            }
            if (model.SchemaVersion > CurrentSchema)
            {
                AppLog.Warn($"vaults schema {model.SchemaVersion} is newer than supported " +
                            $"({CurrentSchema}); leaving the file untouched");
                return;
            }
            foreach (VaultProfile profile in model.Profiles)
            {
                if (!string.IsNullOrWhiteSpace(profile.Uuid))
                {
                    _profiles[profile.Uuid] = profile;
                }
            }
        }
        catch (Exception ex)
        {
            // A damaged profile file must not keep the app from starting; the
            // vaults themselves are untouched by this file.
            AppLog.Warn($"could not read {_path}: {ex.Message}");
        }
    }
}
