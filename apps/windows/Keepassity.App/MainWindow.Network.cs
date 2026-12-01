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
    // --------------------------------------------------- network replay

    private void InitializeNetworkReplay()
    {
        try
        {
            _networkReplayTimer = DispatcherQueue.CreateTimer();
            _networkReplayTimer.Interval = TimeSpan.FromSeconds(2);
            _networkReplayTimer.IsRepeating = false;
            _networkReplayTimer.Tick += (_, _) =>
            {
                _networkReplayTimer?.Stop();
                _ = ReplaySyncAfterNetworkReturnAsync();
            };
            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
            AppLog.Info("network change monitor active");
        }
        catch (Exception ex)
        {
            AppLog.Error("network change monitor initialization failed", ex);
        }
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (!NetworkReplayPolicy.ShouldArmDebounce(e.IsAvailable, _exitRequested))
        {
            return;
        }
        // This event runs on a worker thread; only touch UI state through the
        // dispatcher, and debounce the burst of events Windows raises while a
        // connection settles.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_exitRequested || _networkReplayTimer is null)
            {
                return;
            }
            _networkReplayTimer.Stop();
            _networkReplayTimer.Start();
        });
    }

    private async Task ReplaySyncAfterNetworkReturnAsync()
    {
        NetworkReplayDecision decision = NetworkReplayPolicy.Decide(
            IsSyncConfigured, _core.IsOpen, _dbPath is not null, _busy);
        switch (decision)
        {
            case NetworkReplayDecision.NotConfigured:
                return;
            case NetworkReplayDecision.VaultLocked:
                AppLog.Info("network replay skipped: vault is locked");
                return;
            case NetworkReplayDecision.Busy:
                AppLog.Info("network replay skipped: application busy");
                return;
        }
        AppLog.Info("network replay: connectivity restored, syncing pending changes");
        await SyncAsync();
    }

    private async Task ClearClipboardTimer_Tick()
    {
        string? expected = _lastClipboardText;
        _lastClipboardText = null;
        _clipboardTimer.Stop();
        if (expected is null)
        {
            return;
        }
        try
        {
            DataPackageView content = Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.Text) &&
                await content.GetTextAsync() == expected)
            {
                Clipboard.Clear();
                ShowToast(Loc.T("Clipboard cleared"), InfoBarSeverity.Informational);
            }
        }
        catch
        {
            // Clipboard can be locked by another process; leave it alone.
        }
    }

    private async void Root_Loaded(object sender, RoutedEventArgs e)
    {
        InitializeTray();
        ScheduleTrayMenuDemo();
        ScheduleSettingsDemo();
        // The HWND may not have existed during construction on some WinAppSDK
        // versions; retry once the window is loaded.
        if (_sessionLockMonitor is null)
        {
            InitializeSessionLockMonitor();
        }
        if (Settings.StartMinimized && _trayIcon is { Available: true })
        {
            AppWindow.Hide();
        }
        if (_previousRun is not null)
        {
            AppLog.Warn($"previous session (pid {_previousRun.ProcessId}) " +
                        "did not close cleanly");
            // A slim strip above the unlock column: the column neither moves nor
            // gets covered, and the notice stays dismissible.
            SessionNoticeText.Text = Loc.T("Previous session ended unexpectedly") +
                                     " · " +
                                     Loc.T("If the database looks wrong, check the newest backup.");
            SessionNoticeBackupButton.Content = Loc.T("Backup folder");
            SessionNotice.Visibility = Visibility.Visible;
        }
        string? devPassword = TestHooks.EnvironmentValue("KEEPASSITY_MOCK_PASSWORD");
        if (_dbPath is not null && !string.IsNullOrEmpty(devPassword))
        {
            MasterPassword.Password = devPassword;
            await UnlockAsync();
        }
    }

    /// <summary>
    /// Test hook for automated visual checks. KEEPASSITY_TRAY_MENU_AT="x,y" opens
    /// the tray menu at that physical screen position shortly after startup.
    /// KEEPASSITY_TRAY_MENU_SCHEDULE="1500,x,y;6000,x,y;7000,x,y" provides an
    /// explicit list of delay/position entries (each call toggles the menu), which
    /// lets a harness compare a first open with a repeated open in one process.
    /// </summary>
    private void ScheduleTrayMenuDemo()
    {
        if (_trayIcon is null)
        {
            return;
        }
        bool anchorToIcon = string.Equals(
            TestHooks.EnvironmentValue("KEEPASSITY_TRAY_MENU_ANCHOR"),
            "icon", StringComparison.OrdinalIgnoreCase);
        string? schedule = TestHooks.EnvironmentValue("KEEPASSITY_TRAY_MENU_SCHEDULE");
        string? point = TestHooks.EnvironmentValue("KEEPASSITY_TRAY_MENU_AT");
        int pointX = 0;
        int pointY = 0;
        bool hasPoint = point is not null && TryParsePoint(point, out pointX, out pointY);
        if (string.IsNullOrWhiteSpace(schedule))
        {
            if (!hasPoint)
            {
                return;
            }
            schedule = "1500," + point;
        }
        foreach (string entry in schedule.Split(';',
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] parts = entry.Split(',');
            if (parts.Length != 3 ||
                !int.TryParse(parts[0].Trim(), out int delay) ||
                !int.TryParse(parts[1].Trim(), out int x) ||
                !int.TryParse(parts[2].Trim(), out int y))
            {
                AppLog.Warn("tray menu test schedule entry must be delay,x,y");
                continue;
            }
            AddTrayMenuDemoTimer(TimeSpan.FromMilliseconds(Math.Max(100, delay)),
                repeating: false, anchorToIcon, x, y);
        }
        // Repeating open/close cycle for interactive verification: keeps the menu
        // appearing regularly so an external capture tool can catch it even when
        // the reviewer misses the first window.
        if (int.TryParse(TestHooks.EnvironmentValue("KEEPASSITY_TRAY_MENU_CYCLE_MS"),
                out int cycle) && cycle >= 500 && hasPoint)
        {
            AddTrayMenuDemoTimer(TimeSpan.FromMilliseconds(cycle),
                repeating: true, anchorToIcon, pointX, pointY);
        }
    }

    private static bool TryParsePoint(string specification, out int x, out int y)
    {
        x = 0;
        y = 0;
        string[] parts = specification.Split(',');
        return parts.Length == 2 &&
            int.TryParse(parts[0].Trim(), out x) &&
            int.TryParse(parts[1].Trim(), out y);
    }

    /// <summary>
    /// Test hook for automated visual checks: KEEPASSITY_SETTINGS_DEMO_MS opens
    /// the Settings panel once after that many milliseconds, which exercises the
    /// About artwork loading path for an external capture tool.
    /// </summary>
    private void ScheduleSettingsDemo()
    {
        if (!int.TryParse(TestHooks.EnvironmentValue("KEEPASSITY_SETTINGS_DEMO_MS"),
                out int delay) || delay < 500)
        {
            return;
        }
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(delay);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (MainRoot.Visibility == Visibility.Visible && !_rightPanelOpen)
            {
                SettingsButton_Click(this, new RoutedEventArgs());
            }
        };
        timer.Start();
    }

    private void AddTrayMenuDemoTimer(TimeSpan interval, bool repeating, bool anchorToIcon,
        int x, int y)
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = interval;
        timer.IsRepeating = repeating;
        timer.Tick += (_, _) =>
        {
            if (anchorToIcon)
            {
                _trayIcon?.ShowMenuAtIconForTest();
            }
            else
            {
                _trayIcon?.ShowMenuAt(x, y);
            }
        };
        _trayMenuDemoTimers.Add(timer);
        timer.Start();
    }

    private void ParseArguments()
    {
        string[] args = Environment.GetCommandLineArgs();
        string? candidate = LaunchArguments.FindDatabasePath(args, File.Exists);
        if (candidate is null)
        {
            return;
        }
        _dbPath = Path.GetFullPath(candidate);
        // An explicit local file wins over a previously opened WebDAV source;
        // drop that remote target so saves cannot overwrite it. A file inside
        // the remote working-copy folder is the exception: it *is* a WebDAV
        // database opened by path, so its source is kept for the profile.
        bool workingCopy = _dbPath.StartsWith(
            RemoteDatabaseStore.Root + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
        if (workingCopy)
        {
            _webDavSource = true;
            _sourceWebDavUrl = Settings.LastWebDavUrl;
            Settings.LastDatabaseKind = "webdav";
            AppLog.Info("launch argument selected a WebDAV working copy");
            return;
        }
        if (string.Equals(Settings.LastDatabaseKind, "webdav",
                StringComparison.OrdinalIgnoreCase))
        {
            WebDavUrl = null;
            WebDavUsername = null;
        }
        Settings.LastDatabaseKind = "local";
        Settings.LastWebDavUrl = null;
        Settings.LastWebDavUsername = null;
        AppLog.Info("launch argument selected a local database");
    }

    private void UpdateDatabasePath()
    {
        if (_pendingRemoteDownload is not null && !string.Equals(_dbPath,
                _pendingRemoteDownload.WorkingCopyPath, StringComparison.OrdinalIgnoreCase))
        {
            // The pending download belongs to the previous database. A later
            // unlock of a different file must never promote those bytes.
            ClearPendingRemoteDownload();
        }
        Unlock.SetDatabasePath(_dbPath);
        RefreshRecentDatabaseList();
        bool hasDatabase = _dbPath is not null;
        UnlockTitle.Text = hasDatabase ? Loc.T("Unlock Keepassity") : "Keepassity";
        UnlockStartHint.Visibility = hasDatabase ? Visibility.Collapsed : Visibility.Visible;
        DatabasePathText.Visibility = hasDatabase ? Visibility.Visible : Visibility.Collapsed;
        UnlockFormSection.Visibility = hasDatabase ? Visibility.Visible : Visibility.Collapsed;
        UnlockDivider.Visibility = hasDatabase ? Visibility.Visible : Visibility.Collapsed;
        DatabaseActionsLabel.Visibility = hasDatabase ? Visibility.Visible : Visibility.Collapsed;
        if (!hasDatabase)
        {
            Unlock.ClearStatus();
            DatabasePathText.Text = Loc.T("No database selected");
            ToolTipService.SetToolTip(DatabasePathText,
                Loc.T("Open a local .kdbx file or open from WebDAV"));
            return;
        }
        if (_webDavSource && !string.IsNullOrWhiteSpace(_sourceWebDavUrl))
        {
            DatabasePathText.Text = Loc.T("WebDAV: {0}", _sourceWebDavUrl);
            ToolTipService.SetToolTip(DatabasePathText,
                _sourceWebDavUrl + Environment.NewLine +
                Loc.T("Local working copy: {0}", _dbPath));
            return;
        }
        DatabasePathText.Text = Path.GetFileName(_dbPath);
        ToolTipService.SetToolTip(DatabasePathText, _dbPath);
    }

    private string DisplayVaultName()
    {
        if (_webDavSource && !string.IsNullOrWhiteSpace(_sourceWebDavUrl))
        {
            try
            {
                string name = Path.GetFileName(new Uri(_sourceWebDavUrl).AbsolutePath);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    return Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(name));
                }
            }
            catch
            {
                // Fall back to the working-copy file name.
            }
        }
        return _dbPath is null ? Loc.T("Vault") : Path.GetFileNameWithoutExtension(_dbPath);
    }

}
