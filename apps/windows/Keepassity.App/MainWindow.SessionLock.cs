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
    // ------------------------------------------------------- session lock

    private void InitializeSessionLockMonitor()
    {
        if (_sessionLockMonitor is not null)
        {
            return;
        }
        try
        {
            IntPtr window = WinRT.Interop.WindowNative.GetWindowHandle(this);
            _sessionLockMonitor = SessionLockMonitor.TryInstall(window, OnSessionLockEvent);
            if (_sessionLockMonitor is not null)
            {
                AppLog.Info("session lock monitor active");
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("session lock monitor initialization failed", ex);
        }
    }

    /// <summary>Called on the UI thread by the window procedure subclass.</summary>
    private void OnSessionLockEvent(string reason)
    {
        // Dispatch explicitly: LockVaultAsync awaits core work, and a lock must
        // never run re-entrantly inside a window message handler.
        DispatcherQueue.TryEnqueue(() => _ = LockForSessionEventAsync(reason));
    }

    private async Task LockForSessionEventAsync(string reason)
    {
        if (_sessionLockPending)
        {
            // Windows emits several messages for one lock/suspend transition;
            // one in-flight lock request is enough.
            return;
        }
        if (!_core.IsOpen)
        {
            AppLog.Info($"session event ignored ({reason}): vault already locked");
            return;
        }
        _sessionLockPending = true;
        try
        {
            // A save/open may be in flight for a moment. Give it a short window to
            // finish instead of racing it; never lock while a database write is
            // still running. Edits are saved immediately in this app, so no save
            // is needed here before locking.
            for (int attempt = 0; attempt < 10 && _busy; attempt++)
            {
                await Task.Delay(200);
            }
            if (!_core.IsOpen)
            {
                AppLog.Info($"session event ({reason}): vault already locked");
                return;
            }
            if (_busy)
            {
                AppLog.Warn($"session event ({reason}): application busy; vault left " +
                            "unlocked (manual lock still available)");
                return;
            }
            AppLog.Info($"session event ({reason}): locking vault");
            // A session lock must win over an unusually slow write; the vault
            // being visible on a locked workstation is worse than a failed save
            // that the error path reports.
            await LockVaultAsync(forceWhenBusyWriting: true);
        }
        catch (Exception ex)
        {
            AppLog.Error($"session event ({reason}): automatic lock failed", ex);
        }
        finally
        {
            _sessionLockPending = false;
        }
    }

}
