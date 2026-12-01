// SPDX-License-Identifier: GPL-3.0-or-later
// Headless behaviour checks for the encryption-parameters view model.
using Keepassity.Core;
using Keepassity.ViewModels;

namespace Keepassity.CoreTests;

internal static class EncryptionViewModelTests
{
    public static void Run(TestCheck check)
    {
        void Check(string name, bool ok, string detail = "") => check(name, ok, detail);

        var argon = new DatabaseInfoDto
        {
            FormatVersion = "4.0",
            Cipher = "aes256",
            Compression = "gzip",
            Kdf = new KdfInfoDto
            {
                Type = "argon2id",
                MemoryKib = 64 * 1024,
                MemoryMib = 64,
                Iterations = 3,
                Parallelism = 2,
                Version = 0x13,
                MobileSafe = true,
            },
        };
        var vm = new EncryptionViewModel(argon, FakeText.Instance);

        Check("encryption shows the header values verbatim",
            vm.Summary == "Argon2id · 64 MiB · 3 iterations · 2 lanes", vm.Summary);
        Check("encryption matches the current preset",
            vm.SelectedId == EncryptionViewModel.KeepassXcPreset,
            vm.SelectedId ?? "<none>");
        Check("encryption cannot apply an unchanged preset", !vm.CanApply);
        Check("encryption offers four presets", vm.Choices.Count == 4,
            vm.Choices.Count.ToString());
        Check("encryption rows carry both columns",
            vm.Choices.All(choice => choice.Strength.Length > 0 &&
                                     choice.Compatibility.Length > 0 &&
                                     choice.Title.Length > 0));

        vm.Select(EncryptionViewModel.DesktopPreset);
        Check("encryption applies a different preset", vm.CanApply,
            vm.SelectedId ?? "<none>");
        vm.Select("no-such-preset");
        Check("encryption ignores unknown presets",
            vm.SelectedId == EncryptionViewModel.DesktopPreset);
        vm.Select(null);
        Check("encryption ignores a null selection",
            vm.SelectedId == EncryptionViewModel.DesktopPreset);

        var aes = new DatabaseInfoDto
        {
            FormatVersion = "4.1",
            Kdf = new KdfInfoDto { Type = "aes-kdf", Rounds = 600_000, MobileSafe = true },
        };
        var aesVm = new EncryptionViewModel(aes, FakeText.Instance);
        Check("encryption describes an AES-KDF header",
            aesVm.Summary == "AES-KDF · 600000 rounds", aesVm.Summary);
        Check("encryption matches the classic preset",
            aesVm.SelectedId == EncryptionViewModel.ClassicPreset,
            aesVm.SelectedId ?? "<none>");
        Check("encryption never applies without a change", !aesVm.CanApply);

        var custom = new DatabaseInfoDto
        {
            FormatVersion = "4.0",
            Kdf = new KdfInfoDto
            {
                Type = "argon2id",
                MemoryMib = 100,
                Iterations = 5,
                Parallelism = 4,
            },
        };
        var customVm = new EncryptionViewModel(custom, FakeText.Instance);
        Check("encryption reports a custom profile as described",
            customVm.Summary == "Argon2id · 100 MiB · 5 iterations · 4 lanes",
            customVm.Summary);
        Check("encryption does not preselect a custom profile",
            customVm.SelectedId is null && !customVm.CanApply);
        customVm.Select(EncryptionViewModel.ClassicPreset);
        Check("encryption can still switch a custom profile", customVm.CanApply);

        var unknown = new EncryptionViewModel(
            new DatabaseInfoDto { FormatVersion = "4.0" }, FakeText.Instance);
        Check("encryption states a missing KDF",
            unknown.Summary == "Not reported by the file header", unknown.Summary);
        Check("encryption has nothing to apply without a KDF",
            unknown.SelectedId is null && !unknown.CanApply);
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
