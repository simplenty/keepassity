// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.ViewManagement;
using Keepassity.ViewModels;

namespace Keepassity.App;

public sealed partial class MainWindow
{

    /// <summary>
    /// Show the parameters the file carries (facts only) and let the user pick a
    /// preset explicitly. Confirming is a full re-encryption: the core applies the
    /// new KDF, the normal save path backs up, verifies and replaces the file, and
    /// only then does the sync run.
    /// </summary>
    private async Task ShowEncryptionAsync()
    {
        if (!_core.IsOpen)
        {
            ShowToast(Loc.T("Unlock a database first."), InfoBarSeverity.Informational);
            return;
        }
        DatabaseInfoDto info;
        try
        {
            info = await _core.GetDatabaseInfoAsync();
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, InfoBarSeverity.Error);
            return;
        }

        var model = new EncryptionViewModel(info, LocText.Instance);
        var secondary = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"];
        var panel = new StackPanel { Spacing = 10, Width = 440 };
        panel.Children.Add(new TextBlock
        {
            Text = Loc.T("Current parameters"),
            FontSize = 12,
            Foreground = secondary,
        });
        panel.Children.Add(new TextBlock
        {
            Text = model.Summary,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        });

        var header = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 8, 0, 0) };
        header.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(1, GridUnitType.Star),
        });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock Header(string text, int column)
        {
            var block = new TextBlock
            {
                Text = text,
                FontSize = 12,
                Foreground = secondary,
            };
            Grid.SetColumn(block, column);
            return block;
        }
        header.Children.Add(Header(Loc.T("Preset"), 0));
        header.Children.Add(Header(Loc.T("Encryption strength"), 1));
        header.Children.Add(Header(Loc.T("Compatibility"), 2));
        panel.Children.Add(header);

        ContentDialog? dialog = null;
        foreach (EncryptionChoice choice in model.Choices)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star),
            });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = new TextBlock
            {
                Text = choice.Title,
                TextWrapping = TextWrapping.Wrap,
            };
            var strength = new TextBlock
            {
                Text = choice.Strength,
                FontSize = 12,
                Foreground = secondary,
            };
            var compatibility = new TextBlock
            {
                Text = choice.Compatibility,
                FontSize = 12,
                Foreground = secondary,
            };
            Grid.SetColumn(strength, 1);
            Grid.SetColumn(compatibility, 2);
            row.Children.Add(title);
            row.Children.Add(strength);
            row.Children.Add(compatibility);

            var radio = new RadioButton
            {
                Content = row,
                GroupName = "encryptionPreset",
                Tag = choice.Id,
                IsChecked = choice.Id == model.SelectedId,
                Margin = new Thickness(0, 2, 0, 2),
            };
            radio.Checked += (_, _) =>
            {
                model.Select(choice.Id);
                if (dialog is not null)
                {
                    dialog.IsPrimaryButtonEnabled = model.CanApply;
                }
            };
            panel.Children.Add(radio);
        }

        panel.Children.Add(new TextBlock
        {
            Text = Loc.TLong("Dialog.EncryptionChangeNote",
                "Changing the parameters re-encrypts the whole database. The " +
                "current file is backed up first and the result is verified " +
                "before it replaces the database; the change is then synced."),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = secondary,
        });

        dialog = new ContentDialog
        {
            Title = Loc.T("Encryption parameters"),
            Content = new ScrollViewer { Content = panel, MaxHeight = 460 },
            PrimaryButtonText = Loc.T("Change"),
            SecondaryButtonText = Loc.T("Use the saved parameters"),
            CloseButtonText = Loc.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = false,
            XamlRoot = Root.XamlRoot,
        };
        ContentDialogResult result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Secondary)
        {
            await RestoreSavedEncryptionAsync();
            return;
        }
        if (result != ContentDialogResult.Primary || model.SelectedId is null)
        {
            return;
        }
        string preset = model.SelectedId;
        try
        {
            await _core.SetKdfAsync(preset);
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, InfoBarSeverity.Error);
            return;
        }
        // The new parameters only exist in memory until the save succeeds; the
        // save path keeps a backup and verifies the ciphertext before replacing
        // the file, and the sync runs afterwards (SyncOnSave / IsSyncConfigured).
        if (await SaveAsync(silent: true))
        {
            ShowToast(Loc.T("Encryption parameters changed"), InfoBarSeverity.Success);
        }
    }

    /// <summary>
    /// Put back the parameters the newest readable backup carries — the way back
    /// to what the file had before an older build rewrote it. The backup is opened
    /// with the current master password in a throwaway handle; nothing else is
    /// read from it.
    /// </summary>
    private async Task RestoreSavedEncryptionAsync()
    {
        if (_dbPath is null || string.IsNullOrEmpty(_masterPassword))
        {
            return;
        }
        DatabaseInfoDto? saved = null;
        foreach (BackupEntry backup in BackupService.ListBackups(_dbPath).Take(5))
        {
            try
            {
                using var probe = new CoreClient();
                await probe.OpenAsync(backup.Path, _masterPassword);
                saved = await probe.GetDatabaseInfoAsync();
                break;
            }
            catch (Exception ex)
            {
                AppLog.Warn(
                    $"cannot read the encryption parameters of {backup.Path}: {ex.Message}");
            }
        }
        if (saved?.Kdf is null)
        {
            ShowToast(Loc.T("No readable backup carries the old parameters."),
                InfoBarSeverity.Warning);
            return;
        }
        try
        {
            await _core.SetKdfValuesAsync(saved.Kdf);
        }
        catch (NotSupportedException)
        {
            // A client that only knows the named presets can still restore a
            // profile that happens to equal one of them.
            string? preset = EncryptionViewModel.MatchPresetId(saved.Kdf);
            if (preset is null)
            {
                ShowToast(Loc.T("The saved copy uses custom parameters that are not " +
                                "one of the presets."), InfoBarSeverity.Warning);
                return;
            }
            await _core.SetKdfAsync(preset);
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, InfoBarSeverity.Error);
            return;
        }
        if (await SaveAsync(silent: true))
        {
            ShowToast(Loc.T("Encryption parameters restored"), InfoBarSeverity.Success);
        }
    }

    /// <summary>
    /// One hint per session when the open database is shared over WebDAV and its
    /// KDF needs more memory than mobile clients usually provide. Informational
    /// only: nothing is changed, and a local-only database is never mentioned.
    /// </summary>
    private async Task CheckEncryptionNoticeAsync()
    {
        if (_dbPath is null || !IsSyncConfigured || !_core.IsOpen ||
            !_encryptionNoticeShown.Add(_dbPath))
        {
            return;
        }
        try
        {
            DatabaseInfoDto info = await _core.GetDatabaseInfoAsync();
            if (info.Kdf is null || info.Kdf.MobileSafe)
            {
                return;
            }
            ShowToast(Loc.TLong("Notice.EncryptionShared",
                "This database is shared over WebDAV. Its encryption parameters " +
                "need more memory than mobile clients usually provide, so it may " +
                "not open there. The parameters are under Encryption parameters."),
                InfoBarSeverity.Informational);
        }
        catch (Exception ex)
        {
            AppLog.Warn("could not read the encryption parameters: " + ex.Message);
        }
    }

    // Paths that already showed the "shared with mobile clients" hint in this
    // session. The hint never blocks and never changes anything; showing it once
    // per open vault is enough.
    private readonly HashSet<string> _encryptionNoticeShown =
        new(StringComparer.OrdinalIgnoreCase);

    private Grid? _settingsHost;
    private bool _settingsBuilding;
}
