// SPDX-License-Identifier: GPL-3.0-or-later
namespace Keepassity.Core;

/// <summary>
/// The application-facing view of the native core. View models and application
/// services depend on this port, never on the P/Invoke implementation, so their
/// behaviour can be tested without the native library or a window.
/// </summary>
public interface ICoreClient : IDisposable
{
    /// <summary>Whether a database handle is currently held (also true when locked).</summary>
    bool IsOpen { get; }

    /// <summary>Path of the database the handle was opened from, when known.</summary>
    string? DatabasePath { get; }

    /// <summary>
    /// Open and decrypt a database. Throws <see cref="CoreException"/> for a
    /// wrong password, a damaged file or an unsupported format.
    /// </summary>
    Task OpenAsync(string path, string password);

    /// <summary>
    /// Open and decrypt KDBX bytes already in memory, without reading a file
    /// first. Used for a remote download so an unverified download never has to
    /// reach the working copy; <paramref name="databasePath"/> is only recorded
    /// for diagnostics and later saves.
    /// </summary>
    Task OpenBytesAsync(byte[] kdbx, string password, string? databasePath = null);

    /// <summary>Lock the vault and drop the decrypted state; the handle stays usable.</summary>
    Task LockAsync();

    /// <summary>
    /// Serialize the current model as KDBX bytes without writing them to disk.
    /// The core has already decrypted and re-parsed the result before returning,
    /// so the bytes are safe to place on disk.
    /// </summary>
    Task<byte[]> SaveBytesAsync();

    /// <summary>
    /// Decrypt and validate KDBX bytes with the given password without keeping a
    /// handle. Used before downloaded or restored bytes replace the live file.
    /// </summary>
    Task VerifyAsync(byte[] bytes, string password);

    /// <summary>
    /// Serialize the current model and write it durably. <paramref name="databaseChanged"/>
    /// is consulted once more after serialization; when it returns true nothing is
    /// written and a <see cref="CoreException"/> with code <c>VaultChanged</c> is
    /// thrown.
    /// </summary>
    Task SaveAsync(string path, int backupRetention = 20,
        Func<bool>? databaseChanged = null);

    /// <summary>Ask the core's sync state machine what to do with the remote copy.</summary>
    Task<SyncDecisionDto> SyncDecideAsync(string remoteMetaJson, bool localDirty);

    /// <summary>Record the remote etag and content hash the local copy is now in sync with.</summary>
    Task SyncCommitAsync(string? etag, string? sha256);

    /// <summary>
    /// The encryption parameters the open file carries, read-only. Used to show
    /// the facts about a database without deciding anything for the user.
    /// </summary>
    Task<DatabaseInfoDto> GetDatabaseInfoAsync();

    /// <summary>
    /// Change the KDF the next save writes, explicitly. <paramref name="preset"/>
    /// is one of <c>keepass-classic</c>, <c>keepassxc</c>, <c>desktop</c> or
    /// <c>strong</c>; the core validates the values against the reader limits and
    /// drops the cached transformed key. The change only reaches the disk with the
    /// next <see cref="SaveAsync"/> (the app saves immediately after this call).
    /// </summary>
    Task<DatabaseInfoDto> SetKdfAsync(string preset);

    /// <summary>
    /// Change the KDF to the exact values another file carried, for restoring the
    /// parameters of an earlier copy that matches no named preset. Implementations
    /// that only know the named presets may throw
    /// <see cref="NotSupportedException"/>; the app's client supports the exact
    /// form because the core accepts an explicit KDF object.
    /// </summary>
    Task<DatabaseInfoDto> SetKdfValuesAsync(KdfInfoDto kdf)
        => throw new NotSupportedException(
            "This core client only supports the named KDF presets.");

    /// <summary>The KDBX built-in settings (recycle bin, history limits).</summary>
    Task<DatabaseSettingsDto> GetDatabaseSettingsAsync()
        => throw new NotSupportedException(
            "This core client does not expose the database settings.");

    /// <summary>
    /// Change the KDBX built-in settings; null fields stay as they are. The
    /// change marks the model dirty and reaches the file on the next save.
    /// </summary>
    Task<DatabaseSettingsDto> SetDatabaseSettingsAsync(bool? recycleBinEnabled,
        long? historyMaxItems)
        => throw new NotSupportedException(
            "This core client does not expose the database settings.");
}
