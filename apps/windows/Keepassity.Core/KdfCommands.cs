// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json;

namespace Keepassity.Core;

/// <summary>
/// JSON payloads for the core's <c>set_kdf</c> command.
///
/// They live in the platform-neutral assembly so the wire shape can be checked
/// without the shell or the native library: a typo here would otherwise only
/// show up as a failed call inside the running app.
/// </summary>
public static class KdfCommands
{
    /// <summary>Select one of the named presets (<c>keepass-classic</c> …).</summary>
    public static string ForPreset(string preset)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(preset);
        return JsonSerializer.Serialize(new
        {
            command = "set_kdf",
            preset,
        });
    }

    /// <summary>Apply exact values, used when restoring what an earlier copy carried.</summary>
    public static string ForValues(KdfInfoDto kdf)
    {
        ArgumentNullException.ThrowIfNull(kdf);
        ArgumentException.ThrowIfNullOrWhiteSpace(kdf.Type);
        return JsonSerializer.Serialize(new
        {
            command = "set_kdf",
            kdf = new
            {
                type = kdf.Type,
                memory_mib = kdf.MemoryMib ?? (kdf.MemoryKib ?? 0) / 1024,
                iterations = kdf.Iterations ?? 0,
                parallelism = kdf.Parallelism ?? 0,
                rounds = kdf.Rounds ?? 0,
            },
        });
    }
}
