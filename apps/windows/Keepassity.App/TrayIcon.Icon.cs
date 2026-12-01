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

    private bool TrySetApplicationIcon(string? iconPath)
    {
        if (string.IsNullOrWhiteSpace(iconPath) || !File.Exists(iconPath))
        {
            AppLog.Warn("tray icon: app.ico asset is missing; using the generated fallback");
            return false;
        }
        try
        {
            _ownedIcon = new System.Drawing.Icon(iconPath);
            _icon.Icon = _ownedIcon;
            AppLog.Info("tray icon: loaded Assets/app.ico");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("tray icon: app.ico could not be loaded", ex);
            return false;
        }
    }

    public void ApplyTheme(ElementTheme theme)
    {
        _theme = theme;
        _icon.RequestedTheme = theme;
        if (_anchorWindow?.Content is FrameworkElement root)
        {
            root.RequestedTheme = theme;
        }
    }

    private static void MakeTransparent(nint handle)
    {
        nint style = GetWindowLongPtr(handle, GwlExStyle);
        style |= WsExToolWindow | WsExTransparent | WsExLayered;
        _ = SetWindowLongPtr(handle, GwlExStyle, style);
        _ = SetLayeredWindowAttributes(handle, 0, 0, LwaAlpha);
    }

    private static FontIcon CreateIcon(string glyph) => new() { Glyph = glyph, FontSize = 14 };
}
