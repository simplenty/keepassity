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

    /// <summary>
    /// Three-way merge through a second core handle, so the open window's model
    /// is untouched until the merged bytes replace the file. The sync
    /// coordinator reaches this through <see cref="IVaultDocument.MergeRemoteAsync"/>.
    /// </summary>
    internal async Task<SyncMergeResult> ProbeMergeAsync(byte[] remote)
    {
        using var probe = new CoreClient();
        await probe.OpenAsync(_dbPath!, _masterPassword!);
        try
        {
            return await probe.SyncMergeAsync(remote);
        }
        finally
        {
            await probe.LockAsync();
        }
    }

    /// <summary>
    /// Reopen the core and refresh the UI from the file just written. The sync
    /// coordinator's <see cref="IVaultDocument.ReloadAsync"/> adapter calls this.
    /// </summary>
    internal async Task ReopenFromLocalAsync()
    {
        if (_dbPath is null || string.IsNullOrEmpty(_masterPassword))
        {
            return;
        }
        await _core.OpenAsync(_dbPath, _masterPassword);
        // Stay in the group the user is looking at; ReloadVaultAsync keeps the
        // selected row and restores the wheel position.
        await ReloadVaultAsync(_currentFull?.Uuid);
    }

    /// <summary>
    /// Durable, gated read of the open database bytes for the sync coordinator.
    /// The read holds the same gate as saves, so a concurrent replace cannot hit
    /// a sharing violation and sync always hashes a complete database.
    /// </summary>
    internal async Task<byte[]> ReadLocalBytesAsync(string path)
    {
        if (_dbPath is null ||
            !string.Equals(Path.GetFullPath(path), Path.GetFullPath(_dbPath),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "a sync read may only read the database that is currently open");
        }
        return await _vault.ReadBytesAsync();
    }

    /// <summary>
    /// Durable, gated write of database bytes (sync merge/download). The sync
    /// coordinator's <see cref="IVaultDocument.ReplaceAsync"/> adapter calls this;
    /// it only accepts the open vault and refuses when the file changed outside
    /// the application.
    /// </summary>
    internal async Task WriteLocalBytesAsync(string path, byte[] bytes)
    {
        if (_dbPath is null ||
            !string.Equals(Path.GetFullPath(path), Path.GetFullPath(_dbPath),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "a sync write may only replace the database that is currently open");
        }
        if (!_core.IsOpen)
        {
            // The window locked while a sync was still in its download/merge
            // phase. The verified bytes can wait for the next unlock; replacing
            // the file now would change the database under a locked vault.
            throw new InvalidOperationException(
                Loc.T("The vault is locked; sync cannot replace it."));
        }
        try
        {
            await _vault.ReplaceAsync(bytes, BackupRetention, "sync");
        }
        catch (CoreException ex) when (ex.Code == "VaultChanged")
        {
            throw new InvalidOperationException(Loc.T(
                "The database was changed outside Keepassity. Reopen it before " +
                "saving; nothing was overwritten."));
        }
    }
}
