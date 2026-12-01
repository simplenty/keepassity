// SPDX-License-Identifier: GPL-3.0-or-later
using System.Security.Cryptography;
using System.Text.Json;

namespace Keepassity.Core;


/// <summary>Inputs for one sync run.</summary>
public sealed class SyncOptions
{
    public required string RemoteUrl { get; init; }
    public required string Username { get; init; }

    /// <summary>
    /// The current master password. Required before downloaded or remote-chosen
    /// bytes replace the local database; null/empty means the vault is locked and
    /// the run fails closed instead of writing unverified bytes.
    /// </summary>
    public string? MasterPassword { get; init; }
}

/// <summary>How a sync run ended, independent of how the shell renders it.</summary>
public enum SyncOutcome
{
    /// <summary>Local and remote are in sync (uploaded, downloaded or already equal).</summary>
    Synced,

    /// <summary>A merge was applied and uploaded.</summary>
    Merged,

    /// <summary>The remote is unchanged but no content hash exists to prove it.</summary>
    NeedsBaseline,

    /// <summary>The core asked to retry later; nothing was written.</summary>
    Retry,

    /// <summary>The remote is unreachable; nothing was written.</summary>
    Offline,

    /// <summary>The user paused the conflict; both copies are untouched and dirty.</summary>
    ConflictPaused,

    /// <summary>The local merged/kept bytes were applied but the remote changed again.</summary>
    RemoteChanged,

    /// <summary>
    /// The remote copy cannot be opened with the master password; nothing local
    /// was touched and the user has to decide whether to replace it.
    /// </summary>
    RemoteUnreadable,
}

/// <summary>The user-visible follow-up the shell should show after a run.</summary>
public enum SyncNotice
{
    None,
    Downloaded,
    MergedAutomatically,
    MergedKeptBoth,
    KeptLocal,
    KeptRemote,
    ConflictPaused,
    MergedRemoteChanged,
    KeptLocalRemoteChanged,
    LocalChangedWhileSyncing,
    RemoteUnreadable,
    RemoteRepaired,
    RemoteUnreadableRemoteChanged,
}

/// <summary>Result of a sync run: what happened and which notice to surface.</summary>
public sealed record SyncReport(
    SyncOutcome Outcome,
    SyncNotice Notice = SyncNotice.None,
    string? LocalCopy = null,
    string? RemoteCopy = null,
    string? Reason = null,
    bool Degraded = false);

/// <summary>
/// One status line for the navigation pane. The source string is an untranslated
/// catalog key; the shell renders it through the localization facade.
/// </summary>
public sealed record SyncStatusUpdate(string Source, object?[] Arguments);

/// <summary>What the shell needs to ask the user how to resolve a conflict.</summary>
public sealed record SyncConflictContext(
    string? LocalCopy,
    string? RemoteCopy,
    IReadOnlyList<SyncConflictDto> Conflicts);

/// <summary>The user's answer to a three-way merge conflict.</summary>
public enum SyncConflictChoice
{
    Cancel,
    KeepLocal,
    KeepRemote,
    KeepBoth,
}

/// <summary>
/// Runs one WebDAV sync: decide, upload with back-off, download, three-way merge
/// and the conflict rules, then record the new baseline.
///
/// This is the application-service layer of the sync protocol. Keeping it out of
/// the window is what makes the ordering rules testable: the local database is
/// only replaced by bytes that were verified with the master password, the disk
/// write always happens before the in-memory baseline commit, the baseline is
/// only saved after the core accepted it, and a failed step leaves the vault
/// dirty rather than silently clean.
/// </summary>
public sealed partial class SyncCoordinator
{
    private const int UploadConflictRetries = 3;

    private readonly SyncStateStore _states;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;

    // One local/remote copy pair per unresolved conflict: a repeated attempt for
    // the same pair reuses the copies instead of writing another pair each time.
    private string? _conflictLocalCopy;
    private string? _conflictRemoteCopy;

