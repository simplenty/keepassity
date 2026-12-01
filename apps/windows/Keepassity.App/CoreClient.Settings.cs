// SPDX-License-Identifier: GPL-3.0-or-later
// Thin P/Invoke wrapper around the keepassity FFI v1 contract.
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Keepassity.App;

public sealed partial class CoreClient : ICoreClient
{

    /// <summary>
    /// Decrypt and validate KDBX bytes without keeping a handle. Used before
    /// replacing a local database with downloaded or restored bytes.
    /// </summary>
    public async Task VerifyAsync(byte[] bytes, string password)
    {
        if (bytes.Length == 0)
        {
            throw new ArgumentException("The database buffer is empty.", nameof(bytes));
        }
        if (string.IsNullOrEmpty(password))
        {
            throw new ArgumentException("The master password is required.", nameof(password));
        }
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                byte[] options = Utf8Z(JsonSerializer.Serialize(new { password }));
                if (kp_verify(bytes, (UIntPtr)bytes.LongLength, options) != 0)
                {
                    throw ParseError(LastError(), "verify database");
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<byte[]> CreateDatabaseAsync(string name, string password)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                byte[] options = Utf8Z(JsonSerializer.Serialize(new { name, password }));
                if (kp_create_database(options, out IntPtr pointer, out UIntPtr length) != 0 ||
                    pointer == IntPtr.Zero)
                {
                    throw ParseError(LastError(), "create database");
                }
                try
                {
                    var bytes = new byte[checked((int)length.ToUInt64())];
                    Marshal.Copy(pointer, bytes, 0, bytes.Length);
                    return bytes;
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

    public async Task<DatabaseInfoDto> GetDatabaseInfoAsync()
        => await CallAsync<DatabaseInfoDto>("{\"command\":\"database_info\"}")
            .ConfigureAwait(false);

    public async Task<DatabaseInfoDto> SetKdfAsync(string preset)
    {
        string command = KdfCommands.ForPreset(preset);
        return await CallAsync<DatabaseInfoDto>(command).ConfigureAwait(false);
    }

    public async Task<DatabaseInfoDto> SetKdfValuesAsync(KdfInfoDto kdf)
    {
        string command = KdfCommands.ForValues(kdf);
        return await CallAsync<DatabaseInfoDto>(command).ConfigureAwait(false);
    }

    public async Task<DatabaseSettingsDto> GetDatabaseSettingsAsync()
        => await CallAsync<DatabaseSettingsDto>("{\"command\":\"database_settings\"}")
            .ConfigureAwait(false);

    public async Task<DatabaseSettingsDto> SetDatabaseSettingsAsync(
        bool? recycleBinEnabled, long? historyMaxItems)
    {
        if (recycleBinEnabled is null && historyMaxItems is null)
        {
            throw new ArgumentException(
                "SetDatabaseSettingsAsync needs at least one field to change.",
                nameof(historyMaxItems));
        }
        string command = JsonSerializer.Serialize(new
        {
            command = "set_database_settings",
            recycle_bin_enabled = recycleBinEnabled,
            history_max_items = historyMaxItems,
        });
        return await CallAsync<DatabaseSettingsDto>(command).ConfigureAwait(false);
    }
}
