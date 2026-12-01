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

    private static UIElement CreateFormSection(string label, UIElement content)
    {
        var card = new Border
        {
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18),
            Child = content,
        };
        var section = new StackPanel { Spacing = 8 };
        section.Children.Add(new TextBlock
        {
            Text = label,
            Style = (Style)Application.Current.Resources["SectionLabel"],
            Margin = new Thickness(2, 0, 0, 0),
        });
        section.Children.Add(card);
        return section;
    }

    private StackPanel BuildTotpImportRow(TextBox secret, ComboBox algorithm,
        ComboBox digits, NumberBox period, TextBlock status)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var importFile = new Button
        {
            Content = CreateIconLabel(Loc.T("Import QR image…"), "\uE8B7"),
        };
        var importClipboard = new Button
        {
            Content = CreateIconLabel(Loc.T("Paste QR / otpauth…"), "\uE77F"),
        };
        async Task ApplyImportedUriAsync(string? uri)
        {
            if (string.IsNullOrWhiteSpace(uri) ||
                !uri.StartsWith("otpauth://", StringComparison.OrdinalIgnoreCase))
            {
                status.Text = Loc.T("No otpauth QR code found. Paste a Base32 secret instead.");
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
                status.Text = account.Length == 0
                    ? Loc.T("QR imported. Review the parameters and save.")
                    : Loc.T("Imported {0}. Review and save.", account);
            }
            catch (Exception ex)
            {
                status.Text = Loc.T("Could not read otpauth URI: {0}", ex.Message);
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
                status.Text = Loc.T("QR image failed: {0}", ex.Message);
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
                status.Text = Loc.T("Clipboard QR failed: {0}", ex.Message);
            }
        };
        row.Children.Add(importFile);
        row.Children.Add(importClipboard);
        var wrapper = new StackPanel { Spacing = 8 };
        wrapper.Children.Add(row);
        wrapper.Children.Add(status);
        return wrapper;
    }

    private Grid BuildPasswordRow(PasswordBox password, Action openGenerator)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(
            new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(password);
        var generate = new Button
        {
            Content = CreateIconLabel(Loc.T("Generate"), "\uE945"),
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        SetButtonAutomation(generate, Loc.T("Generate password"),
            Loc.T("Opens the password generator options"), "GeneratePasswordButton");
        generate.Click += (_, _) => openGenerator();
        Grid.SetColumn(generate, 1);
        row.Children.Add(generate);
        return row;
    }

    private static ToggleSwitch CreateGeneratorToggle(string header, bool isOn)
    {
        var toggle = new ToggleSwitch
        {
            Header = header,
            IsOn = isOn,
            OnContent = Loc.T("On"),
            OffContent = Loc.T("Off"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(toggle, header);
        return toggle;
    }
}
