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

    private void PopulateNavigation(string? selectedUuid)
    {
        _suppressNav = true;
        NavView.MenuItems.Clear();
        NavigationViewItem? selectedItem = null;
        NavigationViewItem? first = null;
        foreach (GroupNavItem group in Groups)
        {
            var item = new NavigationViewItem
            {
                Content = group.Name,
                Tag = group.Uuid ?? "all",
                Icon = new FontIcon { Glyph = group.Glyph },
                ContextFlyout = BuildGroupContextMenu(group),
            };
            // Real groups and the virtual "All entries" row are drop targets.
            // Dropping on "All entries" moves the entry to the vault root group,
            // i.e. back out of the folder to the top level.
            if (group.Uuid is not null || !string.IsNullOrEmpty(_rootGroupUuid))
            {
                item.AllowDrop = true;
                item.DragOver += GroupNavItem_DragOver;
                item.DragLeave += GroupNavItem_DragLeave;
                item.Drop += GroupNavItem_Drop;
            }
            if (group.CountValue > 0 &&
                !IsRecycleBinGroup(group.Name) &&
                !IsTemplatesGroup(group.Name))
            {
                item.InfoBadge = new InfoBadge { Value = group.CountValue };
            }
            NavView.MenuItems.Add(item);
            first ??= item;
            if ((selectedUuid is null && group.Uuid is null) ||
                (selectedUuid is not null && group.Uuid == selectedUuid))
            {
                selectedItem = item;
            }
        }
        NavView.SelectedItem = selectedItem ?? first;
        _suppressNav = false;
    }

    private void SelectNavItem(NavigationViewItem? item)
    {
        bool previousSuppress = _suppressNav;
        _suppressNav = true;
        NavView.SelectedItem = item;
        _suppressNav = previousSuppress;
    }

    private void SetSettingsHighlight(bool highlighted)
    {
        if (!highlighted)
        {
            SettingsNavItem.ClearValue(Control.BackgroundProperty);
            return;
        }
        // Theme resources must be looked up through the theme dictionary: asking
        // Application.Current.Resources directly always yields the light variant.
        string theme = SettingsNavItem.ActualTheme == ElementTheme.Light ? "Light" : "Dark";
        if (Application.Current.Resources.ThemeDictionaries.TryGetValue(theme,
                out object? dictionary) &&
            dictionary is ResourceDictionary themeDictionary &&
            themeDictionary.TryGetValue("SubtleFillColorSecondaryBrush",
                out object? brush) &&
            brush is Brush fill)
        {
            SettingsNavItem.Background = fill;
        }
    }

    private void RestoreGroupNavSelection()
    {
        string tag = _selectedGroupUuid ?? "all";
        NavigationViewItem? item = NavView.MenuItems
            .OfType<NavigationViewItem>()
            .FirstOrDefault(candidate => (candidate.Tag as string) == tag);
        item ??= NavView.MenuItems.OfType<NavigationViewItem>().FirstOrDefault();
        if (item is not null)
        {
            SelectNavItem(item);
        }
    }

    private static bool IsRecycleBinGroup(string name)
    {
        string value = name.Trim();
        return value.Equals("回收站", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("Recycle Bin", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("RecycleBin", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTemplatesGroup(string name)
    {
        string value = name.Trim();
        return value.Equals("模板", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("Templates", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("Template", StringComparison.OrdinalIgnoreCase);
    }

    private MenuFlyout BuildGroupContextMenu(GroupNavItem group)
    {
        var flyout = new MenuFlyout();
        void Add(string text, string glyph, Func<Task> action,
            bool enabled = true, bool danger = false)
        {
            var item = new MenuFlyoutItem
            {
                Text = text,
                Icon = new FontIcon { Glyph = glyph, FontSize = 12 },
                IsEnabled = enabled,
            };
            if (danger)
            {
                item.Foreground =
                    (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
            }
            item.Click += async (_, _) =>
            {
                try
                {
                    await action();
                }
                catch (Exception ex)
                {
                    ShowToast(ex.Message, InfoBarSeverity.Error);
                }
            };
            flyout.Items.Add(item);
        }

        Add(Loc.T("New group…"), "\uE710", CreateGroupPromptAsync,
            enabled: !string.IsNullOrEmpty(_rootGroupUuid));
        if (group.Uuid is null)
        {
            Add(Loc.T("New entry"), "\uE710", () =>
            {
                NewEntryButton_Click(this, new RoutedEventArgs());
                return Task.CompletedTask;
            });
            return flyout;
        }

        bool recycleBin = IsRecycleBinGroup(group.Name);
        if (!recycleBin)
        {
            Add(Loc.T("New entry here"), "\uE710",
                () => NewEntryInGroupAsync(group.Uuid!));
        }
        if (recycleBin)
        {
            return flyout;
        }

        flyout.Items.Add(new MenuFlyoutSeparator());
        Add(Loc.T("Rename group…"), "\uE70F", () => RenameGroupPromptAsync(group));
        Add(Loc.T("Delete group"), "\uE74D", () => DeleteGroupAsync(group), danger: true);
        return flyout;
    }

    private async Task CreateGroupPromptAsync()
    {
        if (string.IsNullOrEmpty(_rootGroupUuid))
        {
            return;
        }
        string? name = await PromptForNameAsync(Loc.T("New group"), Loc.T("Group name"), string.Empty);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }
        string uuid = await _core.CreateGroupAsync(_rootGroupUuid, name);
        bool saved = await SaveAsync();
        _selectedGroupUuid = uuid;
        await ReloadVaultAsync(null, preserveScroll: false);
        if (saved)
        {
            ShowToast(Loc.T("Group \"{0}\" created", name), InfoBarSeverity.Success);
        }
    }

    private async Task RenameGroupPromptAsync(GroupNavItem group)
    {
        if (group.Uuid is null)
        {
            return;
        }
        string? name = await PromptForNameAsync(Loc.T("Rename group"), Loc.T("Group name"), group.Name);
        if (string.IsNullOrWhiteSpace(name) ||
            string.Equals(name, group.Name, StringComparison.Ordinal))
        {
            return;
        }
        await _core.RenameGroupAsync(group.Uuid, name);
        bool saved = await SaveAsync();
        await ReloadVaultAsync(_selectedGroupUuid);
        if (saved)
        {
            ShowToast(Loc.T("Group renamed"), InfoBarSeverity.Success);
        }
    }

    private async Task DeleteGroupAsync(GroupNavItem group)
    {
        if (group.Uuid is null)
        {
            return;
        }
        bool hasEntries = group.CountValue > 0;
        var dialog = new ContentDialog
        {
            Title = hasEntries
                ? Loc.T("Delete group and contents?")
                : Loc.T("Delete group?"),
            Content = hasEntries
                ? Loc.T("\"{0}\" and everything inside it will be moved to the " +
                        "Recycle Bin when it is enabled, otherwise deleted " +
                        "permanently. This cannot be undone.", group.Name)
                : Loc.T("The empty group \"{0}\" will be removed.", group.Name),
            PrimaryButtonText = Loc.T("Delete"),
            CloseButtonText = Loc.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Root.XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }
        bool recycled = await _core.DeleteGroupAsync(group.Uuid);
        if (_selectedGroupUuid == group.Uuid)
        {
            _selectedGroupUuid = null;
        }
        bool saved = await SaveAsync();
        await ReloadVaultAsync(null, preserveScroll: false);
        if (saved)
        {
            ShowToast(recycled
                    ? Loc.T("Group moved to the Recycle Bin")
                    : Loc.T("Group deleted"),
                InfoBarSeverity.Success);
        }
    }

    private async Task<string?> PromptForNameAsync(string title, string label,
        string initial)
    {
        var box = new TextBox
        {
            Header = label,
            Text = initial,
        };
        var dialog = new ContentDialog
        {
            Title = title,
            Content = box,
            PrimaryButtonText = initial.Length == 0 ? Loc.T("Create") : Loc.T("Rename"),
            CloseButtonText = Loc.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Root.XamlRoot,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary
            ? box.Text.Trim()
            : null;
    }

    private async Task NewEntryInGroupAsync(string groupUuid)
    {
        _selectedGroupUuid = groupUuid;
        NavigationViewItem? item = NavView.MenuItems
            .OfType<NavigationViewItem>()
            .FirstOrDefault(candidate => (candidate.Tag as string) == groupUuid);
        if (item is not null)
        {
            NavView.SelectedItem = item;
        }
        NewEntryButton_Click(this, new RoutedEventArgs());
        await Task.CompletedTask;
    }

    /// <summary>
    /// Resolves a navigation drop target to the group an entry would move into.
    /// Real group rows use their own uuid; the virtual "All entries" row maps to
    /// the vault root group, which is how an entry leaves a folder again.
    /// Returns null when the row cannot take drops.
    /// </summary>
    private string? ResolveDropTargetGroupUuid(NavigationViewItem item)
        => DropTargetResolver.ResolveGroupUuid(item.Tag as string, _rootGroupUuid);

    private static bool IsTopLevelDropTarget(NavigationViewItem item)
        => DropTargetResolver.IsTopLevelTarget(item.Tag as string);
}
