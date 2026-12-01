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
    /// Generates a one-time password code. Pass <paramref name="atUnix"/> to
    /// compute the code for a specific Unix second (used to pre-fetch the next
    /// TOTP window); null asks the core for the current window.
    /// </summary>
    public async Task<TotpCodeDto?> TotpCodeAsync(string uuid, long? atUnix = null)
    {
        try
        {
            string command = atUnix is null
                ? JsonSerializer.Serialize(new
                {
                    command = "totp_code",
                    uuid,
                })
                : JsonSerializer.Serialize(new
                {
                    command = "totp_code",
                    uuid,
                    at_unix = Math.Max(0, atUnix.Value),
                });
            return await CallAsync<TotpCodeDto>(command).ConfigureAwait(false);
        }
        catch (CoreException ex) when (ex.Code == "NotFound")
        {
            return null;
        }
    }

    public async Task<TotpConfigDto> ParseTotpUriAsync(string uri)
        => await CallAsync<TotpConfigDto>(JsonSerializer.Serialize(new
        {
            command = "totp_parse_uri",
            uri,
        })).ConfigureAwait(false);

    public async Task TotpSetAsync(string uuid, TotpConfigDto config)
        => _ = await CallAsync<JsonElement>(JsonSerializer.Serialize(new
        {
            command = "totp_set",
            uuid,
            config,
        })).ConfigureAwait(false);

    public async Task TotpDeleteAsync(string uuid)
        => _ = await CallAsync<JsonElement>(JsonSerializer.Serialize(new
        {
            command = "totp_delete",
            uuid,
        })).ConfigureAwait(false);

    /// <summary>
    /// Generates a random password through the core. The character classes are
    /// passed to the core so entropy matches the actual alphabet; symbols stay
    /// comma/quote free so the result is safe in every password box.
    /// </summary>
    public async Task<PasswordGenerateDto> GeneratePasswordAsync(int length = 20,
        bool excludeAmbiguous = true, bool lowercase = true, bool uppercase = true,
        bool digits = true, bool symbols = true)
        => await CallAsync<PasswordGenerateDto>(JsonSerializer.Serialize(new
        {
            command = "password_generate",
            length = Math.Clamp(length, 1, 256),
            classes = new
            {
                lowercase,
                uppercase,
                digits,
                symbols,
            },
            exclude_ambiguous = excludeAmbiguous,
        })).ConfigureAwait(false);
}
