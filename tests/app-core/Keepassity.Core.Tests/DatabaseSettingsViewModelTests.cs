// SPDX-License-Identifier: GPL-3.0-or-later
// Headless checks for the database settings page state.
using Keepassity.Core;
using Keepassity.ViewModels;

namespace Keepassity.CoreTests;

internal static class DatabaseSettingsViewModelTests
{
    public static void Run(TestCheck check)
    {
        void Check(string name, bool ok, string detail = "") => check(name, ok, detail);

        var profile = new VaultProfile
        {
            Uuid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            Name = "Keywords",
            WebDavUrl = "https://dav.example.test/Keywords.kdbx",
            WebDavUsername = "alice",
            SyncOnSave = true,
            BackupRetention = 20,
        };
        var info = new DatabaseInfoDto
        {
            FormatVersion = "4.1",
            VaultUuid = profile.Uuid,
            Name = "Keywords",
            Cipher = "aes256",
            Kdf = new KdfInfoDto
            {
                Type = "aes-kdf",
                Rounds = 600_000,
                MobileSafe = true,
            },
        };
        var kdbx = new DatabaseSettingsDto
        {
            RecycleBinEnabled = true,
            HistoryMaxItems = 10,
            HistoryMaxSize = 6 * 1024 * 1024,
        };

        var vm = new DatabaseSettingsViewModel(profile, info, kdbx,
            @"C:\vaults\Keywords.kdbx", 24_359, 1_794_757_695, FakeText.Instance);

        Check("database settings: identity is shown", vm.Name == "Keywords" &&
            vm.UuidText == profile.Uuid, vm.Name);
        Check("database settings: format and cipher are factual",
            vm.FormatText == "KDBX 4.1 · aes256", vm.FormatText);
        Check("database settings: size is human readable",
            vm.SizeText == "23.8 KiB", vm.SizeText);
        Check("database settings: the last sync is local time",
            vm.LastSyncText.StartsWith("Last sync ", StringComparison.Ordinal),
            vm.LastSyncText);
        Check("database settings: the source is read-only but visible",
            vm.HasWebDav && vm.WebDavUrlText.EndsWith("Keywords.kdbx", StringComparison.Ordinal) &&
            vm.WebDavUsernameText == "alice", vm.WebDavUrlText);
        Check("database settings: the encryption summary comes from the header",
            vm.Encryption.Summary == "AES-KDF · 600000 rounds", vm.Encryption.Summary);

        Check("database settings: nothing is dirty on open",
            !vm.ProfileChanged && !vm.KdbxSettingsChanged);

        // The page binds the Save button and the unsaved hint to these computed
        // flags, so every switch has to announce the new value.
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.RecycleBinEnabled = false;
        Check("database settings: a KDBX switch marks the file dirty",
            vm.KdbxSettingsChanged);
        Check("database settings: the KDBX dirty flag announces itself",
            changed.Contains(nameof(DatabaseSettingsViewModel.KdbxSettingsChanged)));
        vm.RecycleBinEnabled = true;
        Check("database settings: reverting clears the KDBX dirty flag",
            !vm.KdbxSettingsChanged);

        vm.HistoryMaxItems = 11;
        Check("database settings: the history limit marks the file dirty",
            vm.KdbxSettingsChanged);
        vm.HistoryMaxItems = 10;
        Check("database settings: the restored history limit clears the flag",
            !vm.KdbxSettingsChanged);

        vm.BackupRetention = 12;
        Check("database settings: the retention marks the profile dirty",
            vm.ProfileChanged);
        vm.BackupRetention = 20;
        Check("database settings: the restored retention clears the flag",
            !vm.ProfileChanged);

        vm.SyncOnSave = false;
        Check("database settings: the profile dirty flag announces itself",
            changed.Contains(nameof(DatabaseSettingsViewModel.ProfileChanged)));
        vm.SyncOnSave = true;

        vm.SyncOnSave = false;
        Check("database settings: a switch marks the profile dirty", vm.ProfileChanged);
        vm.SyncOnSave = true;
        Check("database settings: reverting clears the profile dirty flag", !vm.ProfileChanged);

        vm.BackupRetention = 5000;
        Check("database settings: retention is clamped to the allowed range",
            vm.BackupRetention == 200, vm.BackupRetention.ToString());
        vm.BackupRetention = 5;
        vm.ApplyToProfile();
        Check("database settings: applying writes the profile values",
            profile.BackupRetention == 5 && profile.SyncOnSave);

        vm.RecycleBinEnabled = false;
        Check("database settings: an KDBX switch marks the file dirty",
            vm.KdbxSettingsChanged);
        vm.HistoryMaxItems = -3;
        Check("database settings: history is clamped to zero",
            vm.HistoryMaxItems == 0, vm.HistoryMaxItems.ToString());
        vm.HistoryMaxItems = 25;
        DatabaseSettingsDto outgoing = vm.ToKdbxSettings();
        Check("database settings: the outgoing settings carry the edits",
            !outgoing.RecycleBinEnabled && outgoing.HistoryMaxItems == 25 &&
            outgoing.HistoryMaxSize == kdbx.HistoryMaxSize,
            $"{outgoing.RecycleBinEnabled}/{outgoing.HistoryMaxItems}");

        var localOnly = new VaultProfile { Uuid = "bbbb", SyncOnSave = false, BackupRetention = 3 };
        var localVm = new DatabaseSettingsViewModel(localOnly,
            new DatabaseInfoDto { FormatVersion = "4.0", VaultUuid = "bbbb" },
            new DatabaseSettingsDto { HistoryMaxItems = 10 },
            @"C:\vaults\Other.kdbx", 1024, null, FakeText.Instance);
        Check("database settings: a local vault says so",
            !localVm.HasWebDav && localVm.WebDavUrlText == "Not configured",
            localVm.WebDavUrlText);
        Check("database settings: an unnamed vault falls back",
            localVm.Name == "Untitled database" && localVm.LastSyncText == "Never synced",
            localVm.Name);
        Check("database settings: a small file is described in KiB",
            localVm.SizeText == "1 KiB", localVm.SizeText);
    }

    private sealed class FakeText : IAppText
    {
        public static readonly FakeText Instance = new();

        public string T(string english) => english;

        public string T(string format, params object?[] arguments) =>
            arguments.Length == 0 ? format : string.Format(format, arguments);

        public string TLong(string key, string english) => english;
    }
}