    /// <param name="delayAsync">
    /// Wait used by the upload back-off. Tests pass an immediate waiter so the
    /// retry schedule can be asserted without real waiting; the shell uses
    /// <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.
    /// </param>
    public SyncCoordinator(SyncStateStore states,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
    {
        _states = states ?? throw new ArgumentNullException(nameof(states));
        _delayAsync = delayAsync ?? Task.Delay;
    }

    /// <summary>
    /// Asked only when the three-way merge left conflicts. When unset (headless
    /// runs and tests) the run pauses the conflict without writing anything.
    /// </summary>
    public Func<SyncConflictContext, Task<SyncConflictChoice>>? ConflictChoice { get; set; }

    /// <summary>
    /// One-shot explicit user choice: when the downloaded remote copy cannot be
    /// opened with the master password, replace it with the verified local copy
    /// instead of pausing. Never enabled without asking the user: the unreadable
    /// remote may still be the only copy of data the user can recover elsewhere.
    /// </summary>
    public bool OverwriteUnreadableRemote { get; set; }

    /// <summary>
    /// Execute one sync run against <paramref name="remote"/>. Network and core
    /// exceptions propagate to the caller unchanged; anything already written to
    /// disk has a recorded dirty baseline at that point.
    /// </summary>
    public async Task<SyncReport> RunAsync(ISyncRemote remote, IVaultDocument document,
        ICoreClient core, SyncOptions options, Action<SyncStatusUpdate>? status = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(remote);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(options);
        var run = new SyncRun(
            remote,
            document,
            core,
            options.RemoteUrl.Trim(),
            options.Username.Trim(),
            options.MasterPassword,
            status,
            cancellationToken);
        return await ExecuteAsync(run);
    }

    private sealed record SyncRun(
        ISyncRemote Remote,
        IVaultDocument Document,
        ICoreClient Core,
        string Url,
        string Username,
        string? MasterPassword,
        Action<SyncStatusUpdate>? Status,
        CancellationToken Cancellation)
    {
        /// <summary>
        /// Hash of the local file when this run started. A save that lands while
        /// the run downloads, merges or verifies must not be overwritten by the
        /// older result the decision was based on.
        /// </summary>
        public string? LocalShaAtStart { get; set; }
    }

    private async Task<SyncReport> ExecuteAsync(SyncRun run)
    {
        SyncState state = _states.Load(run.Url, run.Username, run.Document.Path);
        byte[]? localAtStart = File.Exists(run.Document.Path)
            ? await run.Document.ReadBytesAsync()
            : null;
        if (localAtStart is not null)
        {
            run.LocalShaAtStart = Sha256Hex(localAtStart);
        }
        if (!string.IsNullOrEmpty(state.Sha256))
        {
            await run.Core.SyncCommitAsync(state.Etag, state.Sha256);
            // The sidecar is only clean if the local file still is the bytes that
            // were synced. A crash between the database write and the sidecar
            // write leaves the old sidecar behind; treat the vault as dirty
            // instead of letting the next sync no-op and lose the upload.
            if (localAtStart is not null &&
                !string.Equals(run.LocalShaAtStart, state.Sha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                AppLog.Warn(
                    "sync: local database differs from the synced baseline; treating it as dirty");
                state.LocalDirty = true;
            }
        }

        WebDavFileInfo? metadata = await run.Remote.GetMetadataAsync(run.Cancellation);
        if (metadata is null)
        {
            // The remote file does not exist yet: the local database becomes the
            // first version on the server.
            return await UploadWithBackoffAsync(run, state);
        }

        string remoteMeta = JsonSerializer.Serialize(new
        {
            etag = metadata.ETag,
            size = metadata.Size,
            modified_unix = metadata.ModifiedUnix,
            reliability = metadata.ETag is null ? "degraded" : "full",
        });
        SyncDecisionDto decision = await run.Core.SyncDecideAsync(remoteMeta, state.LocalDirty);
        switch (decision.Action)
        {
            case "up_to_date":
                return await UpToDateAsync(run, state, metadata, decision.Degraded);
            case "upload":
                return await UploadWithBackoffAsync(run, state);
            case "download":
                return await DownloadAsync(run, state, metadata);
            case "download_and_merge":
            case "conflict":
                return await MergeAsync(run, state, metadata);
            case "retry":
                Report(run.Status, "Sync retry");
                return new SyncReport(SyncOutcome.Retry);
            case "offline":
            default:
                Report(run.Status, "Offline");
                return new SyncReport(SyncOutcome.Offline, Reason: decision.Reason);
        }
    }

    private sealed record ConflictIdentity(string Signature, string LocalSha,
        string RemoteSha)
    {
        /// <summary>Compact name-safe form used in the copy file names.</summary>
        public string ShortSignature => LocalSha[..8] + "-" + RemoteSha[..8];
    }

    private static (string Local, string Remote) ConflictCopyPaths(string databasePath,
        string signature)
    {
        string directory = Path.GetDirectoryName(databasePath)!;
        string stem = Path.GetFileNameWithoutExtension(databasePath);
        string extension = Path.GetExtension(databasePath);
        string[] parts = signature.Split(':');
        string shortSignature = parts.Length == 2 && parts[0].Length >= 8 &&
                                parts[1].Length >= 8
            ? parts[0][..8] + "-" + parts[1][..8]
            : signature.Replace(':', '-')[..Math.Min(16, signature.Length)];
        return (
            Path.Combine(directory, $"{stem} (conflict {shortSignature}){extension}"),
            Path.Combine(directory, $"{stem} (remote conflict {shortSignature}){extension}"));
    }

    private static bool IsUnreadableRemote(CoreException ex)
        => ex.Code is "BadPassword" or "CorruptDatabase" or "Corrupt";

    private static void RequireMasterPassword(SyncRun run)
    {
        if (string.IsNullOrEmpty(run.MasterPassword))
        {
            throw new InvalidOperationException(
                "Unlock the vault before applying remote changes.");
        }
    }

    private void SaveState(SyncRun run, SyncState state)
        => _states.Save(run.Url, run.Username, run.Document.Path, state);

    private void ClearConflictCopies()
    {
        _conflictLocalCopy = null;
        _conflictRemoteCopy = null;
    }

    private static void Report(Action<SyncStatusUpdate>? status, string source,
        params object?[] arguments)
        => status?.Invoke(new SyncStatusUpdate(source, arguments));

    private static string Sha256Hex(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
