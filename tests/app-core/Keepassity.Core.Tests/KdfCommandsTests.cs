// SPDX-License-Identifier: GPL-3.0-or-later
// Wire-shape checks for the set_kdf payloads the app sends to the core.
using System.Text.Json;
using Keepassity.Core;

namespace Keepassity.CoreTests;

internal static class KdfCommandsTests
{
    public static void Run(TestCheck check)
    {
        void Check(string name, bool ok, string detail = "") => check(name, ok, detail);

        string preset = KdfCommands.ForPreset("keepassxc");
        using (JsonDocument document = JsonDocument.Parse(preset))
        {
            JsonElement root = document.RootElement;
            Check("kdf command: preset payload names the command",
                root.GetProperty("command").GetString() == "set_kdf", preset);
            Check("kdf command: preset payload carries the preset",
                root.GetProperty("preset").GetString() == "keepassxc", preset);
        }

        string argon = KdfCommands.ForValues(new KdfInfoDto
        {
            Type = "argon2id",
            MemoryMib = 32,
            Iterations = 2,
            Parallelism = 3,
        });
        using (JsonDocument document = JsonDocument.Parse(argon))
        {
            JsonElement kdf = document.RootElement.GetProperty("kdf");
            Check("kdf command: explicit argon2 type",
                kdf.GetProperty("type").GetString() == "argon2id", argon);
            Check("kdf command: explicit memory in MiB",
                kdf.GetProperty("memory_mib").GetInt32() == 32, argon);
            Check("kdf command: explicit iterations and lanes",
                kdf.GetProperty("iterations").GetInt32() == 2 &&
                kdf.GetProperty("parallelism").GetInt32() == 3, argon);
        }

        string aes = KdfCommands.ForValues(new KdfInfoDto
        {
            Type = "aes-kdf",
            Rounds = 600_000,
        });
        using (JsonDocument document = JsonDocument.Parse(aes))
        {
            JsonElement kdf = document.RootElement.GetProperty("kdf");
            Check("kdf command: explicit AES-KDF rounds",
                kdf.GetProperty("type").GetString() == "aes-kdf" &&
                kdf.GetProperty("rounds").GetInt32() == 600_000, aes);
        }
    }
}
