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
    private async Task SyncAsync(bool startup = false)
    {
        if (_shutdownDrainStarted)
        {
            // The window is closing; do not start another network round.
            return;
        }
        if (!await _syncGate.WaitAsync(0))
        {
            return;
        }
        try
        {
            if (!_core.IsOpen || _dbPath is null || string.IsNullOrEmpty(_masterPassword))
            {
                // A locked vault keeps the core handle, but saving or verifying
                // remote bytes needs the master password; nothing to sync yet.
                return;
            }
            if (!IsSyncConfigured)
            {
                SetSyncStatus("Local only");
                if (!startup)
                {
                    // The explanation names the database scope, so open the
                    // settings page there instead of leaving the reader on the
                    // application tab to find it.
                    ShowToast(Loc.T("Configure WebDAV in Database settings first."), InfoBarSeverity.Informational);
                    await OpenSettingsAsync(SettingsScope.Database);
                }
                return;
            }
            string url = WebDavUrl!.Trim();
            // A settings file written by an older build could still hold a plain
            // http URL; never send Basic credentials over it (SY-03/SY-04 policy).
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? syncUri) ||
                syncUri.Scheme != Uri.UriSchemeHttps)
            {
                SetSyncStatus("WebDAV needs https");
                if (!startup)
                {
                    ShowToast(Loc.T("WebDAV sync requires an https:// URL: Basic authentication must use TLS."), InfoBarSeverity.Warning);
                }
                return;
            }
            string username = WebDavUsername!.Trim();
            string? password = _credentials.LoadPassword(url, username);
            if (password is null)
            {
                SetSyncStatus("No credentials");
                if (!startup)
                {
                    ShowToast(Loc.T("Set the WebDAV password in Database settings."), InfoBarSeverity.Warning);
                }
                return;
            }

            SetSyncStatus("Syncing…");
            using var dav = await CreateWebDavClientAsync(url, username, password);
            var options = new SyncOptions
            {
                RemoteUrl = url,
                Username = username,
                MasterPassword = _masterPassword,
            };
            // The unreadable-remote repair is an explicit one-shot choice made in
            // the dialog below; it must never be enabled by default.
            _sync.OverwriteUnreadableRemote = _repairUnreadableRemoteOnce;
            _repairUnreadableRemoteOnce = false;
            SyncReport report = await _sync.RunAsync(
                dav,
                new LiveVaultDocument(this, _dbPath),
                _core,
                options,
                update => SetSyncStatus(update.Source, update.Arguments));
            if (report.Outcome is SyncOutcome.Synced or SyncOutcome.Merged &&
                _profile is not null)
            {
                // The database page shows when the last sync completed; only a
                // run that ended in sync may record it.
                _profile.LastSyncUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                _profiles.Save();
            }
            await ShowSyncReportAsync(report, startup);
        }
        catch (WebDavException ex)
        {
            AppLog.Warn($"sync: {ex.Message}");
            SetSyncStatus(ex.Conflict ? "Conflict" : "Sync error");
            if (!startup)
            {
                ShowToast(ex.Message, InfoBarSeverity.Error);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            AppLog.Warn("webdav unreachable; working offline");
            SetSyncStatus("Offline");
            if (!startup)
            {
                ShowToast(Loc.T("WebDAV is unreachable; working offline."), InfoBarSeverity.Warning);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("sync failed", ex);
            SetSyncStatus("Sync error");
            if (!startup)
            {
                ShowToast(Loc.T("Sync failed: {0}", ex.Message), InfoBarSeverity.Error);
            }
        }
        finally
        {
            _syncGate.Release();
        }
    }

    private void MarkLocalDirty()
    {
        if (_dbPath is null || !IsSyncConfigured)
        {
            return;
        }
        // The dirty marker is a hint, not part of the save: a sidecar write
        // failure must not turn a successful save into a reported failure.
        try
        {
            SyncState state = _syncStates.Load(WebDavUrl!.Trim(),
                WebDavUsername!.Trim(), _dbPath);
            state.LocalDirty = true;
            _syncStates.Save(WebDavUrl!.Trim(), WebDavUsername!.Trim(),
                _dbPath, state);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"could not record the dirty sync state: {ex.Message}");
        }
        SetSyncStatus("Not synced");
    }
}
