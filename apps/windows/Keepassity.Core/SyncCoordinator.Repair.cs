// SPDX-License-Identifier: GPL-3.0-or-later
using System.Security.Cryptography;
using System.Text.Json;

namespace Keepassity.Core;

public sealed partial class SyncCoordinator
{

    /// <summary>
    /// True when the local file no longer has the bytes this run started with:
    /// a save landed after the decision, so applying the older sync result would
    /// silently undo it.
    /// </summary>
    private static async Task<bool> LocalChangedSinceStartAsync(SyncRun run)
    {
        if (run.LocalShaAtStart is null || !File.Exists(run.Document.Path))
        {
            return false;
        }
        byte[] current = await run.Document.ReadBytesAsync();
        return !string.Equals(Sha256Hex(current), run.LocalShaAtStart,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Stop before replacing or uploading: keep the newer local save, mark the
    /// vault dirty and let the next sync merge the two sides.
    /// </summary>
    private SyncReport LocalChangedWhileSyncing(SyncRun run, SyncState state)
    {
        AppLog.Info("sync: the local database changed during the run; pausing");
        state.LocalDirty = true;
        SaveState(run, state);
        Report(run.Status, "Local changed");
        return new SyncReport(SyncOutcome.ConflictPaused,
            SyncNotice.LocalChangedWhileSyncing);
    }

    /// <summary>
    /// Verify downloaded remote bytes before they may replace anything. Returns a
    /// report when the remote copy cannot be opened; the caller then returns it
    /// unchanged. A null result means the bytes are readable.
    /// </summary>
    private async Task<SyncReport?> VerifyRemoteOrRepairAsync(SyncRun run, SyncState state,
        WebDavFileInfo metadata, byte[] remote)
    {
        RequireMasterPassword(run);
        try
        {
            await run.Core.VerifyAsync(remote, run.MasterPassword!);
            return null;
        }
        catch (CoreException ex) when (IsUnreadableRemote(ex))
        {
            return await RepairUnreadableRemoteAsync(run, state, metadata, remote, ex);
        }
    }

    /// <summary>
    /// An unreadable remote copy never overwrites the local vault. Its exact bytes
    /// are first preserved next to the local database (the server copy may be the
    /// only other copy of data, or may be a valid database protected by a different
    /// password). By default the run then pauses; only an explicit user choice
    /// (<see cref="OverwriteUnreadableRemote"/>) uploads the verified local copy.
    /// </summary>
    private async Task<SyncReport> RepairUnreadableRemoteAsync(SyncRun run, SyncState state,
        WebDavFileInfo metadata, byte[] remote, CoreException cause)
    {
        string? preserved = await PreserveUnreadableRemoteAsync(run, remote);
        if (!OverwriteUnreadableRemote)
        {
            state.LocalDirty = true;
            SaveState(run, state);
            AppLog.Warn("sync: the remote database cannot be opened with this password; " +
                        "keeping the local copy");
            Report(run.Status, "Remote unreadable");
            return new SyncReport(SyncOutcome.RemoteUnreadable,
                SyncNotice.RemoteUnreadable, RemoteCopy: preserved, Reason: cause.Code);
        }
        AppLog.Warn("sync: replacing an unreadable remote database with the verified local copy");
        byte[] localBytes = await run.Document.ReadBytesAsync();
        string? etag;
        try
        {
            etag = await run.Remote.UploadAsync(localBytes, metadata.ETag,
                run.Cancellation);
        }
        catch (WebDavException ex) when (ex.Conflict)
        {
            state.LocalDirty = true;
            SaveState(run, state);
            Report(run.Status, "Conflict");
            return new SyncReport(SyncOutcome.RemoteChanged,
                SyncNotice.RemoteUnreadableRemoteChanged, RemoteCopy: preserved);
        }
        await CommitSyncedAsync(run, state, localBytes, etag, metadata, "Remote repaired");
        return new SyncReport(SyncOutcome.Synced, SyncNotice.RemoteRepaired,
            RemoteCopy: preserved);
    }

    /// <summary>
    /// Keep the unreadable remote bytes under a deterministic hash-derived name next
    /// to the local database before any repair can overwrite them. Best effort: a
    /// failure to preserve must not block the safe default of keeping local data.
    /// </summary>
    private static async Task<string?> PreserveUnreadableRemoteAsync(SyncRun run,
        byte[] remote)
    {
        try
        {
            string databasePath = run.Document.Path;
            string directory = Path.GetDirectoryName(databasePath)!;
            string stem = Path.GetFileNameWithoutExtension(databasePath);
            string extension = Path.GetExtension(databasePath);
            string hash = Sha256Hex(remote);
            string path = Path.Combine(directory,
                $"{stem} (unreadable remote {hash[..8]}){extension}");
            int suffix = 1;
            while (File.Exists(path))
            {
                try
                {
                    if (string.Equals(Sha256Hex(File.ReadAllBytes(path)), hash,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        return path;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Unreadable existing file: choose another name below.
                }
                path = Path.Combine(directory,
                    $"{stem} (unreadable remote {hash[..8]}-{suffix++}){extension}");
            }
            await Task.Run(() => AtomicFile.Write(path, remote));
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"the unreadable remote copy could not be preserved: {ex.Message}");
            return null;
        }
    }
}
