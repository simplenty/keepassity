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


/// <summary>
/// WinUI notification-area icon with a native WinUI menu surface.
///
/// There is no first-party tray-icon API in WinUI 3; the supported approach is
/// Shell_NotifyIcon (provides the icon and the WM_CONTEXTMENU callback) plus a
/// WinUI <see cref="MenuFlyout"/> for the menu. A flyout needs a XamlRoot, so a
/// small invisible host window is moved to the notification icon before showing
/// the menu. This is the same pattern the WinUIEx TrayIcon uses: the host is
/// positioned with Shell_NotifyIconGetRect, the flyout is shown with
/// Position=(0,0) and an ExclusionRect covering the icon, and the host takes the
/// foreground so the menu is above the taskbar and the overflow flyout.
/// </summary>
public sealed partial class TrayIcon : IDisposable
{
    private const int GwlExStyle = -20;
    private const nint WsExTransparent = 0x00000020;
    private const nint WsExToolWindow = 0x00000080;
    private const nint WsExLayered = 0x00080000;
    private const uint LwaAlpha = 0x00000002;

    private readonly TaskbarIcon _icon;
    private readonly MenuFlyout _menu;
    private readonly MenuFlyoutItem _showItem;
    private readonly MenuFlyoutItem _lockItem;
    private readonly MenuFlyoutItem _exitItem;
    private System.Drawing.Icon? _ownedIcon;
    private Window? _anchorWindow;
    private Border? _anchor;
    private ElementTheme _theme;
    private IntPtr _previousForeground;
    private bool _actionInvoked;
    private bool _anchorLoaded;
    private bool _disposed;
    private bool _unlocked;
    private string? _databaseName;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NotifyIconIdentifier
    {
        public uint Size;
        public IntPtr Window;
        public uint Id;
        public Guid Guid;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll")]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(nint window, uint colorKey,
        byte alpha, uint flags);

    [DllImport("shell32.dll")]
    private static extern int Shell_NotifyIconGetRect(ref NotifyIconIdentifier identifier,
        out NativeRect iconLocation);

    public TrayIcon(string toolTip, ElementTheme theme, string? iconPath, Action show,
        Action lockAction, Action exit)
    {
        _theme = theme;

        var showItem = new MenuFlyoutItem
        {
            Text = Loc.T("Show Keepassity"),
            Icon = CreateIcon("\uE8A7"),
        };
        _showItem = showItem;
        showItem.Click += (_, _) =>
        {
            _actionInvoked = true;
            Invoke(show);
        };

        _lockItem = new MenuFlyoutItem
        {
            Text = Loc.T("Lock"),
            Icon = CreateIcon("\uE72E"),
            IsEnabled = false,
        };
        _lockItem.Click += (_, _) =>
        {
            _actionInvoked = true;
            Invoke(lockAction);
        };

        var exitItem = new MenuFlyoutItem
        {
            Text = Loc.T("Exit Keepassity"),
            Icon = CreateIcon("\uE7E8"),
        };
        _exitItem = exitItem;
        exitItem.Click += (_, _) =>
        {
            _actionInvoked = true;
            Invoke(exit);
        };

        _menu = new MenuFlyout
        {
            Items =
            {
                showItem,
                _lockItem,
                new MenuFlyoutSeparator(),
                exitItem,
            },
        };
        _menu.Opened += OnMenuOpened;
        _menu.Closed += (_, _) => OnMenuClosed();
        _menu.ShouldConstrainToRootBounds = false;

        _icon = new TaskbarIcon
        {
            ToolTipText = toolTip,
            MenuActivation = PopupActivationMode.None,
            RequestedTheme = theme,
            NoLeftClickDelay = true,
            LeftClickCommand = new TrayCommand(show),
            DoubleClickCommand = new TrayCommand(show),
            RightClickCommand = new TrayCommand(OpenMenuAtIcon),
        };
        // Prefer the real application artwork. H.NotifyIcon accepts a
        // System.Drawing.Icon directly for the notification-area icon; the
        // framework keeps using the icon for the lifetime of the tray icon, so
        // the instance is owned and disposed here.
        if (!TrySetApplicationIcon(iconPath))
        {
            _icon.IconSource = new GeneratedIconSource
            {
                Text = "K",
                FontSize = 34,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
                Background = new SolidColorBrush(Color.FromArgb(255, 0, 120, 212)),
            };
        }
        _icon.ForceCreate();
    }

    public bool Available => !_disposed && _icon.IsCreated;

    public UIElement? Element => _icon;

    private int _iconWidth;
    private int _iconHeight;
    private int _anchorX;
    private int _anchorY;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        if (_menu.IsOpen)
        {
            try
            {
                _menu.Hide();
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
        _disposed = true;
        try
        {
            _anchorWindow?.Close();
        }
        catch
        {
            // Best-effort cleanup.
        }
        try
        {
            _icon.Dispose();
        }
        catch
        {
            // Best-effort cleanup.
        }
        try
        {
            _ownedIcon?.Dispose();
            _ownedIcon = null;
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
