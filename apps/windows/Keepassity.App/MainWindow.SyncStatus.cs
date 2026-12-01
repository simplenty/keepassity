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
    // ---------------------------------------------------------------- sync

    private bool IsSyncConfigured =>
        !string.IsNullOrWhiteSpace(WebDavUrl) &&
        !string.IsNullOrWhiteSpace(WebDavUsername);

    /// <summary>
    /// Remembers the sync state as a catalog key (+ arguments) and renders it, so
    /// a language switch can re-render the same state instead of leaving a stale
    /// label. <paramref name="source"/> is an English source string from the
    /// catalog; use <c>{0}</c> placeholders for <paramref name="arguments"/>.
    /// </summary>
    private void SetSyncStatus(string source, params object?[] arguments)
        => SyncStatus.Set(source, arguments);

    private void RenderSyncStatus()
    {
        SyncStatus.Refresh();
        Announce(Loc.T("Sync status: {0}", SyncStatus.Text));
    }

}
