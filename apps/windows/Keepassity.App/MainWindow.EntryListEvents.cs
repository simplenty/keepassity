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

    // -------------------------------------------------------------- detail

    private async void EntryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (EntryList.SelectedItem is not EntryRowPresenter item)
        {
            ClearDetail();
            return;
        }
        try
        {
            await ShowEntryAsync(item);
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, InfoBarSeverity.Error);
        }
    }

    private void EntryList_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        _draggedEntryGroupUuid = null;
        _draggedEntryTitle = null;
        _dragSameGroupHintShown = false;
        if (e.Items.Count == 0 || e.Items[0] is not EntryRowPresenter entry)
        {
            e.Cancel = true;
            return;
        }
        _draggedEntryGroupUuid = entry.GroupUuid;
        _draggedEntryTitle = entry.Title;
        e.Data.SetText(entry.Uuid);
        e.Data.RequestedOperation = DataPackageOperation.Move;
        e.Data.Properties.Title = entry.Title;
    }

    private void EntryList_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        _draggedEntryGroupUuid = null;
        _draggedEntryTitle = null;
        _dragSameGroupHintShown = false;
    }

    private void EntryList_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source)
        {
            return;
        }
        ListViewItem? container = FindAncestor<ListViewItem>(source);
        if (container?.DataContext is not EntryRowPresenter entry)
        {
            return;
        }
        EntryList.SelectedItem = entry;
        BuildEntryContextMenu(entry).ShowAt(container);
        e.Handled = true;
    }

    private MenuFlyout BuildEntryContextMenu(EntryRowPresenter entry)
    {
        var flyout = new MenuFlyout();
        void Add(string text, string glyph, Func<Task> action, bool danger = false)
        {
            var item = new MenuFlyoutItem
            {
                Text = text,
                Icon = new FontIcon { Glyph = glyph, FontSize = 12 },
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

        if (!string.IsNullOrWhiteSpace(entry.Username))
        {
            Add(Loc.T("Copy username"), "\uE8C8", () =>
            {
                CopyText(entry.Username, Loc.T("Username copied"));
                return Task.CompletedTask;
            });
        }
        Add(Loc.T("Copy password"), "\uE8C8", () => CopyEntryPasswordAsync(entry));
        if (!string.IsNullOrWhiteSpace(entry.Url))
        {
            Add(Loc.T("Copy website"), "\uE8C8", () =>
            {
                CopyText(entry.Url, Loc.T("Website copied"));
                return Task.CompletedTask;
            });
            Add(Loc.T("Open website"), "\uE8A7", () => OpenEntryUrlAsync(entry));
        }
        if (entry.HasTotp)
        {
            Add(Loc.T("Copy TOTP"), "\uE8C8", () => CopyEntryTotpAsync(entry));
        }
        flyout.Items.Add(new MenuFlyoutSeparator());
        Add(Loc.T("Edit entry"), "\uE70F", () => RunEntryActionAsync(entry, () =>
            EditEntryButton_Click(this, new RoutedEventArgs())));
        Add(Loc.T("Move entry"), "\uE8DE", () => RunEntryActionAsync(entry, () =>
            MoveEntryButton_Click(this, new RoutedEventArgs())));
        Add(Loc.T("Delete entry"), "\uE74D", () => RunEntryActionAsync(entry, () =>
            DeleteEntryButton_Click(this, new RoutedEventArgs())), danger: true);
        return flyout;
    }

    private async Task CopyEntryPasswordAsync(EntryRowPresenter entry)
    {
        EntryFullDto full = await _core.GetEntryAsync(entry.Uuid);
        CopyText(full.PasswordSecret, Loc.T("Password copied"));
    }

    private async Task CopyEntryTotpAsync(EntryRowPresenter entry)
    {
        TotpCodeDto? code = await _core.TotpCodeAsync(entry.Uuid);
        if (code is null)
        {
            ShowToast(Loc.T("No TOTP configured for this entry."), InfoBarSeverity.Warning);
            return;
        }
        CopyText(code.Code, Loc.T("One-time code copied"));
    }

    private async Task OpenEntryUrlAsync(EntryRowPresenter entry)
    {
        if (Uri.TryCreate(entry.Url, UriKind.Absolute, out Uri? uri))
        {
            await Launcher.LaunchUriAsync(uri);
        }
    }

    private async Task RunEntryActionAsync(EntryRowPresenter entry, Action action)
    {
        await ShowEntryAsync(entry);
        action();
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T match)
            {
                return match;
            }
            node = VisualTreeHelper.GetParent(node);
        }
        return null;
    }
}
