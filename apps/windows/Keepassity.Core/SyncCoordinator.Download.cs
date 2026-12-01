// SPDX-License-Identifier: GPL-3.0-or-later
using System.Security.Cryptography;
using System.Text.Json;

namespace Keepassity.Core;

public sealed partial class SyncCoordinator
{

    private async Task<SyncReport> DownloadAsync(SyncRun run, SyncState state,
        WebDavFileInfo metadata)
    {
        byte[] bytes = await run.Remote.DownloadAsync(run.Cancellation);
        if (await LocalChangedSinceStartAsync(run))
        {
            return LocalChangedWhileSyncing(run, state);
        }
        string sha = Sha256Hex(bytes);
        bool contentChanged = true;
        if (!string.IsNullOrEmpty(state.Sha256))
        {
            contentChanged = !string.Equals(sha, state.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        else if (File.Exists(run.Document.Path))
        {
            byte[] localBytes = await run.Document.ReadBytesAsync();
            contentChanged = !string.Equals(sha, Sha256Hex(localBytes),
                StringComparison.OrdinalIgnoreCase);
        }
        if (contentChanged)
        {
            // The live database is only replaced after the downloaded bytes
            // decrypt with the current master password. A redirect page or a
            // corrupted body must not become the local vault; when the remote
            // copy itself is unreadable the user decides whether to repair it.
            SyncReport? unreadable = await VerifyRemoteOrRepairAsync(run, state, metadata,
                bytes);
            if (unreadable is not null)
            {
                return unreadable;
            }
            await run.Document.ReplaceAsync(bytes);
            run.LocalShaAtStart = sha;
            await run.Document.ReloadAsync();
        }
        await run.Core.SyncCommitAsync(metadata.ETag, sha);
        state.Etag = metadata.ETag;
        state.Sha256 = sha;
        state.Size = bytes.Length;
        state.RemoteModifiedUnix = metadata.ModifiedUnix;
        state.LocalDirty = false;
        state.LastSyncUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        SaveState(run, state);
        ClearConflictCopies();
        Report(run.Status, "Synced");
        return new SyncReport(SyncOutcome.Synced,
            contentChanged ? SyncNotice.Downloaded : SyncNotice.None);
    }

    private async Task<SyncReport> MergeAsync(SyncRun run, SyncState state,
        WebDavFileInfo metadata)
    {
        byte[] remote = await run.Remote.DownloadAsync(run.Cancellation);
        SyncReport? unreadable = await VerifyRemoteOrRepairAsync(run, state, metadata,
            remote);
        if (unreadable is not null)
        {
            return unreadable;
        }
        (string? localCopy, string? remoteCopy) = await PrepareConflictCopiesAsync(run, remote);
        SyncMergeResult merged = await run.Document.MergeRemoteAsync(remote);
        if (merged.Conflicts.Count == 0)
        {
            return await ApplyMergedAsync(run, state, metadata, merged, localCopy, remoteCopy);
        }

        SyncConflictChoice choice = SyncConflictChoice.Cancel;
        if (ConflictChoice is not null)
        {
            choice = await ConflictChoice(
                new SyncConflictContext(localCopy, remoteCopy, merged.Conflicts));
        }
        switch (choice)
        {
            case SyncConflictChoice.KeepLocal:
                return await KeepLocalAsync(run, state, metadata, localCopy, remoteCopy);
            case SyncConflictChoice.KeepRemote:
                return await KeepRemoteAsync(run, state, metadata, remote, localCopy,
                    remoteCopy);
            case SyncConflictChoice.KeepBoth:
                return await ApplyMergedAsync(run, state, metadata, merged, localCopy,
                    remoteCopy);
            default:
                state.LocalDirty = true;
                SaveState(run, state);
                Report(run.Status, "Conflict");
                return new SyncReport(SyncOutcome.ConflictPaused, SyncNotice.ConflictPaused,
                    localCopy, remoteCopy);
        }
    }

    private async Task<SyncReport> ApplyMergedAsync(SyncRun run, SyncState state,
        WebDavFileInfo metadata, SyncMergeResult merged, string? localCopy,
        string? remoteCopy)
    {
        if (await LocalChangedSinceStartAsync(run))
        {
            return LocalChangedWhileSyncing(run, state);
        }
        bool autoMerged = merged.Conflicts.Count == 0;
        await run.Document.ReplaceAsync(merged.Bytes);
        run.LocalShaAtStart = Sha256Hex(merged.Bytes);
        await run.Document.ReloadAsync();
        string? etag;
        try
        {
            etag = await run.Remote.UploadAsync(merged.Bytes, metadata.ETag, run.Cancellation);
        }
        catch (WebDavException ex) when (ex.Conflict)
        {
            state.LocalDirty = true;
            SaveState(run, state);
            Report(run.Status, "Conflict");
            return new SyncReport(SyncOutcome.RemoteChanged,
                SyncNotice.MergedRemoteChanged, localCopy, remoteCopy);
        }
        await CommitSyncedAsync(run, state, merged.Bytes, etag, metadata,
            autoMerged ? "Synced" : "Merged");
        return new SyncReport(SyncOutcome.Merged,
            autoMerged ? SyncNotice.MergedAutomatically : SyncNotice.MergedKeptBoth,
            localCopy, remoteCopy);
    }

    private async Task<SyncReport> KeepLocalAsync(SyncRun run, SyncState state,
        WebDavFileInfo metadata, string? localCopy, string? remoteCopy)
    {
        byte[] localBytes = await run.Document.ReadBytesAsync();
        string? etag;
        try
        {
            etag = await run.Remote.UploadAsync(localBytes, metadata.ETag, run.Cancellation);
        }
        catch (WebDavException ex) when (ex.Conflict)
        {
            state.LocalDirty = true;
            SaveState(run, state);
            Report(run.Status, "Conflict");
            return new SyncReport(SyncOutcome.RemoteChanged,
                SyncNotice.KeptLocalRemoteChanged, localCopy, remoteCopy);
        }
        await CommitSyncedAsync(run, state, localBytes, etag, metadata, "Synced");
        return new SyncReport(SyncOutcome.Synced, SyncNotice.KeptLocal, localCopy, remoteCopy);
    }

    private async Task<SyncReport> KeepRemoteAsync(SyncRun run, SyncState state,
        WebDavFileInfo metadata, byte[] remote, string? localCopy, string? remoteCopy)
    {
        if (await LocalChangedSinceStartAsync(run))
        {
            return LocalChangedWhileSyncing(run, state);
        }
        // MergeAsync verified these exact bytes before asking the conflict question.
        await run.Document.ReplaceAsync(remote);
        run.LocalShaAtStart = Sha256Hex(remote);
        await run.Document.ReloadAsync();
        await CommitSyncedAsync(run, state, remote, metadata.ETag, metadata, "Synced");
        return new SyncReport(SyncOutcome.Synced, SyncNotice.KeptRemote, localCopy,
            remoteCopy);
    }

    /// <summary>
    /// Record a successful sync: commit the baseline in the core, persist the
    /// sidecar, drop the conflict copies bookkeeping and report the status.
    /// The order matters: the core validates the hash before the sidecar claims
    /// the vault is clean, so a crash between the two leaves it dirty.
    /// </summary>
    private async Task CommitSyncedAsync(SyncRun run, SyncState state, byte[] bytes,
        string? etag, WebDavFileInfo? metadata, string statusSource)
    {
        string sha = Sha256Hex(bytes);
        await run.Core.SyncCommitAsync(etag, sha);
        state.Etag = etag;
        state.Sha256 = sha;
        state.Size = bytes.Length;
        if (metadata is not null)
        {
            state.RemoteModifiedUnix = metadata.ModifiedUnix;
        }
        state.LocalDirty = false;
        state.LastSyncUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        SaveState(run, state);
        ClearConflictCopies();
        Report(run.Status, statusSource);
    }
}
