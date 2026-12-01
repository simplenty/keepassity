// SPDX-License-Identifier: GPL-3.0-or-later
using System.Security.Cryptography;
using System.Text.Json;

namespace Keepassity.Core;

public sealed partial class SyncCoordinator
{

    /// <summary>
    /// Keep one local/remote copy pair for an unresolved conflict. The names are
    /// derived from the two content hashes, so the same unresolved pair is reused
    /// even after a restart instead of writing another timestamped pair into the
    /// vault folder on every launch.
    /// </summary>
    private async Task<(string? LocalCopy, string? RemoteCopy)> PrepareConflictCopiesAsync(
        SyncRun run, byte[] remote)
    {
        ConflictIdentity? identity = await ConflictIdentityAsync(run, remote);
        if (identity is null)
        {
            return (null, null);
        }
        (string expectedLocal, string expectedRemote) =
            ConflictCopyPaths(run.Document.Path, identity.Signature);
        if (await FileHasHashAsync(expectedLocal, identity.LocalSha) &&
            await FileHasHashAsync(expectedRemote, identity.RemoteSha))
        {
            _conflictLocalCopy = expectedLocal;
            _conflictRemoteCopy = expectedRemote;
            return (expectedLocal, expectedRemote);
        }
        _conflictLocalCopy = CreateConflictCopy(run.Document.Path,
            "conflict", identity.ShortSignature, copySource: true, content: null);
        _conflictRemoteCopy = CreateConflictCopy(run.Document.Path,
            "remote conflict", identity.ShortSignature, copySource: false, content: remote);
        return (_conflictLocalCopy, _conflictRemoteCopy);
    }

    private async Task<ConflictIdentity?> ConflictIdentityAsync(SyncRun run, byte[] remote)
    {
        try
        {
            byte[] local = await run.Document.ReadBytesAsync();
            string localSha = Sha256Hex(local);
            string remoteSha = Sha256Hex(remote);
            return new ConflictIdentity(localSha + ":" + remoteSha, localSha, remoteSha);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static Task<bool> FileHasHashAsync(string path, string expectedSha)
    {
        if (!File.Exists(path))
        {
            return Task.FromResult(false);
        }
        try
        {
            string actual = Sha256Hex(File.ReadAllBytes(path));
            return Task.FromResult(string.Equals(actual, expectedSha,
                StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(false);
        }
    }

    /// <summary>
    /// Write a conflict copy under a deterministic name. An existing file with
    /// the same name but different bytes (for example a user-edited conflict
    /// copy) is never overwritten; the new copy gets a numeric suffix.
    /// </summary>
    private static string CreateConflictCopy(string databasePath, string label,
        string shortSignature, bool copySource, byte[]? content)
    {
        string directory = Path.GetDirectoryName(databasePath)!;
        string stem = Path.GetFileNameWithoutExtension(databasePath);
        string extension = Path.GetExtension(databasePath);
        string path = Path.Combine(directory,
            $"{stem} ({label} {shortSignature}){extension}");
        int suffix = 1;
        while (File.Exists(path))
        {
            path = Path.Combine(directory,
                $"{stem} ({label} {shortSignature}-{suffix++}){extension}");
        }
        if (copySource)
        {
            AtomicFile.Copy(databasePath, path);
        }
        else
        {
            AtomicFile.Write(path, content!);
        }
        return path;
    }
}
