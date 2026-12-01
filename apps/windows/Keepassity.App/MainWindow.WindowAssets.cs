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
    // ------------------------------------------------------ window assets

    /// <summary>
    /// Applies the branded application icon to the window (and thus the taskbar
    /// and Alt+Tab switcher). WinUI 3 does not inherit the executable icon for a
    /// window; the supported approach for unpackaged apps is
    /// AppWindow.SetIcon with a fully qualified .ico path.
    /// </summary>
    private void ApplyWindowIcon()
    {
        string iconPath = AppAssets.AppIconPath;
        if (File.Exists(iconPath))
        {
            try
            {
                AppWindow.SetIcon(iconPath);
                AppLog.Info("window icon applied from Assets/app.ico");
                return;
            }
            catch (Exception ex)
            {
                AppLog.Error("window icon could not be applied from Assets/app.ico", ex);
            }
        }
        else
        {
            AppLog.Warn("window icon: Assets/app.ico is missing next to the executable");
        }
        // Fallback: reuse the icon embedded in the executable by the
        // ApplicationIcon project property so a missing Assets folder still
        // produces a branded window icon.
        try
        {
            string executable = Environment.ProcessPath ?? string.Empty;
            if (string.IsNullOrEmpty(executable) ||
                ExtractIconEx(executable, 0, out IntPtr large, out IntPtr small, 1) == 0)
            {
                AppLog.Warn("window icon: no executable icon resource to fall back to");
                return;
            }
            IntPtr handle = large != IntPtr.Zero ? large : small;
            if (handle != IntPtr.Zero)
            {
                AppWindow.SetIcon(Microsoft.UI.Win32Interop.GetIconIdFromIcon(handle));
                AppLog.Info("window icon applied from the embedded executable resource");
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("window icon: embedded icon fallback failed", ex);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, out IntPtr large,
        out IntPtr small, uint count);

}
