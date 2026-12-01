// SPDX-License-Identifier: GPL-3.0-or-later
using H.NotifyIcon;
using H.NotifyIcon.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;
using Windows.UI;
using WinRT.Interop;

namespace Keepassity.App;

public sealed partial class TrayIcon : IDisposable
{

    /// <summary>
    /// Test hook: opens the context menu at a physical screen position so an
    /// automated capture can inspect the rendered menu without pointer input.
    /// </summary>
    public void ShowMenuAt(int x, int y)
    {
        if (_disposed)
        {
            return;
        }
        ShowMenu(x, y, 0, 0);
    }

    /// <summary>
    /// Test hook: opens the context menu anchored to the notification icon (the
    /// same path a real right-click uses) instead of at explicit coordinates.
    /// </summary>
    public void ShowMenuAtIconForTest()
    {
        if (_disposed)
        {
            return;
        }
        OpenMenuAtIcon();
    }

    private void OpenMenuAtIcon()
    {
        if (_disposed)
        {
            return;
        }
        if (TryGetIconRect(out int x, out int y, out int width, out int height))
        {
            ShowMenu(x, y, width, height);
            return;
        }
        if (GetCursorPos(out NativePoint point))
        {
            ShowMenu(point.X, point.Y, 0, 0);
        }
    }

