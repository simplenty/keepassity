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

    private async void TotpSetupButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentFull is null)
        {
            return;
        }
        EntryFullDto current = _currentFull;
        TotpConfigDto? existing = current.Totp;
        var secret = new TextBox
        {
            Header = Loc.T("Base32 secret"),
            Text = existing?.SecretBase32 ?? string.Empty,
            FontFamily = new FontFamily("Consolas"),
        };
        var algorithm = new ComboBox
        {
            Header = Loc.T("Algorithm"),
            ItemsSource = new[] { "SHA1", "SHA256", "SHA512" },
            SelectedItem = existing?.Algorithm ?? "SHA1",
        };
        var digits = new ComboBox
        {
            Header = Loc.T("Digits"),
            ItemsSource = new[] { "6", "8" },
            SelectedItem = (existing?.Digits ?? 6).ToString(),
        };
        var period = new NumberBox
        {
            Header = Loc.T("Period (seconds)"),
            Value = existing?.Period ?? 30,
            Minimum = 1,
            Maximum = 300,
        };
        var importStatus = new TextBlock
        {
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };
        var importFile = new Button { Content = Loc.T("Import QR image…") };
        var importClipboard = new Button { Content = Loc.T("Paste QR / otpauth…") };
        var importRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
        };
        importRow.Children.Add(importFile);
        importRow.Children.Add(importClipboard);
        async Task ApplyImportedUriAsync(string? uri)
        {
            if (string.IsNullOrWhiteSpace(uri) ||
                !uri.StartsWith("otpauth://", StringComparison.OrdinalIgnoreCase))
            {
                importStatus.Text = Loc.T("No otpauth QR code found. Paste a Base32 secret instead.");
                return;
            }
            try
            {
                TotpConfigDto parsed = await _core.ParseTotpUriAsync(uri);
                secret.Text = parsed.SecretBase32;
                algorithm.SelectedItem = parsed.Algorithm;
                digits.SelectedItem = parsed.Digits.ToString();
                period.Value = Math.Clamp(parsed.Period, 1, 300);
                string account = string.Join(" / ",
                    new[] { parsed.Issuer, parsed.Account }.Where(value =>
                        !string.IsNullOrWhiteSpace(value)));
                importStatus.Text = account.Length == 0
                    ? Loc.T("QR imported. Review the parameters and save.")
                    : Loc.T("Imported {0}. Review and save.", account);
            }
            catch (Exception ex)
            {
                importStatus.Text = Loc.T("Could not read otpauth URI: {0}", ex.Message);
            }
        }
        importFile.Click += async (_, _) =>
        {
            try
            {
                var picker = new FileOpenPicker
                {
                    SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                };
                foreach (string extension in new[]
                         {
                             ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff",
                         })
                {
                    picker.FileTypeFilter.Add(extension);
                }
                WinRT.Interop.InitializeWithWindow.Initialize(picker,
                    WinRT.Interop.WindowNative.GetWindowHandle(this));
                StorageFile? file = await picker.PickSingleFileAsync();
                if (file is not null)
                {
                    await ApplyImportedUriAsync(await QrDecoder.DecodeFileAsync(file));
                }
            }
            catch (Exception ex)
            {
                importStatus.Text = Loc.T("QR image failed: {0}", ex.Message);
            }
        };
        importClipboard.Click += async (_, _) =>
        {
            try
            {
                await ApplyImportedUriAsync(await QrDecoder.DecodeClipboardAsync());
            }
            catch (Exception ex)
            {
                importStatus.Text = Loc.T("Clipboard QR failed: {0}", ex.Message);
            }
        };
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(importRow);
        content.Children.Add(importStatus);
        content.Children.Add(secret);
        content.Children.Add(algorithm);
        content.Children.Add(digits);
        content.Children.Add(period);
        RightPanelResult result = await ShowDetailPanelAsync(
            existing is null ? Loc.T("Set up TOTP") : Loc.T("Edit TOTP"),
            content,
            Loc.T("Save"),
            existing is null ? null : Loc.T("Remove"));
        if (result == RightPanelResult.Secondary)
        {
            try
            {
                await _core.TotpDeleteAsync(current.Uuid);
                bool saved = await SaveAsync();
                await ReloadVaultAsync(current.Uuid);
                if (saved)
                {
                    ShowToast(Loc.T("TOTP removed"), InfoBarSeverity.Informational);
                }
            }
            catch (Exception ex)
            {
                ShowToast(ex.Message, InfoBarSeverity.Error);
            }
            return;
        }
        if (result != RightPanelResult.Primary)
        {
            return;
        }
        try
        {
            await _core.TotpSetAsync(current.Uuid, new TotpConfigDto
            {
                SecretBase32 = secret.Text.Trim(),
                Algorithm = algorithm.SelectedItem as string ?? "SHA1",
                Digits = int.TryParse(digits.SelectedItem as string, out int parsedDigits)
                    ? parsedDigits
                    : 6,
                Period = (int)Math.Clamp(period.Value, 1, 300),
                Encoder = "totp",
            });
            bool saved = await SaveAsync();
            await ReloadVaultAsync(current.Uuid);
            if (saved)
            {
                ShowToast(Loc.T("TOTP saved"), InfoBarSeverity.Success);
            }
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, InfoBarSeverity.Error);
        }
    }

}
