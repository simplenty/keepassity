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

    // ------------------------------------------------ unlock recovery

    private string CurrentBackupDirectory()
    {
        if (_dbPath is null)
        {
            return ApplicationPaths.Root;
        }
        return BackupService.BackupDirectory(_dbPath);
    }

    private void ShowUnlockFailureActions()
    {
        string backupDirectory = CurrentBackupDirectory();
        UnlockFailureHint.Text = Loc.TLong("Unlock.FailureHintBody",
            "If the database will not open, export diagnostics (logs and " +
            "settings only, no vault content or passwords) and keep them " +
            "with the issue report. Timestamped backups are created before " +
            "each save; the newest ones can be restored from the backup " +
            "folder below.");
        UnlockBackupPathText.Text = Loc.T("Backups: {0}", backupDirectory);
        ToolTipService.SetToolTip(UnlockBackupFolderButton, backupDirectory);
        Unlock.ShowRecovery();
    }

    private void HideUnlockFailureActions()
    {
        Unlock.HideRecovery();
    }

    private async void UnlockDiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string path = await DiagnosticsService.ExportAsync(Settings);
            AppLog.Info("unlock page: diagnostics exported");
            ShowToast(Loc.T("Diagnostics exported: {0}", path), InfoBarSeverity.Success);
            await TryOpenFolderAsync(Path.GetDirectoryName(path));
        }
        catch (Exception ex)
        {
            AppLog.Error("diagnostics export failed", ex);
            ShowToast(Loc.T("Diagnostics export failed: {0}", ex.Message), InfoBarSeverity.Error);
        }
    }

    private void SessionNoticeBackupButton_Click(object sender, RoutedEventArgs e)
        => UnlockBackupFolderButton_Click(sender, e);

    private void SessionNoticeCloseButton_Click(object sender, RoutedEventArgs e)
        => SessionNotice.Visibility = Visibility.Collapsed;

    private async void UnlockBackupFolderButton_Click(object sender, RoutedEventArgs e)
    {
        string directory = CurrentBackupDirectory();
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch
        {
            // A read-only location still gets its path shown below.
        }
        if (!await TryOpenFolderAsync(directory))
        {
            ShowToast(Loc.T("Backup folder: {0}", directory), InfoBarSeverity.Informational);
        }
    }

    private static async Task<bool> TryOpenFolderAsync(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }
        try
        {
            StorageFolder folder = await StorageFolder.GetFolderFromPathAsync(path);
            return await Launcher.LaunchFolderAsync(folder);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// A damaged database cannot be opened, which also makes the normal in-app
    /// backup list unreachable (it needs an open vault). Offer the newest local
    /// backup the entered master password can still open; restoring it preserves
    /// the damaged file as a before-restore backup. Returns true when the caller
    /// should retry the unlock.
    /// </summary>
    private async Task<bool> TryRestoreDamagedDatabaseAsync(string password)
    {
        if (_dbPath is null ||
            !string.Equals(Unlock.LastErrorCode, "CorruptDatabase", StringComparison.Ordinal))
        {
            return false;
        }
        if (!string.Equals(_corruptRecoveryPath, _dbPath, StringComparison.OrdinalIgnoreCase))
        {
            _corruptRecoveryPath = _dbPath;
            _corruptRecoveryOffered = false;
        }
        if (_corruptRecoveryOffered || BackupService.ListBackups(_dbPath).Count == 0)
        {
            return false;
        }
        _corruptRecoveryOffered = true;
        var dialog = new ContentDialog
        {
            Title = Loc.T("Database is damaged"),
            Content = Loc.T("The database could not be opened. Restore the newest backup " +
                            "that opens with this master password? The damaged file is kept " +
                            "as a backup."),
            PrimaryButtonText = Loc.T("Restore backup"),
            CloseButtonText = Loc.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Root.XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return false;
        }
        RestorableBackup? restorable;
        try
        {
            restorable = await VaultRecovery.FindRestorableBackupAsync(_dbPath,
                bytes => VerifyBackupAsync(bytes, password));
        }
        catch (Exception ex)
        {
            AppLog.Error("damaged-database recovery search failed", ex);
            ShowToast(Loc.T("Restore failed: {0}", ex.Message), InfoBarSeverity.Error);
            return false;
        }
        if (restorable is null)
        {
            AppLog.Warn("damaged-database recovery: no backup opens with this password");
            Unlock.ShowStatus(Loc.T("Database is damaged"),
                Loc.T("No backup opens with this master password."),
                UnlockStatusSeverity.Error, recovery: true);
            return false;
        }
        try
        {
            BackupService.RestoreBytes(_dbPath, restorable.Bytes, BackupRetention);
            RememberVaultFingerprint(_dbPath);
            AppLog.Info($"damaged database replaced by backup " +
                        $"{Path.GetFileName(restorable.Entry.Path)}");
            ShowToast(Loc.T("Backup restored"), InfoBarSeverity.Success);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("damaged-database recovery failed", ex);
            ShowToast(Loc.T("Restore failed: {0}", ex.Message), InfoBarSeverity.Error);
            return false;
        }
    }

    /// <summary>
    /// True when the candidate backup bytes decrypt with the entered password.
    /// Uses the same core verifier as the remote-download path, so a damaged or
    /// wrong-password backup is never offered as recovery.
    /// </summary>
    private async Task<bool> VerifyBackupAsync(byte[] bytes, string password)
    {
        try
        {
            await _core.VerifyAsync(bytes, password);
            return true;
        }
        catch (CoreException)
        {
            return false;
        }
    }
}
