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
    // ------------------------------------------------------------ drag/drop

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        // Only external file drops are handled at the window level. Drags that
        // start inside the window (entry -> group) carry text, not StorageItems,
        // and are left to the group drop targets.
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = Loc.T("Open database");
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.IsGlyphVisible = false;
        e.Handled = true;
    }

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }
        e.Handled = true;
        try
        {
            IReadOnlyList<IStorageItem> items = await e.DataView.GetStorageItemsAsync();
            StorageFile? database = items.OfType<StorageFile>()
                .FirstOrDefault(file => DropTargetResolver.IsKdbxFile(file.Name));
            if (database is null)
            {
                ShowToast(Loc.T("Only .kdbx database files can be opened this way."),
                    InfoBarSeverity.Warning);
                return;
            }
            await OpenExternalDatabaseAsync(database.Path, "dropped file");
        }
        catch (Exception ex)
        {
            AppLog.Error("dropped-file handling failed", ex);
            ShowToast(Loc.T("The dropped file could not be read."), InfoBarSeverity.Error);
        }
    }

    /// <summary>
    /// Opens a database selected outside the normal open dialog (dropped file or
    /// a path forwarded by a second launch). Locks the current vault first, then
    /// pre-fills the unlock page; same database and busy states are reported
    /// instead of silently doing nothing.
    /// </summary>
    private async Task OpenExternalDatabaseAsync(string droppedPath, string origin)
    {
        if (_busy)
        {
            AppLog.Info($"open request ({origin}) ignored: application busy");
            ShowToast(Loc.T("Busy saving or syncing; try again in a moment."),
                InfoBarSeverity.Informational);
            return;
        }
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(droppedPath);
        }
        catch
        {
            AppLog.Warn($"open request ({origin}) ignored: invalid path");
            ShowToast(Loc.T("The database path is not valid."), InfoBarSeverity.Error);
            return;
        }
        if (!File.Exists(fullPath))
        {
            AppLog.Warn($"open request ({origin}) ignored: file missing");
            ShowToast(Loc.T("The database file no longer exists."), InfoBarSeverity.Error);
            return;
        }
        // MainRoot visibility is the reliable "vault is unlocked" signal here:
        // CoreClient keeps its native handle after kp_lock, so _core.IsOpen stays
        // true for a locked vault.
        bool unlocked = MainRoot.Visibility == Visibility.Visible;
        if (unlocked && string.Equals(_dbPath, fullPath, StringComparison.OrdinalIgnoreCase))
        {
            AppLog.Info($"open request ({origin}) ignored: database already open");
            ShowToast(Loc.T("That database is already open."), InfoBarSeverity.Informational);
            return;
        }
        if (unlocked)
        {
            // Opening another file means "open this instead": end the current
            // session cleanly first (all edits are already saved).
            await LockVaultAsync();
            if (MainRoot.Visibility == Visibility.Visible)
            {
                AppLog.Warn($"open request ({origin}) abandoned: the current vault " +
                            "could not be locked");
                return;
            }
        }
        if (!string.Equals(_dbPath, fullPath, StringComparison.OrdinalIgnoreCase))
        {
            _dbPath = fullPath;
            _webDavSource = false;
            _sourceWebDavUrl = null;
            Settings.LastDatabaseKind = "local";
            Settings.LastWebDavUrl = null;
            Settings.LastWebDavUsername = null;
            // A different local file must not inherit another database's sync
            // target, or a save could overwrite that remote database.
            WebDavUrl = null;
            WebDavUsername = null;
            _settingsStore.Save();
            AppLog.Info($"open request ({origin}): unlock page prefilled");
        }
        else
        {
            // Same database as the (locked) selection: just make sure the unlock
            // surface is showing it.
            AppLog.Info($"open request ({origin}): unlock page shown for the selected database");
        }
        UpdateDatabasePath();
        Unlock.ShowStatus(Loc.T("Database ready to unlock"),
            Loc.T("Enter the master password to unlock this database."),
            UnlockStatusSeverity.Informational);
        MasterPassword.Focus(FocusState.Programmatic);
    }

}
