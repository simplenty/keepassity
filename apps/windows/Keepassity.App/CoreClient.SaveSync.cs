// SPDX-License-Identifier: GPL-3.0-or-later
// Thin P/Invoke wrapper around the keepassity FFI v1 contract.
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Keepassity.App;

public sealed partial class CoreClient : ICoreClient
{

    public async Task<byte[]> SaveBytesAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureOpen();
            return await Task.Run(() =>
            {
                if (kp_save(_handle, out IntPtr pointer, out UIntPtr length) != 0 ||
                    pointer == IntPtr.Zero)
                {
                    throw ParseError(LastError(), "save database");
                }
                try
                {
                    var result = new byte[checked((int)length.ToUInt64())];
                    Marshal.Copy(pointer, result, 0, result.Length);
                    return result;
                }
                finally
                {
                    kp_buffer_free(pointer, length);
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(string path, int backupRetention = 20,
        Func<bool>? databaseChanged = null)
    {
        byte[] bytes = await SaveBytesAsync().ConfigureAwait(false);
        // The model was already serialized; the caller gets one last chance to
        // notice that another program replaced the file while the KDF/write was
        // running. This closes the window between "check, then save".
        if (databaseChanged?.Invoke() == true)
        {
            throw new CoreException("VaultChanged",
                "the database changed outside this window");
        }
        // The bytes come from the core writer; AtomicFile makes the placement
        // durable (write-through, flush, backup, atomic replace) and leaves no
        // partial database if the process dies mid-save.
        await Task.Run(() => AtomicFile.Replace(path, bytes, backupRetention, "save",
                databaseChanged))
            .ConfigureAwait(false);
        DatabasePath = path;
    }

    public async Task<SyncDecisionDto> SyncDecideAsync(string remoteMetaJson, bool localDirty)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureOpen();
            return await Task.Run(() =>
            {
                if (kp_sync_decide(_handle, Utf8Z(remoteMetaJson), localDirty ? 1 : 0,
                        out IntPtr output) != 0 || output == IntPtr.Zero)
                {
                    throw ParseError(LastError(), "sync decide");
                }
                try
                {
                    string json = Marshal.PtrToStringUTF8(output)
                        ?? throw new CoreException("Internal", "sync decide returned null.");
                    return JsonSerializer.Deserialize<SyncDecisionDto>(json, JsonOptions)
                        ?? throw new CoreException("Internal", "sync decide returned empty JSON.");
                }
                finally
                {
                    kp_string_free(output);
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SyncMergeResult> SyncMergeAsync(byte[] remote)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureOpen();
            return await Task.Run(() =>
            {
                if (kp_sync_merge(_handle, remote, (UIntPtr)remote.LongLength,
                        out IntPtr bytesPointer, out UIntPtr bytesLength,
                        out IntPtr conflictsPointer) != 0 ||
                    bytesPointer == IntPtr.Zero || conflictsPointer == IntPtr.Zero)
                {
                    throw ParseError(LastError(), "sync merge");
                }
                try
                {
                    var bytes = new byte[checked((int)bytesLength.ToUInt64())];
                    Marshal.Copy(bytesPointer, bytes, 0, bytes.Length);
                    string conflictsJson = Marshal.PtrToStringUTF8(conflictsPointer)
                        ?? "[]";
                    List<SyncConflictDto> conflicts = JsonSerializer.Deserialize<List<SyncConflictDto>>(
                        conflictsJson, JsonOptions) ?? new List<SyncConflictDto>();
                    return new SyncMergeResult(bytes, conflicts);
                }
                finally
                {
                    kp_buffer_free(bytesPointer, bytesLength);
                    kp_string_free(conflictsPointer);
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SyncCommitAsync(string? etag, string? sha256)
    {
        if (sha256 is not { Length: 64 } ||
            !sha256.All(character => character is >= '0' and <= '9'
                or >= 'a' and <= 'f' or >= 'A' and <= 'F'))
        {
            throw new ArgumentException(
                "A sync baseline needs the 64-character SHA-256 of the synced bytes.",
                nameof(sha256));
        }
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureOpen();
            await Task.Run(() =>
            {
                IntPtr etagPointer = IntPtr.Zero;
                IntPtr shaPointer = IntPtr.Zero;
                try
                {
                    if (etag is not null)
                    {
                        etagPointer = Marshal.StringToCoTaskMemUTF8(etag);
                    }
                    if (sha256 is not null)
                    {
                        shaPointer = Marshal.StringToCoTaskMemUTF8(sha256);
                    }
                    if (kp_sync_commit(_handle, etagPointer, shaPointer) != 0)
                    {
                        throw ParseError(LastError(), "sync commit");
                    }
                }
                finally
                {
                    if (etagPointer != IntPtr.Zero)
                    {
                        Marshal.FreeCoTaskMem(etagPointer);
                    }
                    if (shaPointer != IntPtr.Zero)
                    {
                        Marshal.FreeCoTaskMem(shaPointer);
                    }
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task LockAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_handle != IntPtr.Zero)
            {
                _ = kp_lock(_handle);
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
