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
    // ------------------------------------------------------------ save/lock

    /// <summary>
    /// Take the cross-process vault lock, keeping the current one when it is for
    /// the same path. Returns false when another Keepassity window owns it.
    /// </summary>
    private bool TryAcquireVaultLock(string path)
    {
        if (_vault.TryAcquire(path, out string? error))
        {
            return true;
        }
        AppLog.Warn($"vault lock unavailable: {error}");
        return false;
    }

    private void ReleaseVaultLock() => _vault.Release();

    /// <summary>Record the database bytes the in-memory model is based on.</summary>
    private void RememberVaultFingerprint(string? path = null)
        => _vault.CaptureFingerprint(path ?? _dbPath);

    private async Task<bool> SaveAsync(bool silent = false, bool syncAfterSave = true)
    {
        if (_dbPath is null)
        {
            return false;
        }
        try
        {
            await _vault.SaveAsync(_core, BackupRetention);
            MarkLocalDirty();
            if (!silent)
            {
                ShowToast(Loc.T("Saved"), InfoBarSeverity.Success);
            }
            if (syncAfterSave && SyncOnSave && IsSyncConfigured)
            {
                _ = SyncAsync();
            }
            return true;
        }
        catch (CoreException ex) when (ex.Code == "VaultChanged")
        {
            AppLog.Warn("save refused: the database changed outside this window");
            ShowToast(Loc.T("The database was changed outside Keepassity. Reopen it " +
                            "before saving; nothing was overwritten."),
                InfoBarSeverity.Error);
            return false;
        }
        catch (Exception ex)
        {
            // A transient disk error must not terminate the only process that
            // still holds the user's edits: the file on disk is the previous
            // complete database, the in-memory model keeps the change, and the
            // next successful save (or the user retrying) persists it.
            AppLog.Error("save failed", ex);
            ShowToast(Loc.T("Save failed: {0}", ex.Message), InfoBarSeverity.Error);
            return false;
        }
    }

    private async void LockButton_Click(object sender, RoutedEventArgs e)
        => await LockVaultAsync();

    /// <summary>
    /// Lock the vault (manual button, tray menu, inactivity timer or a Windows
    /// session event). The parameter only decides what a session event does when
    /// a save is still stuck after the bounded wait: it locks anyway so a locked
    /// workstation never keeps an unlocked vault, while a manual lock leaves the
    /// vault open so the write can finish.
    /// </summary>
    private async Task LockVaultAsync(bool forceWhenBusyWriting = false)
    {
        CloseSettingsPage();
        if (_busy)
        {
            return;
        }
        _busy = true;
        try
        {
            // A save may be queued or running. Locking the core handle under it
            // would make that save fail: the file would stay at the previous
            // version and the edit being written would be lost.
            if (_vault.IsWriting)
            {
                AppLog.Info("lock: waiting for the in-flight vault write");
                await _vault.WaitForIdleAsync(TimeSpan.FromSeconds(10));
            }
            if (_vault.IsWriting && !forceWhenBusyWriting)
            {
                _busy = false;
                ShowToast(Loc.T("Vault is still saving. Lock again in a moment."),
                    InfoBarSeverity.Informational);
                return;
            }
            if (_vault.IsWriting)
            {
                AppLog.Warn("locking while a vault write is still in flight");
            }
            ClearPendingRemoteDownload();
            ClosePanels();
            if (_core.IsOpen)
            {
                // Every edit path saves the database immediately. Saving again
                // here would re-encrypt the working copy and mark it dirty even
                // when nothing changed, so the next WebDAV open would report
                // unsynced local changes and force an unnecessary merge.
                await _core.LockAsync();
            }
        }
        catch (Exception ex)
        {
            ShowToast(Loc.T("Lock failed: {0}", ex.Message), InfoBarSeverity.Error);
            _busy = false;
            return;
        }
        _autoLockTimer.Stop();
        _totpTimer.Stop();
        AppLog.Info("vault locked");
        Announce(Loc.T("Vault locked"));
        _currentFull = null;
        _currentSummary = null;
        Entries.Clear();
        Groups.Clear();
        NavView.MenuItems.Clear();
        ClearDetail();
        MainRoot.Visibility = Visibility.Collapsed;
        UnlockRoot.Visibility = Visibility.Visible;
        SearchBox.Visibility = Visibility.Collapsed;
        HamburgerButton.Visibility = Visibility.Collapsed;
        SearchBox.Text = string.Empty;
        MasterPassword.Password = string.Empty;
        _masterPassword = null;
        ReleaseVaultLock();
        SetSyncStatus(IsSyncConfigured ? "Not synced" : "Local only");
        Unlock.ClearStatus();
        UpdateDatabasePath();
        _trayIcon?.SetVaultState(false, null);
        _busy = false;
        MasterPassword.Focus(FocusState.Programmatic);
    }

}