    private bool TryGetIconRect(out int x, out int y, out int width, out int height)
    {
        x = y = width = height = 0;
        try
        {
            H.NotifyIcon.Core.TrayIcon tray = _icon.TrayIcon;
            if (tray is null)
            {
                return false;
            }
            NotifyIconIdentifier identifier = new()
            {
                Size = (uint)Marshal.SizeOf<NotifyIconIdentifier>(),
                Window = (IntPtr)tray.WindowHandle,
                Id = 0,
                Guid = tray.Id,
            };
            int hresult = Shell_NotifyIconGetRect(ref identifier, out NativeRect rect);
            if (hresult < 0 || rect.Right <= rect.Left || rect.Bottom <= rect.Top)
            {
                return false;
            }
            x = rect.Left;
            y = rect.Top;
            width = rect.Right - rect.Left;
            height = rect.Bottom - rect.Top;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void ShowMenu(int x, int y, int iconWidth, int iconHeight)
    {
        if (_menu.IsOpen)
        {
            CloseMenu();
            return;
        }
        EnsureAnchorWindow();
        if (_anchorWindow is null || _anchor is null)
        {
            return;
        }
        try
        {
            _previousForeground = GetForegroundWindow();
            _actionInvoked = false;
            _iconWidth = iconWidth;
            _iconHeight = iconHeight;
            _anchorX = x;
            _anchorY = y;
            _anchorWindow.AppWindow.MoveAndResize(
                new Windows.Graphics.RectInt32(x, y, 1, 1));
            if (!_anchorLoaded || _anchor.XamlRoot is null)
            {
                _anchor.Loaded -= OnAnchorLoaded;
                _anchor.Loaded += OnAnchorLoaded;
                _anchorWindow.AppWindow.Show();
                return;
            }
            PresentMenu();
        }
        catch (Exception ex)
        {
            AppLog.Error("tray menu failed to open", ex);
        }
    }

    private void OnAnchorLoaded(object sender, RoutedEventArgs e)
    {
        _anchor!.Loaded -= OnAnchorLoaded;
        _anchorLoaded = true;
        PresentMenu();
    }

    private void PresentMenu()
    {
        if (_disposed || _anchorWindow is null || _anchor is null || _menu.IsOpen)
        {
            return;
        }
        nint handle = WindowNative.GetWindowHandle(_anchorWindow);
        double scale = _anchor.XamlRoot?.RasterizationScale ?? 1.0;
        _anchorWindow.Activate();
        _anchorWindow.AppWindow.Show();
        _ = SetForegroundWindow(handle);
        try
        {
            _menu.ShowAt(_anchor, new FlyoutShowOptions
            {
                Position = new Windows.Foundation.Point(0, 0),
                Placement = ChoosePlacement(),
                ExclusionRect = new Windows.Foundation.Rect(
                    0, 0, _iconWidth / scale, _iconHeight / scale),
            });
            AppLog.Info("tray menu shown");
        }
        catch (Exception ex)
        {
            AppLog.Error("tray menu failed to open", ex);
        }
    }

    /// <summary>
    /// Picks the side of the anchor with more room. Menus anchored near the top
    /// edge (top taskbar) open down and to the right; menus near the bottom edge
    /// open up. Near the right edge the menu is right-aligned to stay on screen.
    /// </summary>
    private FlyoutPlacementMode ChoosePlacement()
    {
        DisplayArea area = DisplayArea.GetFromPoint(
            new Windows.Graphics.PointInt32(_anchorX, _anchorY),
            DisplayAreaFallback.Nearest);
        Windows.Graphics.RectInt32 work = area.WorkArea;
        TrayMenuPlacement.Result placement = TrayMenuPlacement.Choose(
            _anchorX, _anchorY, _iconWidth, _iconHeight,
            work.Y, work.X + work.Width, work.Y + work.Height);
        bool below = placement.Side == TrayMenuPlacement.VerticalSide.Below;
        return below
            ? (placement.RightAligned
                ? FlyoutPlacementMode.BottomEdgeAlignedRight
                : FlyoutPlacementMode.BottomEdgeAlignedLeft)
            : (placement.RightAligned
                ? FlyoutPlacementMode.TopEdgeAlignedRight
                : FlyoutPlacementMode.TopEdgeAlignedLeft);
    }

    private void OnMenuOpened(object? sender, object e)
    {
        // The flyout presenter is a separate visual root and does not inherit the
        // app theme from the anchor element, so pin the theme explicitly.
        if (sender is FrameworkElement presenter)
        {
            presenter.RequestedTheme = _theme;
        }
        AppLog.Info("tray menu opened");
    }

    private void CloseMenu()
    {
        try
        {
            _menu.Hide();
        }
        catch (Exception ex)
        {
            AppLog.Error("tray menu failed to close", ex);
        }
    }

    private void OnMenuClosed()
    {
        AppLog.Info("tray menu closed");
        try
        {
            _anchorWindow?.AppWindow.Hide();
        }
        catch
        {
            // Best-effort cleanup.
        }
        RestorePreviousForeground();
    }

    private void RestorePreviousForeground()
    {
        IntPtr previous = _previousForeground;
        _previousForeground = IntPtr.Zero;
        if (previous == IntPtr.Zero || _actionInvoked || _disposed)
        {
            return;
        }
        IntPtr foreground = GetForegroundWindow();
        _ = GetWindowThreadProcessId(foreground, out uint foregroundProcess);
        if (foregroundProcess != (uint)Environment.ProcessId)
        {
            // The user dismissed the menu by activating another application;
            // leave that application in front.
            return;
        }
        _ = SetForegroundWindow(previous);
    }

    private void EnsureAnchorWindow()
    {
        if (_anchorWindow is not null)
        {
            return;
        }

        _anchor = new Border
        {
            Width = 1,
            Height = 1,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        var root = new Grid
        {
            RequestedTheme = _theme,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        root.Children.Add(_anchor);

        var window = new Window { Content = root };
        nint handle = WindowNative.GetWindowHandle(window);
        Microsoft.UI.WindowId windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(handle);
        AppWindow appWindow = AppWindow.GetFromWindowId(windowId);
        appWindow.IsShownInSwitchers = false;
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.SetBorderAndTitleBar(false, false);
        }
        MakeTransparent(handle);
        window.Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated && _menu.IsOpen)
            {
                CloseMenu();
            }
        };
        appWindow.Hide();
        _anchorWindow = window;
        AppLog.Info("tray menu anchor window ready");
    }
}
