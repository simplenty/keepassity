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
    // --------------------------------------------- single-instance relay

    private void InitializeSingleInstanceRelay()
    {
        _singleInstanceRelay = SingleInstanceRelay.TryStart(OnForwardedDatabaseRequest);
        if (_singleInstanceRelay is null)
        {
            AppLog.Warn("open requests from a second launch will not be forwarded");
        }
    }

    /// <summary>
    /// Called on the UI thread from the relay window procedure when a second
    /// launch hands over a .kdbx path. The actual lock/prefill work is deferred
    /// so it never runs re-entrantly inside a window message (the sending
    /// process is waiting for that message to be handled).
    /// </summary>
    private void OnForwardedDatabaseRequest(string databasePath)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                AppWindow.Show();
                Activate();
            }
            catch (Exception ex)
            {
                AppLog.Error("could not raise the window for a forwarded open request", ex);
            }
            _ = OpenExternalDatabaseAsync(databasePath, "another instance");
        });
    }

}
