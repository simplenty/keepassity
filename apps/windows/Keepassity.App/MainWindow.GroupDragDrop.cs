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

    private void GroupNavItem_DragOver(object sender, DragEventArgs e)
    {
        if (sender is not NavigationViewItem item ||
            !e.DataView.Contains(StandardDataFormats.Text))
        {
            return;
        }
        string? targetGroupUuid = ResolveDropTargetGroupUuid(item);
        if (string.IsNullOrEmpty(targetGroupUuid))
        {
            return;
        }
        bool topLevel = IsTopLevelDropTarget(item);
        if (DropTargetResolver.IsSameGroupMove(_draggedEntryGroupUuid, targetGroupUuid))
        {
            // The row already lives in this group (or at the top level). Refuse
            // the drop here: the move path removes the row from the current group
            // view and, since the group does not change, never puts it back - the
            // row would be ejected for nothing. A hint explains the refusal.
            ClearGroupDragHighlight(item);
            e.AcceptedOperation = DataPackageOperation.None;
            e.DragUIOverride.Caption = topLevel
                ? Loc.T("Already at the top level")
                : Loc.T("Already in {0}", item.Content ?? string.Empty);
            e.DragUIOverride.IsCaptionVisible = true;
            e.DragUIOverride.IsGlyphVisible = false;
            if (!_dragSameGroupHintShown)
            {
                _dragSameGroupHintShown = true;
                string draggedTitle = _draggedEntryTitle ?? Loc.T("The entry");
                ShowToast(topLevel
                        ? Loc.T("\"{0}\" is already at the top level — nothing to move.",
                            draggedTitle)
                        : Loc.T("\"{0}\" is already in {1} — nothing to move.",
                            draggedTitle, item.Content ?? string.Empty),
                    InfoBarSeverity.Informational);
            }
            e.Handled = true;
            return;
        }
        item.Background =
            (Brush)Application.Current.Resources["AccentFillColorSecondaryBrush"];
        item.BorderBrush =
            (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        item.BorderThickness = new Thickness(1);
        e.AcceptedOperation = DataPackageOperation.Move;
        e.DragUIOverride.Caption = topLevel
            ? Loc.T("Move to the top level")
            : Loc.T("Move to {0}", item.Content ?? string.Empty);
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.IsGlyphVisible = false;
        e.Handled = true;
    }

    private void GroupNavItem_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is NavigationViewItem item)
        {
            ClearGroupDragHighlight(item);
        }
    }

    private static void ClearGroupDragHighlight(NavigationViewItem item)
    {
        item.ClearValue(Control.BackgroundProperty);
        item.ClearValue(Control.BorderBrushProperty);
        item.ClearValue(Control.BorderThicknessProperty);
    }

    private async void GroupNavItem_Drop(object sender, DragEventArgs e)
    {
        if (sender is not NavigationViewItem item ||
            !e.DataView.Contains(StandardDataFormats.Text))
        {
            return;
        }
        string? targetGroupUuid = ResolveDropTargetGroupUuid(item);
        if (string.IsNullOrEmpty(targetGroupUuid))
        {
            return;
        }
        bool topLevel = IsTopLevelDropTarget(item);
        string targetLabel = topLevel
            ? Loc.T("the top level")
            : item.Content as string ?? Loc.T("the group");
        e.Handled = true;
        ClearGroupDragHighlight(item);
        string entryUuid = (await e.DataView.GetTextAsync()).Trim();
        if (entryUuid.Length == 0)
        {
            return;
        }
        EntryRowPresenter? movedItem = Entries.FirstOrDefault(entry => entry.Uuid == entryUuid);
        string? sourceGroupUuid = movedItem?.GroupUuid;
        if (DropTargetResolver.IsSameGroupMove(sourceGroupUuid, targetGroupUuid))
        {
            // Defensive: DragOver already refuses this drop, but a stale or
            // programmatic drop must not turn into a pointless save + ejection.
            string movedTitle = movedItem?.Title ?? Loc.T("The entry");
            ShowToast(topLevel
                    ? Loc.T("\"{0}\" is already at the top level — nothing to move.",
                        movedTitle)
                    : Loc.T("\"{0}\" is already in {1} — nothing to move.",
                        movedTitle, targetLabel),
                InfoBarSeverity.Informational);
            return;
        }
        try
        {
            await _core.MoveEntryAsync(entryUuid, targetGroupUuid);
            if (!await SaveAsync())
            {
                return;
            }
            // Capture the wheel position right before the list changes. The move
            // and the save (including its sync/merge tail) take long enough that
            // a position captured before them is stale: restoring it afterwards
            // drags the user back to where they were when they dropped.
            double scrollOffset = CaptureEntryScrollOffset();
            // Update only the affected row(s); a full reload would reset the
            // scroll position for a move that usually does not change the view.
            ApplyEntryMovedLocally(entryUuid, sourceGroupUuid, targetGroupUuid,
                item.Content as string ??
                _groupNames.GetValueOrDefault(targetGroupUuid, Loc.T("the group")));
            RestoreEntryScrollOffset(scrollOffset);
            ShowToast(Loc.T("Moved to {0}", targetLabel), InfoBarSeverity.Success);
            // Test-only: reproduce the delayed WebDAV merge reopen that lands a
            // moment after a move, to check that it does not steal the scroll.
            if (int.TryParse(TestHooks.EnvironmentValue("KEEPASSITY_RELOAD_AFTER_DRAG_MS"),
                    out int reloadDelayMs) && reloadDelayMs > 0)
            {
                _ = Task.Delay(reloadDelayMs).ContinueWith(_ => DispatcherQueue.TryEnqueue(
                    () => _ = ReopenFromLocalAsync()));
            }
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, InfoBarSeverity.Error);
        }
    }
}
