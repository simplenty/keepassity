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

    private void CloseSettingsPage()
    {
        if (_settingsHost is null)
        {
            return;
        }
        WorkspaceHost.Children.Remove(_settingsHost);
        _settingsHost = null;
        WorkspaceFrame.Visibility = Visibility.Visible;
        SetSettingsHighlight(false);
        if (ReferenceEquals(NavView.SelectedItem, null))
        {
            RestoreGroupNavSelection();
        }
    }

    private async Task ShowSettingsAsync()
    {
        // One page at a time: the item is reachable from two events (invoked and
        // selection), and building it awaits the core, so a plain null check on
        // the finished host would let a second copy through.
        if (_settingsHost is not null || _settingsBuilding)
        {
            return;
        }
        _settingsBuilding = true;
        CloseRightPanel();
        try
        {
            // Settings is a place in the workspace, not a dialog: one entry in the
            // navigation pane and one page inside that switches between the
            // application's settings (every database) and the open database's
            // settings (only this file). Leaving works like any other place: pick
            // something in the pane; there is no "back".
            var appViewModel = new SettingsViewModel(Settings, new SettingsHost(this), LocText.Instance);
            var appPanel = new SettingsPanel(appViewModel);
            var aboutPanel = new AboutPanel(appViewModel);
            _ = ApplyAboutIconAsync(aboutPanel.AboutIconElement);

            UIElement? dbPanel = null;
            if (_core.IsOpen)
            {
                DatabaseInfoDto info = await _core.GetDatabaseInfoAsync();
                DatabaseSettingsDto kdbx = await _core.GetDatabaseSettingsAsync();
                VaultProfile profile = _profile ?? _profiles.Ensure(info.VaultUuid, info.Name, Settings);
                _profile = profile;
                long size = 0;
                if (_dbPath is not null) { try { size = new FileInfo(_dbPath).Length; } catch { } }
                var dbModel = new DatabaseSettingsViewModel(profile, info, kdbx, _dbPath ?? string.Empty, size, profile.LastSyncUnix, LocText.Instance);
                var dbSettingsPanel = new DatabaseSettingsPanel(dbModel);
                // Sync after saving and local backup retention are stored next to
                // the database file, not inside it: flipping them takes effect at
                // once, so the page has no save button for them.
                dbModel.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName is nameof(DatabaseSettingsViewModel.SyncOnSave)
                        or nameof(DatabaseSettingsViewModel.BackupRetention))
                    {
                        try
                        {
                            dbModel.ApplyToProfile();
                            _profiles.Save();
                        }
                        catch (Exception ex)
                        {
                            ShowToast(ex.Message, InfoBarSeverity.Error);
                        }
                    }
                };
                dbSettingsPanel.SaveConnectionRequested += (_, _) => SaveConnection(dbSettingsPanel);
                dbSettingsPanel.SyncNowRequested += (_, _) => _ = SyncAsync();
                dbSettingsPanel.ChangeEncryptionRequested += async (_, _) => { await ShowEncryptionAsync(); await RefreshSettingsPageAsync(); };
                dbSettingsPanel.RestoreEncryptionRequested += async (_, _) => { await RestoreSavedEncryptionAsync(); await RefreshSettingsPageAsync(); };
                dbSettingsPanel.SaveDatabaseSettingsRequested += async (_, _) => await SaveDatabaseSettingsAsync(dbModel);
                dbPanel = dbSettingsPanel;
            }

            var page = new SettingsPage(appPanel, dbPanel, aboutPanel, _settingsScope);
            // Keep the remembered scope in step with the visible tab, so a rebuild
            // after a save or an encryption change lands back on the same scope.
            page.ScopeChanged += scope => _settingsScope = scope;

            var host = new Grid { Children = { page } };
            AutomationProperties.SetAutomationId(host, "SettingsPage");
            _settingsHost = host;
            WorkspaceHost.Children.Add(host);
            WorkspaceFrame.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            _settingsBuilding = false;
        }
    }

    private async Task RefreshSettingsPageAsync()
    {
        CloseSettingsPage();
        await ShowSettingsAsync();
    }

    /// <summary>
    /// Store the WebDAV password for this database. The password is the only thing
    /// this action saves: the source is read-only and the two profile switches save
    /// themselves, so there is nothing else to commit.
    /// </summary>
    private void SaveConnection(DatabaseSettingsPanel panel)
    {
        string password = panel.WebDavPassword;
        if (password.Length == 0)
        {
            return;
        }
        string? url = _profile?.WebDavUrl;
        string? username = _profile?.WebDavUsername;
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(username))
        {
            panel.SetStatus(Loc.T("This database has no WebDAV source."));
            return;
        }
        _credentials.SavePassword(url, username, password);
        panel.ClearPassword();
        // The card sits in the middle of a long page, so the confirmation is a
        // toast: it is visible wherever the page is scrolled.
        ShowToast(Loc.T("Connection saved"), InfoBarSeverity.Success);
    }

    private async Task SaveDatabaseSettingsAsync(DatabaseSettingsViewModel model)
    {
        try
        {
            await _core.SetDatabaseSettingsAsync(model.RecycleBinEnabled, (long)Math.Round(model.HistoryMaxItems));
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, InfoBarSeverity.Error);
            return;
        }
        if (await SaveAsync(silent: true))
        {
            ShowToast(Loc.T("Saved to the database"), InfoBarSeverity.Success);
            // Reload the page so the rebuilt model starts clean again: the save
            // button and the unsaved hint are bound to that dirty flag.
            await RefreshSettingsPageAsync();
        }
    }
}
