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

    private void ListOptionsButton_Click(object sender, RoutedEventArgs e)
    {
        var flyout = new MenuFlyout();
        void AddSort(string label, EntrySort value)
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = label,
                GroupName = "entry-sort",
                IsChecked = _entrySort == value,
            };
            item.Click += (_, _) =>
            {
                _entrySort = value;
                RefreshEntries();
            };
            flyout.Items.Add(item);
        }
        AddSort(Loc.T("Sort by title"), EntrySort.Title);
        AddSort(Loc.T("Sort by recently modified"), EntrySort.Modified);
        AddSort(Loc.T("Sort by group"), EntrySort.Group);
        flyout.Items.Add(new MenuFlyoutSeparator());
        var totpOnly = new ToggleMenuFlyoutItem
        {
            Text = Loc.T("Only entries with TOTP"),
            IsChecked = _onlyTotp,
        };
        totpOnly.Click += (_, _) =>
        {
            _onlyTotp = totpOnly.IsChecked;
            RefreshEntries();
        };
        flyout.Items.Add(totpOnly);
        flyout.Placement = FlyoutPlacementMode.Bottom;
        flyout.ShowAt(ListOptionsButton);
    }

    private async void NavView_SelectionChanged(NavigationView sender,
        NavigationViewSelectionChangedEventArgs args)
    {
        if (_suppressNav ||
            args.SelectedItemContainer is not NavigationViewItem item ||
            item.Tag is not string tag)
        {
            return;
        }
        // Footer actions are invoked explicitly, never treated as groups.
        if (tag is "settings" or "sync" or "backups" or "lock")
        {
            return;
        }
        ClosePanels();
        _selectedGroupUuid = tag == "all" ? null : tag;
        try
        {
            await LoadSelectedGroupAsync();
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, InfoBarSeverity.Error);
        }
    }

    private void HamburgerButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleNavigationPane();
    }

    // The built-in NavigationView pane transition only slides the content with a
    // render transform: the SplitView puts the content at its final width on the
    // first frame, so the workspace columns jump while the pane still looks
    // animated. Resizing the pane length in layout instead makes the SplitView
    // re-measure on every frame, so the entry list and detail pane follow the
    // pane width.
    private const int PaneOpenMilliseconds = 200;
    private const int PaneCloseMilliseconds = 180;

    /// <summary>
    /// Opens or closes the navigation pane, resizing it in layout so the
    /// workspace columns follow the pane continuously.
    /// </summary>
    private void ToggleNavigationPane()
    {
        _paneOpen = !_paneOpen;
        if (!_uiSettings.AnimationsEnabled)
        {
            // Respect the system "show animations" preference and use the plain
            // pane toggle instead.
            StopPaneAnimation();
            NavView.OpenPaneLength = GetPaneOpenLength();
            NavView.IsPaneOpen = _paneOpen;
            return;
        }

        bool opening = _paneOpen;
        double compactLength = Math.Max(0, NavView.CompactPaneLength);
        double openLength = GetPaneOpenLength();

        if (opening && !NavView.IsPaneOpen)
        {
            // The pane is fully closed (icon rail). Open it while its length
            // still equals the rail width, so the SplitView's own transition has
            // nothing to move; the width animation below provides the motion.
            NavView.OpenPaneLength = compactLength;
            NavView.IsPaneOpen = true;
        }

        double from = Math.Min(NavView.OpenPaneLength, NavView.ActualWidth);
        if (from <= 0)
        {
            from = compactLength;
        }
        double to = opening ? openLength : compactLength;
        StartPaneAnimation(from, to,
            opening ? PaneOpenMilliseconds : PaneCloseMilliseconds);
    }

    private double GetPaneOpenLength()
    {
        if (_paneOpenLength <= 0)
        {
            // OpenPaneLength is overwritten while the pane is animated, so keep
            // the configured length to reopen to.
            _paneOpenLength = NavView.OpenPaneLength > 0 ? NavView.OpenPaneLength : 232;
        }
        return _paneOpenLength;
    }

    private void StartPaneAnimation(double from, double to, int milliseconds)
    {
        if (Math.Abs(to - from) < 0.5)
        {
            CompletePaneAnimation(to);
            return;
        }

        _paneAnimationFrom = from;
        _paneAnimationTo = to;
        _paneAnimationMilliseconds = Math.Max(1, milliseconds);
        _paneAnimationStartedAt = null;
        _paneAnimating = true;
        if (!_paneAnimationFrameHooked)
        {
            CompositionTarget.Rendering += OnPaneAnimationFrame;
            _paneAnimationFrameHooked = true;
        }
    }

    private void OnPaneAnimationFrame(object? sender, object args)
    {
        if (!_paneAnimating)
        {
            return;
        }

        TimeSpan now = (args as RenderingEventArgs)?.RenderingTime ?? TimeSpan.Zero;
        _paneAnimationStartedAt ??= now;
        double progress = Math.Clamp(
            (now - _paneAnimationStartedAt.Value).TotalMilliseconds /
                _paneAnimationMilliseconds,
            0,
            1);
        // Ease out so the pane settles instead of stopping abruptly, matching the
        // shape of the built-in pane transition.
        double eased = 1 - Math.Pow(1 - progress, 3);
        NavView.OpenPaneLength = _paneAnimationFrom +
            (_paneAnimationTo - _paneAnimationFrom) * eased;
        if (progress >= 1)
        {
            CompletePaneAnimation(_paneAnimationTo);
        }
    }

    private void CompletePaneAnimation(double width)
    {
        NavView.OpenPaneLength = width;
        if (!_paneOpen)
        {
            // The pane is already at the compact rail width, so closing it here
            // does not change the layout and cannot jump.
            NavView.IsPaneOpen = false;
        }
        StopPaneAnimation();
    }

    private void StopPaneAnimation()
    {
        _paneAnimating = false;
        _paneAnimationStartedAt = null;
        if (_paneAnimationFrameHooked)
        {
            CompositionTarget.Rendering -= OnPaneAnimationFrame;
            _paneAnimationFrameHooked = false;
        }
    }

    private void TitleBarButton_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // Buttons in the title bar must never fall through to the caption's
        // double-click maximize/restore behavior.
        e.Handled = true;
    }
}
