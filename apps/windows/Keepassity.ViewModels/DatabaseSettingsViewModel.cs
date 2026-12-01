// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Keepassity.Core;

namespace Keepassity.ViewModels;

/// <summary>
/// State of the database settings page: the facts about the open database, the
/// switches that belong to it, and the two explicit actions' payloads.
///
/// The WebDAV source is display-only by design: the source a database was opened
/// from is part of its identity, so changing it means opening the database from
/// the other address, not editing a field here. The page never touches the KDBX
/// file until the host saves the switches or the encryption section is confirmed.
/// </summary>
public sealed partial class DatabaseSettingsViewModel : ObservableObject
{
    private const string FormatPrefix = "KDBX ";

    private readonly VaultProfile _profile;
    private readonly DatabaseSettingsDto _kdbx;
    private readonly IAppText _text;

    [ObservableProperty]
    private bool _syncOnSave;

    [ObservableProperty]
    private double _backupRetention;

    [ObservableProperty]
    private bool _recycleBinEnabled;

    [ObservableProperty]
    private double _historyMaxItems;

    public DatabaseSettingsViewModel(
        VaultProfile profile,
        DatabaseInfoDto info,
        DatabaseSettingsDto kdbx,
        string databasePath,
        long sizeBytes,
        long? lastSyncUnix,
        IAppText text)
    {
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        ArgumentNullException.ThrowIfNull(info);
        _kdbx = kdbx ?? throw new ArgumentNullException(nameof(kdbx));
        _text = text ?? throw new ArgumentNullException(nameof(text));
        Encryption = new EncryptionViewModel(info, text);
        Name = string.IsNullOrWhiteSpace(info.Name) ? _text.T("Untitled database") : info.Name!;
        DatabasePath = databasePath ?? "";
        FormatText = FormatPrefix +
                     (string.IsNullOrWhiteSpace(info.FormatVersion) ? "?" : info.FormatVersion) +
                     " · " +
                     (string.IsNullOrWhiteSpace(info.Cipher) ? "?" : info.Cipher);
        SizeText = FormatSize(sizeBytes);
        UuidText = info.VaultUuid;
        LastSyncText = lastSyncUnix is null
            ? _text.T("Never synced")
            : _text.T("Last sync {0}", DateTimeOffset.FromUnixTimeSeconds(lastSyncUnix.Value)
                .ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        HasWebDav = !string.IsNullOrWhiteSpace(profile.WebDavUrl);
        WebDavUrlText = HasWebDav ? profile.WebDavUrl! : _text.T("Not configured");
        WebDavUsernameText = string.IsNullOrWhiteSpace(profile.WebDavUsername)
            ? _text.T("Not configured")
            : profile.WebDavUsername!;

        _syncOnSave = profile.SyncOnSave;
        _backupRetention = Math.Clamp(profile.BackupRetention, 1, 200);
        _recycleBinEnabled = kdbx.RecycleBinEnabled;
        _historyMaxItems = Math.Clamp(kdbx.HistoryMaxItems, 0, 10_000);
    }

    /// <summary>Display name of the database.</summary>
    public string Name { get; }

    /// <summary>File the page describes.</summary>
    public string DatabasePath { get; }

    /// <summary>"KDBX 4.1 · aes256" — facts from the header.</summary>
    public string FormatText { get; }

    /// <summary>Human-readable size of the file.</summary>
    public string SizeText { get; }

    /// <summary>Root-group UUID (the database identity).</summary>
    public string UuidText { get; }

    /// <summary>When the last successful sync happened, or "Never synced".</summary>
    public string LastSyncText { get; }

    /// <summary>Whether this database has a WebDAV source at all.</summary>
    public bool HasWebDav { get; }

    /// <summary>The source URL, or "Not configured" (read-only).</summary>
    public string WebDavUrlText { get; }

    /// <summary>The user name, or "Not configured" (read-only).</summary>
    public string WebDavUsernameText { get; }

    /// <summary>Encryption facts and the explicit change flow.</summary>
    public EncryptionViewModel Encryption { get; }

    /// <summary>True when the per-database switches differ from the stored profile.</summary>
    public bool ProfileChanged =>
        SyncOnSave != _profile.SyncOnSave ||
        Math.Round(BackupRetention) != Math.Clamp(_profile.BackupRetention, 1, 200);

    /// <summary>True when the KDBX built-in settings differ from the file.</summary>
    public bool KdbxSettingsChanged =>
        RecycleBinEnabled != _kdbx.RecycleBinEnabled ||
        Math.Round(HistoryMaxItems) != Math.Clamp(_kdbx.HistoryMaxItems, 0, 10_000);

    /// <summary>Write the switches back to the profile object (host saves the file).</summary>
    public void ApplyToProfile()
    {
        _profile.SyncOnSave = SyncOnSave;
        _profile.BackupRetention = (int)Math.Clamp(Math.Round(BackupRetention), 1, 200);
    }

    /// <summary>Copy of the effective KDBX settings for the core call.</summary>
    public DatabaseSettingsDto ToKdbxSettings() => new()
    {
        RecycleBinEnabled = RecycleBinEnabled,
        HistoryMaxItems = (long)Math.Clamp(Math.Round(HistoryMaxItems), 0, 10_000),
        HistoryMaxSize = _kdbx.HistoryMaxSize,
    };

    partial void OnSyncOnSaveChanged(bool value) =>
        OnPropertyChanged(nameof(ProfileChanged));

    partial void OnBackupRetentionChanged(double value)
    {
        BackupRetention = Math.Clamp(Math.Round(value), 1, 200);
        OnPropertyChanged(nameof(ProfileChanged));
    }

    partial void OnRecycleBinEnabledChanged(bool value) =>
        OnPropertyChanged(nameof(KdbxSettingsChanged));

    partial void OnHistoryMaxItemsChanged(double value)
    {
        HistoryMaxItems = Math.Clamp(Math.Round(value), 0, 10_000);
        OnPropertyChanged(nameof(KdbxSettingsChanged));
    }

    private static string FormatSize(long bytes)
    {
        // Units are not translated: "MiB" is a unit, not a word, and a translation
        // that equals the English source would only trip the catalog checker.
        if (bytes >= 1024 * 1024)
        {
            return Math.Round(bytes / (1024.0 * 1024.0), 1)
                       .ToString("0.#", CultureInfo.InvariantCulture) + " MiB";
        }
        if (bytes >= 1024)
        {
            return Math.Round(bytes / 1024.0, 1)
                       .ToString("0.#", CultureInfo.InvariantCulture) + " KiB";
        }
        return bytes.ToString(CultureInfo.InvariantCulture) + " B";
    }
}
