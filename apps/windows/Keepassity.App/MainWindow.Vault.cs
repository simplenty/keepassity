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
    // ------------------------------------------------------------ vault data

    private async Task ReloadVaultAsync(string? selectEntryUuid, bool preserveScroll = true)
    {
        List<GroupDto> groups = await _core.ListGroupsAsync();
        List<EntrySummaryDto> allEntries = await _core.ListEntriesAsync();

        // Capture the wheel position after the awaits, right before the list is
        // rebuilt: the core IPC calls can take long enough that a position
        // captured earlier would drag the user back to where they were before the
        // reload (a merge reopen lands about a second after a save, so this window
        // is exactly where the list used to jump back to the drag-time position).
        double entryScrollOffset = preserveScroll
            ? FindDescendant<ScrollViewer>(EntryList)?.VerticalOffset ?? 0
            : 0;

        _groupDtos.Clear();
        _selectableGroups.Clear();
        _groupNames.Clear();
        _recycleBinGroupUuid = null;
        _rootGroupUuid = groups.FirstOrDefault(group => group.ParentUuid is null)?.Uuid;
        foreach (GroupDto group in groups)
        {
            _groupDtos.Add(group);
            string name = string.IsNullOrWhiteSpace(group.Name) ? Loc.T("Vault") : group.Name;
            _groupNames[group.Uuid] = name;
            if (_recycleBinGroupUuid is null && IsRecycleBinGroup(name))
            {
                _recycleBinGroupUuid = group.Uuid;
            }
            if (group.Uuid != _rootGroupUuid && !string.IsNullOrWhiteSpace(group.Name))
            {
                _selectableGroups.Add(group);
            }
        }
        if (_selectableGroups.Count == 0 && _groupDtos.Count > 0)
        {
            _selectableGroups.AddRange(_groupDtos);
        }

        Groups.Clear();
        int activeEntryCount = allEntries.Count(entry =>
            _recycleBinGroupUuid is null || entry.GroupUuid != _recycleBinGroupUuid);
        foreach (GroupNavItem item in GroupNavigationProjection.Build(
                     _groupDtos.Select(group =>
                         new GroupNavigationInput(group.Uuid, group.Name)),
                     _rootGroupUuid,
                     Loc.T("All entries"),
                     activeEntryCount,
                     uuid => allEntries.Count(entry => entry.GroupUuid == uuid),
                     IsRecycleBinGroup,
                     IsTemplatesGroup))
        {
            Groups.Add(item);
        }
        PopulateNavigation(_selectedGroupUuid);

        string title = _selectedGroupUuid is null
            ? Loc.T("All entries")
            : _groupNames.GetValueOrDefault(_selectedGroupUuid, Loc.T("Entries"));
        List<EntrySummaryDto> visible = _selectedGroupUuid is null
            ? allEntries
                .Where(entry => _recycleBinGroupUuid is null ||
                                entry.GroupUuid != _recycleBinGroupUuid)
                .ToList()
            : allEntries.Where(entry => entry.GroupUuid == _selectedGroupUuid).ToList();
        string? previousSelection = (EntryList.SelectedItem as EntryRowPresenter)?.Uuid;
        bool listRebuilt = PopulateEntries(visible, title, selectEntryUuid ?? previousSelection);
        if (!listRebuilt && EntryList.SelectedItem is EntryRowPresenter stillSelected &&
            string.Equals(stillSelected.Uuid, previousSelection, StringComparison.Ordinal))
        {
            // Saving a password-only edit changes nothing the middle column shows,
            // so the list keeps its rows, no selection event fires and the detail
            // pane would keep the old entry (copy/reveal returned the old secret
            // until the user re-selected a row). A remote merge can do the same to
            // a selected entry. Refresh the detail explicitly, without replaying
            // the entry animation.
            await ShowEntryAsync(stillSelected, animate: false);
        }

        // Restoring the wheel position after a reload is what keeps a merge or a
        // metadata change from jumping the list back to the top. A zero offset is
        // restored too: a rebuild that selects a row can scroll the list away from
        // the top, and the position the user actually had must win.
        if (preserveScroll)
        {
            RestoreEntryScrollOffset(entryScrollOffset);
        }
    }

    private static T? FindDescendant<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root is null)
        {
            return null;
        }
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                return match;
            }
            T? nested = FindDescendant<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }
        return null;
    }

    private async Task LoadSelectedGroupAsync()
    {
        string? query = SearchBox.Text.Trim();
        if (query.Length > 0)
        {
            List<SearchMatchDto> matches = await _core.SearchAsync(query);
            IEnumerable<EntrySummaryDto> results = matches.Select(match => match.Entry);
            if (_recycleBinGroupUuid is not null)
            {
                bool viewingRecycleBin = _selectedGroupUuid == _recycleBinGroupUuid;
                results = viewingRecycleBin
                    ? results.Where(entry => entry.GroupUuid == _recycleBinGroupUuid)
                    : results.Where(entry => entry.GroupUuid != _recycleBinGroupUuid);
            }
            PopulateEntries(results, Loc.T("Search results"));
            return;
        }
        List<EntrySummaryDto> entries = await _core.ListEntriesAsync(_selectedGroupUuid);
        if (_selectedGroupUuid is null && _recycleBinGroupUuid is not null)
        {
            entries = entries
                .Where(entry => entry.GroupUuid != _recycleBinGroupUuid)
                .ToList();
        }
        string title = _selectedGroupUuid is null
            ? Loc.T("All entries")
            : _groupNames.GetValueOrDefault(_selectedGroupUuid, Loc.T("Entries"));
        PopulateEntries(entries, title);
    }

    private async void SearchBox_TextChanged(AutoSuggestBox sender,
        AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput || !_core.IsOpen)
        {
            return;
        }
        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        CancellationToken token = _searchCts.Token;
        try
        {
            await Task.Delay(220, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        try
        {
            await LoadSelectedGroupAsync();
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                ShowToast(ex.Message, InfoBarSeverity.Error);
            }
        }
    }

    private async void SyncStatusButton_Click(object sender, RoutedEventArgs e)
    {
        if (!IsSyncConfigured)
        {
            // The hint and the destination agree: WebDAV is configured in the
            // database's settings, so the settings page opens on that scope.
            ShowToast(Loc.T("Configure WebDAV in Database settings first."), InfoBarSeverity.Informational);
            await OpenSettingsAsync(SettingsScope.Database);
            return;
        }
        await SyncAsync();
    }

    private void NavView_ItemInvoked(NavigationView sender,
        NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer is not NavigationViewItem item ||
            item.Tag is not string tag)
        {
            return;
        }
        ClosePanels();
        switch (tag)
        {
            case "sync":
                SyncStatusButton_Click(this, new RoutedEventArgs());
                break;
            case "backups":
                _ = ShowBackupsAsync();
                break;
            case "settings":
                _ = OpenSettingsAsync();
                break;
            case "lock":
                LockButton_Click(this, new RoutedEventArgs());
                break;
        }
    }

}
