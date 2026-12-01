// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using Keepassity.Core;

namespace Keepassity.ViewModels;

/// <summary>One row of the encryption-parameter chooser.</summary>
/// <param name="Id">Preset identifier understood by the core (<c>keepass-classic</c> …).</param>
/// <param name="Title">What the preset follows or what it is.</param>
/// <param name="Strength">Encryption-strength label (offline cracking cost).</param>
/// <param name="Compatibility">Compatibility label (how many clients open it).</param>
public sealed record EncryptionChoice(string Id, string Title, string Strength,
    string Compatibility);

/// <summary>
/// The open database's encryption parameters as facts, plus the presets the user
/// may choose explicitly.
///
/// The read-only part only states the values that are in the file header; it does
/// not grade them. The chooser lists the presets with two columns — encryption
/// strength and compatibility — and nothing else: no timings, no score, no
/// recommendation. Judgment about which one fits belongs to the user, which is
/// why this view model never picks a different preset on its own.
/// </summary>
public sealed class EncryptionViewModel
{
    public const string ClassicPreset = "keepass-classic";
    public const string KeepassXcPreset = "keepassxc";
    public const string DesktopPreset = "desktop";
    public const string StrongPreset = "strong";

    private readonly IAppText _text;
    private readonly string? _currentPresetId;
    private string? _selectedId;

    public EncryptionViewModel(DatabaseInfoDto info, IAppText text)
    {
        ArgumentNullException.ThrowIfNull(info);
        _text = text ?? throw new ArgumentNullException(nameof(text));
        Kdf = info.Kdf;
        Summary = DescribeKdf(info.Kdf);
        _currentPresetId = MatchPresetId(info.Kdf);
        _selectedId = _currentPresetId;
        Choices = new[]
        {
            new EncryptionChoice(ClassicPreset,
                _text.T("Match the KeePass 2.x default"),
                _text.T("Weak"), _text.T("Strong")),
            new EncryptionChoice(KeepassXcPreset,
                _text.T("Match the KeePassXC default"),
                _text.T("Medium"), _text.T("Medium")),
            new EncryptionChoice(DesktopPreset,
                _text.T("Desktop only"),
                _text.T("Strong"), _text.T("Weak")),
            new EncryptionChoice(StrongPreset,
                _text.T("Stronger"),
                _text.T("Very strong"), _text.T("Weak")),
        };
    }

    /// <summary>The KDF the file currently carries, when the header reported one.</summary>
    public KdfInfoDto? Kdf { get; }

    /// <summary>The current parameters as one line ("Argon2id · 64 MiB · 3 iterations · 2 lanes").</summary>
    public string Summary { get; }

    /// <summary>The presets, in display order.</summary>
    public IReadOnlyList<EncryptionChoice> Choices { get; }

    /// <summary>Preset the user selected, or null when the current values match none.</summary>
    public string? SelectedId => _selectedId;

    /// <summary>
    /// True when the selected preset differs from what the file already carries.
    /// A custom profile that matches no preset starts out unselected, so the
    /// dialog cannot "change" anything until the user picks a row.
    /// </summary>
    public bool CanApply => _selectedId is not null && _selectedId != _currentPresetId;

    /// <summary>Select a preset row; unknown identifiers are ignored.</summary>
    public void Select(string? id)
    {
        if (id is null)
        {
            return;
        }
        if (Choices.Any(choice => choice.Id == id))
        {
            _selectedId = id;
        }
    }

    /// <summary>The preset whose values exactly equal <paramref name="kdf"/>, if any.</summary>
    public static string? MatchPresetId(KdfInfoDto? kdf)
    {
        if (kdf is null)
        {
            return null;
        }
        if (kdf.Type == "aes-kdf")
        {
            return kdf.Rounds == 600_000 ? ClassicPreset : null;
        }
        if (kdf.Type is not ("argon2id" or "argon2d"))
        {
            return null;
        }
        uint memory = kdf.MemoryMib ?? (kdf.MemoryKib ?? 0) / 1024;
        return (memory, kdf.Iterations, kdf.Parallelism) switch
        {
            (64, 3, 2) => KeepassXcPreset,
            (128, 6, 4) => DesktopPreset,
            (256, 8, 4) => StrongPreset,
            _ => null,
        };
    }

    private string DescribeKdf(KdfInfoDto? kdf)
    {
        if (kdf is null || string.IsNullOrEmpty(kdf.Type))
        {
            return _text.T("Not reported by the file header");
        }
        if (kdf.Type == "aes-kdf")
        {
            return _text.T("AES-KDF · {0} rounds",
                (kdf.Rounds ?? 0).ToString(CultureInfo.InvariantCulture));
        }
        string name = kdf.Type == "argon2d" ? "Argon2d" : "Argon2id";
        uint memory = kdf.MemoryMib ?? (kdf.MemoryKib ?? 0) / 1024;
        return _text.T("{0} · {1} MiB · {2} iterations · {3} lanes",
            name,
            memory.ToString(CultureInfo.InvariantCulture),
            (kdf.Iterations ?? 0).ToString(CultureInfo.InvariantCulture),
            (kdf.Parallelism ?? 0).ToString(CultureInfo.InvariantCulture));
    }
}
