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
    // ---------------------------------------------------------------- unlock

    private async void ChooseDatabaseButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
        };
        picker.FileTypeFilter.Add(".kdbx");
        WinRT.Interop.InitializeWithWindow.Initialize(picker,
            WinRT.Interop.WindowNative.GetWindowHandle(this));
        var file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return;
        }
        if (string.Equals(Settings.LastDatabaseKind, "webdav",
                StringComparison.OrdinalIgnoreCase))
        {
            // Do not carry a previous WebDAV target over to an unrelated local
            // file: saving it would overwrite that remote database.
            WebDavUrl = null;
            WebDavUsername = null;
        }
        else if (!string.Equals(Settings.LastDatabasePath, file.Path,
                     StringComparison.OrdinalIgnoreCase))
        {
            // Switching to a different local database must not inherit the
            // previous database's WebDAV target either.
            WebDavUrl = null;
            WebDavUsername = null;
        }
        _dbPath = file.Path;
        _webDavSource = false;
        _sourceWebDavUrl = null;
        Settings.LastDatabaseKind = "local";
        Settings.LastWebDavUrl = null;
        Settings.LastWebDavUsername = null;
        _settingsStore.Save();
        UpdateDatabasePath();
        Unlock.ClearStatus();
    }

    private async void UnlockButton_Click(object sender, RoutedEventArgs e)
        => await UnlockAsync();

    private async void MasterPassword_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            await UnlockAsync();
        }
    }

    private async Task UnlockAsync()
    {
        if (_busy)
        {
            return;
        }
        Unlock.SetDatabasePath(_dbPath);
        if (_dbPath is not null && MasterPassword.Password.Length == 0)
        {
            MasterPassword.Focus(FocusState.Programmatic);
        }
        if (_dbPath is not null)
        {
            if (!TryAcquireVaultLock(_dbPath))
            {
                Unlock.ShowStatus(Loc.T("Cannot open database"),
                    Loc.T("The database is open in another Keepassity window. " +
                          "Close it there first."),
                    UnlockStatusSeverity.Error);
                Announce(Loc.T("Unlock failed: {0}", Unlock.StatusMessage));
                return;
            }
            int cleaned = AtomicFile.CleanupResidualTemps(_dbPath);
            if (cleaned > 0)
            {
                AppLog.Info($"removed {cleaned} residual save temporary file(s)");
            }
            int backupCleaned = BackupService.CleanupResidualTemps(_dbPath,
                TimeSpan.FromHours(1));
            if (backupCleaned > 0)
            {
                AppLog.Info($"removed {backupCleaned} residual backup temporary file(s)");
            }
            RememberVaultFingerprint();
        }

        _busy = true;
        bool unlocked;
        try
        {
            unlocked = await Unlock.UnlockAsync(MasterPassword.Password);
        }
        finally
        {
            _busy = false;
        }
        if (!unlocked && await TryRestoreDamagedDatabaseAsync(MasterPassword.Password))
        {
            // The damaged file was replaced by the newest backup this password
            // can open; try the unlock again on the restored database.
            _busy = true;
            try
            {
                unlocked = await Unlock.UnlockAsync(MasterPassword.Password);
            }
            finally
            {
                _busy = false;
            }
        }
        if (!unlocked)
        {
            ReleaseVaultLock();
            Announce(Loc.T("Unlock failed: {0}", Unlock.StatusMessage));
            return;
        }

        string password = MasterPassword.Password;
        _masterPassword = password;
        await AttachVaultProfileAsync();
        // A pending WebDAV download was only promoted to the working copy by the
        // successful unlock; re-capture the file that is now on disk and forget
        // the in-memory copy.
        ClearPendingRemoteDownload();
        RememberVaultFingerprint();
        _selectedGroupUuid = null;
        if (_dbPath is not null)
        {
            Settings.LastDatabasePath = _dbPath;
            _settingsStore.Save();
        }
        await ReloadVaultAsync(null);
        Unlock.ClearStatus();
        AppLog.Info("vault unlocked");
        Announce(Loc.T("Vault unlocked"));
        _trayIcon?.SetVaultState(true, DisplayVaultName());
        RememberRecentDatabase();
        ShowMain();
        MasterPassword.Password = string.Empty;
        _ = CheckEncryptionNoticeAsync();
        _ = SyncAsync(startup: true);
    }

    private void ShowMain()
    {
        UnlockRoot.Visibility = Visibility.Collapsed;
        MainRoot.Visibility = Visibility.Visible;
        SearchBox.Visibility = Visibility.Visible;
        HamburgerButton.Visibility = Visibility.Visible;
        VaultNameText.Text = DisplayVaultName();
        _totpTimer.Start();
        _autoLockTimer.Start();
        TouchActivity();
        SetSyncStatus(IsSyncConfigured ? "Not synced" : "Local only");
        AnimateWorkspace();
        // Wait for the workspace to be laid out before taking focus, otherwise
        // the first focusable title-bar control keeps the focus visual.
        DispatcherQueue.TryEnqueue(() => EntryList.Focus(FocusState.Programmatic));
    }

}
