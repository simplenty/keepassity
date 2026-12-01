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
    // ---------------------------------------------------------------- CRUD

    private async void NewEntryButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_core.IsOpen)
        {
            return;
        }
        var groupChoice = new ComboBox
        {
            Header = Loc.T("Group"),
            ItemsSource = _selectableGroups,
            DisplayMemberPath = "Name",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        groupChoice.SelectedItem = _selectableGroups.FirstOrDefault(group =>
            group.Uuid == (_selectedGroupUuid ?? _selectableGroups.FirstOrDefault()?.Uuid));

        var title = new TextBox { Header = Loc.T("Title"), PlaceholderText = Loc.T("Entry name") };
        var username = new TextBox { Header = Loc.T("Username"), PlaceholderText = "name@example.com" };
        var password = new PasswordBox { Header = Loc.T("Password"), PasswordRevealMode = PasswordRevealMode.Peek };
        var url = new TextBox { Header = Loc.T("Website"), PlaceholderText = "https://" };
        var notes = new TextBox
        {
            Header = Loc.T("Notes"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 84,
        };
        UIElement? formSlot = null;
        var content = new StackPanel { Spacing = 14 };
        content.Children.Add(groupChoice);
        content.Children.Add(title);
        content.Children.Add(username);
        content.Children.Add(BuildPasswordRow(password, () =>
        {
            if (formSlot is not null)
            {
                ShowPasswordGeneratorPage(password, formSlot, Loc.T("New entry"));
            }
        }));
        content.Children.Add(url);
        content.Children.Add(notes);
        UIElement form = CreateFormSection(Loc.T("Details"), content);
        formSlot = form;
        if (await ShowDetailPanelAsync(Loc.T("New entry"), form, Loc.T("Create"),
                primaryGlyph: "\uE710") !=
                RightPanelResult.Primary ||
            groupChoice.SelectedItem is not GroupDto group)
        {
            return;
        }
        try
        {
            var editor = EntryEditorViewModel.New(group.Uuid);
            editor.Title = title.Text;
            editor.Username = username.Text;
            editor.Password = password.Password;
            editor.Url = url.Text;
            editor.Notes = notes.Text;
            string uuid = await _core.CreateEntryAsync(editor.GroupUuid!,
                editor.CreateTitle(Loc.T("Untitled entry")),
                editor.NormalizedUsername(), editor.Password, editor.NormalizedUrl(),
                editor.Notes);
            bool saved = await SaveAsync();
            await ReloadVaultAsync(uuid, preserveScroll: false);
            if (saved)
            {
                ShowToast(Loc.T("Entry created and saved"), InfoBarSeverity.Success);
            }
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, InfoBarSeverity.Error);
        }
    }

    private async void EditEntryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentFull is null)
        {
            return;
        }
        EntryEditorViewModel editor = EntryEditorViewModel.FromEntry(
            _currentFull.Uuid,
            _currentFull.Title,
            _currentFull.Username,
            _currentFull.PasswordSecret,
            _currentFull.Url,
            _currentFull.Tags,
            _currentFull.Notes,
            _currentFull.Totp?.SecretBase32,
            _currentFull.Totp?.Algorithm,
            _currentFull.Totp?.Digits,
            _currentFull.Totp?.Period);
        var title = new TextBox { Header = Loc.T("Title"), Text = _currentFull.Title };
        var username = new TextBox { Header = Loc.T("Username"), Text = _currentFull.Username };
        var password = new PasswordBox
        {
            Header = Loc.T("Password"),
            Password = _currentFull.PasswordSecret,
            PasswordRevealMode = PasswordRevealMode.Peek,
        };
        var url = new TextBox { Header = Loc.T("Website"), Text = _currentFull.Url };
        var tags = new TextBox
        {
            Header = Loc.T("Tags (comma-separated)"),
            Text = string.Join(", ", _currentFull.Tags),
        };
        var notes = new TextBox
        {
            Header = Loc.T("Notes"),
            Text = _currentFull.Notes,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 84,
        };
        TotpConfigDto? existingTotp = _currentFull.Totp;
        var totpSecret = new TextBox
        {
            Header = Loc.T("Base32 secret"),
            Text = existingTotp?.SecretBase32 ?? string.Empty,
            PlaceholderText = "JBSWY3DPEHPK3PXP",
            FontFamily = new FontFamily("Consolas"),
        };
        var totpAlgorithm = new ComboBox
        {
            Header = Loc.T("Algorithm"),
            ItemsSource = new[] { "SHA1", "SHA256", "SHA512" },
            SelectedItem = existingTotp?.Algorithm ?? "SHA1",
        };
        var totpDigits = new ComboBox
        {
            Header = Loc.T("Digits"),
            ItemsSource = new[] { "6", "8" },
            SelectedItem = (existingTotp?.Digits ?? 6).ToString(),
        };
        var totpPeriod = new NumberBox
        {
            Header = Loc.T("Period (seconds)"),
            Value = existingTotp?.Period ?? 30,
            Minimum = 1,
            Maximum = 300,
        };
        var totpHint = new TextBlock
        {
            Text = existingTotp is null
                ? Loc.T("No TOTP yet. Paste or import a Base32 secret to add one.")
                : Loc.T("Leave the secret empty and save to remove TOTP."),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };
        var totpStatus = new TextBlock
        {
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };
        var totpFields = new StackPanel { Spacing = 12 };
        totpFields.Children.Add(totpHint);
        totpFields.Children.Add(BuildTotpImportRow(
            totpSecret, totpAlgorithm, totpDigits, totpPeriod, totpStatus));
        totpFields.Children.Add(totpSecret);
        totpFields.Children.Add(totpAlgorithm);
        totpFields.Children.Add(totpDigits);
        totpFields.Children.Add(totpPeriod);

        var form = new StackPanel { Spacing = 20 };
        var content = new StackPanel { Spacing = 14 };
        content.Children.Add(title);
        content.Children.Add(username);
        content.Children.Add(BuildPasswordRow(password,
            () => ShowPasswordGeneratorPage(password, form, Loc.T("Edit entry"))));
        content.Children.Add(url);
        content.Children.Add(tags);
        content.Children.Add(notes);
        form.Children.Add(CreateFormSection(Loc.T("Details"), content));
        form.Children.Add(CreateFormSection(Loc.T("One-time password"), totpFields));
        if (await ShowDetailPanelAsync(Loc.T("Edit entry"), form, Loc.T("Save")) !=
            RightPanelResult.Primary)
        {
            return;
        }
        try
        {
            editor.Title = title.Text;
            editor.Username = username.Text;
            editor.Password = password.Password;
            editor.Url = url.Text;
            editor.TagsText = tags.Text;
            editor.Notes = notes.Text;
            editor.TotpSecret = totpSecret.Text;
            editor.TotpAlgorithm = totpAlgorithm.SelectedItem as string ?? "SHA1";
            editor.TotpDigits = totpDigits.SelectedItem as string ?? "6";
            editor.TotpPeriod = (int)Math.Clamp(totpPeriod.Value, 1, 300);

            List<string> tagList = editor.TagList();
            string uuid = editor.Uuid!;
            await _core.UpdateEntryAsync(uuid, editor.UpdateTitle(),
                editor.NormalizedUsername(), editor.Password, editor.NormalizedUrl(),
                editor.Notes, tagList);
            if (editor.ShouldDeleteTotp)
            {
                await _core.TotpDeleteAsync(uuid);
            }
            else if (editor.BuildTotp() is { } totp)
            {
                await _core.TotpSetAsync(uuid, new TotpConfigDto
                {
                    SecretBase32 = totp.SecretBase32,
                    Algorithm = totp.Algorithm,
                    Digits = totp.Digits,
                    Period = totp.Period,
                    Encoder = "totp",
                });
            }
            bool saved = await SaveAsync();
            await ReloadVaultAsync(uuid);
            if (saved)
            {
                ShowToast(Loc.T("Entry updated and saved"), InfoBarSeverity.Success);
            }
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, InfoBarSeverity.Error);
        }
    }

    private async void MoveEntryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentFull is null || _selectableGroups.Count == 0)
        {
            return;
        }
        // Offer the vault root as "Top level (no folder)" so an entry that was
        // moved into a folder can always be moved back out without dragging.
        var moveTargets = new List<GroupDto>(_selectableGroups);
        if (!string.IsNullOrEmpty(_rootGroupUuid) &&
            moveTargets.All(group => group.Uuid != _rootGroupUuid))
        {
            moveTargets.Insert(0, new GroupDto
            {
                Uuid = _rootGroupUuid!,
                Name = Loc.T("Top level (no folder)"),
            });
        }
        var choices = new ComboBox
        {
            Header = Loc.T("Move to"),
            ItemsSource = moveTargets,
            DisplayMemberPath = "Name",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        choices.SelectedItem = moveTargets.FirstOrDefault(group =>
            group.Uuid == _currentFull.GroupUuid) ?? moveTargets[0];
        if (await ShowDetailPanelAsync(Loc.T("Move entry"), choices, Loc.T("Move"),
                primaryGlyph: "\uE8DE") !=
                RightPanelResult.Primary ||
            choices.SelectedItem is not GroupDto target ||
            _currentFull is null)
        {
            return;
        }
        string uuid = _currentFull.Uuid;
        bool toTopLevel = !string.IsNullOrEmpty(_rootGroupUuid) &&
            target.Uuid == _rootGroupUuid;
        string targetLabel = toTopLevel ? Loc.T("the top level") : target.Name;
        if (target.Uuid == _currentFull.GroupUuid)
        {
            ShowToast(toTopLevel
                    ? Loc.T("\"{0}\" is already at the top level — nothing to move.",
                        _currentFull.Title)
                    : Loc.T("\"{0}\" is already in {1} — nothing to move.",
                        _currentFull.Title, target.Name),
                InfoBarSeverity.Informational);
            return;
        }
        try
        {
            await _core.MoveEntryAsync(uuid, target.Uuid);
            bool saved = await SaveAsync();
            _selectedGroupUuid = toTopLevel ? null : target.Uuid;
            await ReloadVaultAsync(uuid);
            if (saved)
            {
                ShowToast(Loc.T("Moved to {0}", targetLabel), InfoBarSeverity.Success);
            }
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, InfoBarSeverity.Error);
        }
    }

    private async void DeleteEntryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentFull is null)
        {
            return;
        }
        string title = _currentFull.Title;
        string uuid = _currentFull.Uuid;
        var dialog = new ContentDialog
        {
            Title = Loc.T("Delete entry?"),
            Content = Loc.T("\"{0}\" will be moved to the recycle bin.", title),
            PrimaryButtonText = Loc.T("Delete"),
            CloseButtonText = Loc.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Root.XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }
        try
        {
            await _core.DeleteEntryAsync(uuid);
            bool saved = await SaveAsync();
            await ReloadVaultAsync(null);
            if (saved)
            {
                ShowToast(Loc.T("Entry moved to the recycle bin"), InfoBarSeverity.Informational);
            }
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, InfoBarSeverity.Error);
        }
    }
}
