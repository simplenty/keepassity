// SPDX-License-Identifier: GPL-3.0-or-later
// Thin P/Invoke wrapper around the keepassity FFI v1 contract.
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Keepassity.App;


public sealed partial class CoreClient : ICoreClient
{
    private const string Library = "keepassity_ffi";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private IntPtr _handle;

    public bool IsOpen => _handle != IntPtr.Zero;
    public string? DatabasePath { get; private set; }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern uint kp_api_version();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr kp_last_error_json();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr kp_open(byte[] kdbx, UIntPtr len, byte[] optsJson);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int kp_verify(byte[] kdbx, UIntPtr len, byte[] optsJson);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int kp_lock(IntPtr handle);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int kp_close(IntPtr handle);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int kp_call(IntPtr handle, byte[] commandJson, out IntPtr outJson);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int kp_save(IntPtr handle, out IntPtr outBytes, out UIntPtr outLen);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int kp_create_database(byte[] optsJson, out IntPtr outBytes,
        out UIntPtr outLen);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int kp_sync_decide(IntPtr handle, byte[] remoteMetaJson,
        int localDirty, out IntPtr outJson);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int kp_sync_merge(IntPtr handle, byte[] remote, UIntPtr len,
        out IntPtr outBytes, out UIntPtr outLen, out IntPtr conflictsJson);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int kp_sync_commit(IntPtr handle, IntPtr etag, IntPtr sha256);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void kp_string_free(IntPtr value);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void kp_buffer_free(IntPtr value, UIntPtr len);

    public async Task OpenAsync(string path, string password)
    {
        byte[] bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
        await OpenCoreAsync(bytes, password, path).ConfigureAwait(false);
    }

    public async Task OpenBytesAsync(byte[] kdbx, string password, string? databasePath = null)
    {
        if (kdbx.Length == 0)
        {
            throw new CoreException("CorruptDatabase", "the database file is empty");
        }
        await OpenCoreAsync(kdbx, password, databasePath).ConfigureAwait(false);
    }

    private async Task OpenCoreAsync(byte[] bytes, string password, string? databasePath)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            CloseHandleLocked();
            await Task.Run(() =>
            {
                string error = LastError();
                if (kp_api_version() != 1)
                {
                    throw new CoreException("VersionMismatch",
                        $"FFI major version {kp_api_version()} is not supported (expected 1).");
                }
                byte[] options = Utf8Z(JsonSerializer.Serialize(new { password }));
                IntPtr handle = kp_open(bytes, (UIntPtr)bytes.LongLength, options);
                if (handle == IntPtr.Zero)
                {
                    error = LastError();
                    throw ParseError(error, "open database");
                }
                _handle = handle;
            }).ConfigureAwait(false);
            DatabasePath = databasePath;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _gate.Wait();
        try
        {
            CloseHandleLocked();
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    private void CloseHandleLocked()
    {
        if (_handle == IntPtr.Zero)
        {
            return;
        }
        _ = kp_close(_handle);
        _handle = IntPtr.Zero;
    }

    private async Task<T> CallAsync<T>(string command)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureOpen();
            return await Task.Run(() =>
            {
                byte[] input = Utf8Z(command);
                if (kp_call(_handle, input, out IntPtr output) != 0 || output == IntPtr.Zero)
                {
                    throw ParseError(LastError(), command);
                }
                try
                {
                    string json = Marshal.PtrToStringUTF8(output)
                        ?? throw new CoreException("Internal", "FFI returned null JSON.");
                    return JsonSerializer.Deserialize<T>(json, JsonOptions)
                        ?? throw new CoreException("Internal", "FFI returned empty JSON.");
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

    private void EnsureOpen()
    {
        if (_handle == IntPtr.Zero)
        {
            throw new CoreException("Locked", "database is locked");
        }
    }

    private static byte[] Utf8Z(string value) => Encoding.UTF8.GetBytes(value + "\0");

    private static CoreException ParseError(string json, string operation)
    {
        try
        {
            ErrorDto? error = JsonSerializer.Deserialize<ErrorDto>(json, JsonOptions);
            return new CoreException(error?.Code ?? "Internal",
                error?.Message ?? $"{operation} failed.");
        }
        catch (JsonException)
        {
            return new CoreException("Internal", $"{operation} failed: {json}");
        }
    }

    private static string LastError()
    {
        IntPtr pointer = kp_last_error_json();
        return pointer == IntPtr.Zero
            ? "{\"code\":\"Internal\",\"message\":\"no error details\"}"
            : Marshal.PtrToStringUTF8(pointer) ?? "{\"code\":\"Internal\",\"message\":\"null error\"}";
    }
}
