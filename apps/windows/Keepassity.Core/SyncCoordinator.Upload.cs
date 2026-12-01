// SPDX-License-Identifier: GPL-3.0-or-later
using System.Security.Cryptography;
using System.Text.Json;

namespace Keepassity.Core;

public sealed partial class SyncCoordinator
{

    private async Task<SyncReport> UpToDateAsync(SyncRun run, SyncState state,
        WebDavFileInfo metadata, bool degraded)
    {
        if (string.IsNullOrEmpty(state.Sha256))
        {
            // The remote says unchanged, but there is no content hash to record
            // as a baseline. Do not mark the vault clean; a later sync could
            // otherwise overwrite local edits.
            state.LocalDirty = true;
            SaveState(run, state);
            Report(run.Status, "Sync needs baseline");
            return new SyncReport(SyncOutcome.NeedsBaseline);
        }
        state.Etag = metadata.ETag;
        state.Size = metadata.Size;
        state.RemoteModifiedUnix = metadata.ModifiedUnix;
        state.LocalDirty = false;
        state.LastSyncUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await run.Core.SyncCommitAsync(state.Etag, state.Sha256);
        SaveState(run, state);
        Report(run.Status, degraded ? "Synced (degraded)" : "Synced");
        return new SyncReport(SyncOutcome.Synced, Degraded: degraded);
    }

    /// <summary>
    /// Upload with the same 0.5 s / 1.5 s / 4 s back-off schedule as the core
    /// sync state machine. A 412 (remote changed during the upload) is retried
    /// three times; after the last retry the remote change is resolved through the
    /// normal merge/conflict path, so the remote is never overwritten silently.
    /// </summary>
    private async Task<SyncReport> UploadWithBackoffAsync(SyncRun run, SyncState state)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return await UploadAsync(run, state);
            }
            catch (WebDavException ex) when (ex.Conflict)
            {
                if (attempt >= UploadConflictRetries)
                {
                    AppLog.Warn("sync: PUT 412 after three back-off retries; merging");
                    WebDavFileInfo? metadata =
                        await run.Remote.GetMetadataAsync(run.Cancellation);
                    if (metadata is null)
                    {
                        throw;
                    }
                    Report(run.Status, "Resolving conflict");
                    return await MergeAsync(run, state, metadata);
                }
                int delayMs = attempt switch
                {
                    0 => 500,
                    1 => 1500,
                    _ => 4000,
                };
                Report(run.Status, "Retrying sync in {0} ms", delayMs);
                AppLog.Warn($"sync: PUT 412, retry {attempt + 1}/3 after {delayMs} ms");
                await _delayAsync(TimeSpan.FromMilliseconds(delayMs), run.Cancellation);
            }
        }
    }

    private async Task<SyncReport> UploadAsync(SyncRun run, SyncState state)
    {
        byte[] bytes = await run.Core.SaveBytesAsync();
        string bytesSha = Sha256Hex(bytes);
        // The snapshot above can be older than a save that landed while the core
        // was serializing it; writing the snapshot would then undo that save.
        if (run.LocalShaAtStart is not null && File.Exists(run.Document.Path))
        {
            byte[] current = await run.Document.ReadBytesAsync();
            string currentSha = Sha256Hex(current);
            if (!string.Equals(currentSha, run.LocalShaAtStart,
                    StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(currentSha, bytesSha, StringComparison.OrdinalIgnoreCase))
            {
                return LocalChangedWhileSyncing(run, state);
            }
        }
        await run.Document.ReplaceAsync(bytes);
        // The coordinator itself just wrote the file; remember it so the
        // during-run edit guard only reacts to changes made after this point.
        run.LocalShaAtStart = bytesSha;
        string? etag = await run.Remote.UploadAsync(bytes, state.Etag, run.Cancellation);
        string sha = Sha256Hex(bytes);
        await run.Core.SyncCommitAsync(etag, sha);
        state.Etag = etag;
        state.Sha256 = sha;
        state.Size = bytes.Length;
        state.LocalDirty = false;
        state.LastSyncUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        SaveState(run, state);
        ClearConflictCopies();
        Report(run.Status, "Synced");
        return new SyncReport(SyncOutcome.Synced);
    }
}
