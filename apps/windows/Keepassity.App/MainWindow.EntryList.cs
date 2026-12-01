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

    private static ScrollViewer? FindEntryScrollViewer(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is ScrollViewer scrollViewer)
            {
                return scrollViewer;
            }
            ScrollViewer? nested = FindEntryScrollViewer(child);
            if (nested is not null)
            {
                return nested;
            }
        }
        return null;
    }

    private double CaptureEntryScrollOffset()
        => FindEntryScrollViewer(EntryList)?.VerticalOffset ?? 0;

    private void RestoreEntryScrollOffset(double offset)
    {
        void Apply()
        {
            ScrollViewer? scrollViewer = FindEntryScrollViewer(EntryList);
            if (scrollViewer is null)
            {
                return;
            }
            if (Math.Abs(scrollViewer.VerticalOffset - offset) > 0.5)
            {
                scrollViewer.ChangeView(null, offset, null, true);
            }
        }
        // Two deferred passes: the first runs after the rebuild, the second after
        // the ListView's own selection/layout work, which may scroll a selected
        // row into view and would otherwise win over a single restore.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            EntryList.UpdateLayout();
            Apply();
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Apply);
        });
    }

    /// <summary>
    /// Rebuilds the middle column only when its visible content actually changed.
    /// Merges and moves should not make the list jump back to the top, so an
    /// identical entry list keeps the existing rows (and their scroll offset);
    /// when a rebuild is needed the previous selection is kept and the caller
    /// restores the wheel position afterwards.
    /// </summary>
    /// <param name="selectUuid">Row to select after a rebuild (previous selection when null).</param>
    /// <returns><see langword="true"/> when the list was rebuilt.</returns>
    private bool PopulateEntries(IEnumerable<EntrySummaryDto> entries, string title, string? selectUuid = null)
    {
        List<EntryRowInput> rows = entries
            .Select(entry => new EntryRowInput(
                entry.Uuid,
                entry.GroupUuid,
                _groupNames.GetValueOrDefault(entry.GroupUuid, Loc.T("Vault")),
                entry.Title,
                entry.Username,
                entry.Url,
                entry.HasTotp,
                entry.ModifiedUnix))
            .ToList();
        List<EntryRowInput> visible =
            EntryListProjection.Visible(rows, _entrySort, _onlyTotp);

        string fingerprint = EntryListProjection.Fingerprint(visible, title);
        if (fingerprint == _lastEntryFingerprint && Entries.Count == visible.Count)
        {
            // Same rows in the same order: keep the items (and the scroll offset).
            CurrentGroupTitle.Text = title;
            UpdateEntryCountText();
            if (selectUuid is not null)
            {
                SelectEntryRow(selectUuid);
            }
            return false;
        }

        string? keepUuid = selectUuid ?? (EntryList.SelectedItem as EntryRowPresenter)?.Uuid;
        Entries.Clear();
        foreach (EntryRowInput row in visible)
        {
            Entries.Add(new EntryRowPresenter(row));
        }
        _lastEntryFingerprint = fingerprint;
        CurrentGroupTitle.Text = title;
        UpdateEntryCountText();
        EmptyListHint.Text = _onlyTotp
            ? Loc.T("No entries with TOTP in this view. Clear the filter to see all entries.")
            : Loc.T("Create the first entry with New.");
        if (keepUuid is not null)
        {
            SelectEntryRow(keepUuid);
        }
        if (!ReferenceEquals(EntryList.SelectedItem, null))
        {
            return true;
        }
        if (Entries.Count > 0)
        {
            EntryList.SelectedIndex = 0;
        }
        else
        {
            EntryList.SelectedIndex = -1;
            ClearDetail();
        }
        return true;
    }

    private void UpdateEntryCountText()
    {
        string count = Entries.Count == 1
            ? Loc.T("{0} entry", Entries.Count)
            : Loc.T("{0} entries", Entries.Count);
        EntryCountText.Text = count +
                              (_onlyTotp ? " · " + Loc.T("TOTP only") : string.Empty);
        EmptyListState.Visibility = Entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateEmptyListHint()
    {
        EmptyListHint.Text = _onlyTotp
            ? Loc.T("No entries with TOTP in this view. Clear the filter to see all entries.")
            : Loc.T("Create the first entry with New.");
    }

    private void SelectEntryRow(string uuid)
    {
        EntryRowPresenter? item = Entries.FirstOrDefault(entry => entry.Uuid == uuid);
        if (item is not null && !ReferenceEquals(EntryList.SelectedItem, item))
        {
            EntryList.SelectedItem = item;
        }
    }

    /// <summary>
    /// Applies a successful drag-move to the middle column in place instead of
    /// reloading the whole vault: the moved row either keeps its position (All
    /// entries / search view, group label updated) or is removed from the group
    /// view it just left. Neither path touches the scroll position.
    /// </summary>
    private void ApplyEntryMovedLocally(string entryUuid, string? sourceGroupUuid,
        string targetGroupUuid, string targetGroupName)
    {
        if (DropTargetResolver.IsSameGroupMove(sourceGroupUuid, targetGroupUuid))
        {
            // Nothing moved: removing the row would drop it from the group view
            // that still contains it (it is only put back by a later reload).
            return;
        }
        string targetName = _groupNames.GetValueOrDefault(targetGroupUuid, targetGroupName);
        EntryRowPresenter? item = Entries.FirstOrDefault(entry => entry.Uuid == entryUuid);
        if (item is not null)
        {
            bool searchActive = SearchBox.Text.Trim().Length > 0;
            if (_selectedGroupUuid is null || searchActive)
            {
                item.UpdateGroup(targetGroupUuid, targetName);
            }
            else if (sourceGroupUuid == _selectedGroupUuid)
            {
                int index = Entries.IndexOf(item);
                bool wasSelected = ReferenceEquals(EntryList.SelectedItem, item);
                Entries.Remove(item);
                if (wasSelected && Entries.Count > 0)
                {
                    EntryList.SelectedIndex = Math.Min(index, Entries.Count - 1);
                }
                else if (Entries.Count == 0)
                {
                    EntryList.SelectedIndex = -1;
                    ClearDetail();
                }
                UpdateEntryCountText();
            }
        }
        if (_currentFull is not null && _currentFull.Uuid == entryUuid)
        {
            _currentFull.GroupUuid = targetGroupUuid;
        }
        if (sourceGroupUuid != targetGroupUuid)
        {
            AdjustGroupCount(sourceGroupUuid, -1);
            AdjustGroupCount(targetGroupUuid, 1);
            PopulateNavigation(_selectedGroupUuid);
        }
        RefreshEntryListFingerprint(CurrentGroupTitle.Text);
    }

    /// <summary>
    /// Recomputes the "already rendered" identity after an in-place row update,
    /// so a following reload does not rebuild the whole list for the same rows.
    /// </summary>
    private void RefreshEntryListFingerprint(string title)
    {
        List<EntryRowInput> rows = Entries
            .Select(item => new EntryRowInput(
                item.Uuid,
                item.GroupUuid,
                item.GroupName,
                item.Title,
                item.Username,
                item.Url,
                item.HasTotp,
                0))
            .ToList();
        _lastEntryFingerprint = EntryListProjection.Fingerprint(rows, title);
    }

    private void AdjustGroupCount(string? groupUuid, int delta)
    {
        if (groupUuid is null || delta == 0)
        {
            return;
        }
        for (int index = 0; index < Groups.Count; index++)
        {
            GroupNavItem group = Groups[index];
            if (group.Uuid == groupUuid)
            {
                Groups[index] = new GroupNavItem(group.Uuid, group.Name,
                    Math.Max(0, group.CountValue + delta), group.Glyph);
                return;
            }
        }
    }

    private async void RefreshEntries()
    {
        try
        {
            await LoadSelectedGroupAsync();
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, InfoBarSeverity.Error);
        }
    }
}
