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

    private async void OpenFromWebDavButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }
        string initialUrl = Settings.LastWebDavUrl ?? WebDavUrl ?? string.Empty;
        string initialUsername = Settings.LastWebDavUsername ?? WebDavUsername
            ?? string.Empty;
        var urlBox = new TextBox
        {
            Header = Loc.T("WebDAV file URL"),
            Text = initialUrl,
            PlaceholderText = "https://dav.jianguoyun.com/dav/keepassity/Keywords.kdbx",
        };
        var userBox = new TextBox
        {
            Header = Loc.T("WebDAV username"),
            Text = initialUsername,
        };
        var passwordBox = new PasswordBox
        {
            Header = Loc.T("WebDAV password"),
            PasswordRevealMode = PasswordRevealMode.Peek,
            PlaceholderText = Loc.T("Leave blank to use the stored password"),
        };
        var rememberBox = new CheckBox
        {
            Content = Loc.T("Remember password with Windows DPAPI"),
            IsChecked = true,
        };
        var errorText = new TextBlock
        {
            Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        // SY-09: server presets that fill in the URL shape of the common
        // self-hosted WebDAV endpoints.
        var preset = new ComboBox
        {
            Header = Loc.T("Server preset"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        preset.Items.Add(Loc.T("Custom / paste a URL"));
        preset.Items.Add("Nextcloud / ownCloud");
        preset.Items.Add("Synology WebDAV");
        preset.Items.Add("Jianguoyun (Nutstore)");
        preset.SelectedIndex = 0;
        preset.SelectionChanged += (_, _) =>
        {
            string? template = preset.SelectedIndex switch
            {
                1 => "https://your-server/remote.php/dav/files/your-user/keepassity/Keywords.kdbx",
                2 => "https://your-server:5006/keepassity/Keywords.kdbx",
                3 => "https://dav.jianguoyun.com/dav/keepassity/Keywords.kdbx",
                _ => null,
            };
            if (template is null)
            {
                return;
            }
            urlBox.Text = template;
            urlBox.SelectionStart = urlBox.Text.Length;
            urlBox.Focus(FocusState.Programmatic);
        };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(preset);
        content.Children.Add(urlBox);
        content.Children.Add(userBox);
        content.Children.Add(passwordBox);
        content.Children.Add(rememberBox);
        content.Children.Add(errorText);
        content.Children.Add(new TextBlock
        {
            Text = Loc.TLong("Dialog.WebDavOpenBody",
                "The .kdbx file is downloaded to an encrypted local working copy. " +
                "Saves sync back to this URL; conflicts never overwrite silently. " +
                "Nextcloud/ownCloud accounts with two-factor authentication need an " +
                "app password, not the account password."),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"],
        });
        var dialog = new ContentDialog
        {
            Title = Loc.T("Open from WebDAV"),
            Content = content,
            PrimaryButtonText = Loc.T("Open"),
            CloseButtonText = Loc.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Root.XamlRoot,
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            string url = urlBox.Text.Trim();
            string username = userBox.Text.Trim();
            string? error = null;
            if (!IsWebDavUrl(url))
            {
                error = Loc.T("Enter an https:// URL that points to the .kdbx file (Basic authentication requires TLS).");
            }
            else if (username.Length == 0)
            {
                error = Loc.T("Enter the WebDAV username.");
            }
            else if (passwordBox.Password.Length == 0 &&
                     _credentials.LoadPassword(url, username) is null)
            {
                error = Loc.T("Enter the WebDAV password (or use a URL whose credential is stored).");
            }
            if (error is null)
            {
                return;
            }
            errorText.Text = error;
            errorText.Visibility = Visibility.Visible;
            args.Cancel = true;
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }
        string remoteUrl = urlBox.Text.Trim();
        string remoteUsername = userBox.Text.Trim();
        string remotePassword = passwordBox.Password.Length > 0
            ? passwordBox.Password
            : _credentials.LoadPassword(remoteUrl, remoteUsername) ?? string.Empty;
        bool rememberPassword = rememberBox.IsChecked == true;
        if (remotePassword.Length == 0)
        {
            ShowUnlockError(Loc.T("Cannot open database"), Loc.T("Enter the WebDAV password."));
            return;
        }

        _busy = true;
        SetUnlockControlsEnabled(false);
        Unlock.ClearStatus();
        try
        {
            // Never overwrite a working copy that still holds unsynced edits:
            // open it now and let the normal sync/merge path reconcile after unlock.
            string workingPath = RemoteDatabaseStore.PathFor(remoteUrl, remoteUsername);
            SyncState pendingState = _syncStates.Load(remoteUrl, remoteUsername, workingPath);
            if (File.Exists(workingPath) && pendingState.LocalDirty)
            {
                ClearPendingRemoteDownload();
                if (!TryAcquireVaultLock(workingPath))
                {
                    ShowUnlockError(Loc.T("Cannot open database"),
                        Loc.T("The database is open in another Keepassity window. " +
                              "Close it there first."));
                    return;
                }
                if (rememberPassword)
                {
                    try
                    {
                        _credentials.SavePassword(remoteUrl, remoteUsername, remotePassword);
                    }
                    catch
                    {
                        // The pending-change path must not fail on credential storage.
                    }
                }
                ApplyWebDavSource(remoteUrl, remoteUsername, workingPath);
                Unlock.ShowStatus(Loc.T("Unsynced local changes"),
                    Loc.TLong("Unlock.UnsyncedChangesBody",
                        "The local working copy has changes that were not " +
                        "uploaded yet. Opening it; conflicts will be handled " +
                        "after unlock."),
                    UnlockStatusSeverity.Warning);
                MasterPassword.Focus(FocusState.Programmatic);
                return;
            }
            // Download into memory only. The working copy is replaced when the
            // master password opens these exact bytes (RemoteVaultOpener), so a
            // corrupted download or a wrong file can never clobber the vault.
            PendingRemoteDatabase pending;
            using (var dav = await CreateWebDavClientAsync(remoteUrl, remoteUsername, remotePassword))
            {
                pending = await _remoteOpener.DownloadAsync(dav, remoteUrl, remoteUsername,
                    BackupRetention);
            }
            if (rememberPassword)
            {
                _credentials.SavePassword(remoteUrl, remoteUsername, remotePassword);
            }
            if (!TryAcquireVaultLock(pending.WorkingCopyPath))
            {
                ShowUnlockError(Loc.T("Cannot open database"),
                    Loc.T("The database is open in another Keepassity window. " +
                          "Close it there first."));
                return;
            }
            ApplyWebDavSource(remoteUrl, remoteUsername, pending.WorkingCopyPath);
            _pendingRemoteDownload = pending;
            Unlock.SetPendingRemote(pending);
            Unlock.ShowStatus(Loc.T("Downloaded from WebDAV"),
                Loc.T("Enter the master password to unlock. Saves will sync back to this file."),
                UnlockStatusSeverity.Success);
            MasterPassword.Focus(FocusState.Programmatic);
        }
        catch (WebDavException ex) when (ex.StatusCode == 404)
        {
            ShowUnlockError(Loc.T("Cannot open database"),
                Loc.T("The remote database file was not found. Check the WebDAV file URL."));
        }
        catch (WebDavException ex)
        {
            ShowUnlockError(Loc.T("Cannot open database"), ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            ClearPendingRemoteDownload();
            string workingPath = RemoteDatabaseStore.PathFor(remoteUrl, remoteUsername);
            if (File.Exists(workingPath))
            {
                if (!TryAcquireVaultLock(workingPath))
                {
                    ShowUnlockError(Loc.T("Cannot open database"),
                        Loc.T("The database is open in another Keepassity window. " +
                              "Close it there first."));
                    return;
                }
                if (rememberPassword)
                {
                    try
                    {
                        _credentials.SavePassword(remoteUrl, remoteUsername, remotePassword);
                    }
                    catch
                    {
                        // Offline fallback must not fail because of credential storage.
                    }
                }
                ApplyWebDavSource(remoteUrl, remoteUsername, workingPath);
                Unlock.ShowStatus(Loc.T("WebDAV unreachable"),
                    Loc.T("Opening the local working copy. Changes will sync when the network is back."),
                    UnlockStatusSeverity.Warning);
                MasterPassword.Focus(FocusState.Programmatic);
            }
            else
            {
                ShowUnlockError(Loc.T("Cannot open database"), ex.Message);
            }
        }
        catch (Exception ex)
        {
                ShowUnlockError(Loc.T("Cannot open database"), ex.Message);
        }
        finally
        {
            _busy = false;
            SetUnlockControlsEnabled(true);
        }
    }

    /// <summary>
    /// WebDAV URLs must use HTTPS: the password travels with Basic
    /// authentication, which must never cross a plain-text connection.
    /// </summary>
    private static bool IsWebDavUrl(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
           uri.Scheme == Uri.UriSchemeHttps;

    /// <summary>
    /// Forget a downloaded WebDAV database that has not been promoted yet (the
    /// user switched database, went offline, or the dialog was reopened).
    /// </summary>
    private void ClearPendingRemoteDownload()
    {
        _pendingRemoteDownload = null;
        Unlock.SetPendingRemote(null);
    }

    private void ApplyWebDavSource(string url, string username, string workingPath)
    {
        _dbPath = workingPath;
        _webDavSource = true;
        _sourceWebDavUrl = url;
        // Record the remote source for a working copy opened directly (without a
        // fresh download), so stale cache entries can be pruned safely later.
        RemoteDatabaseStore.WriteMetadata(url, username);
        Settings.LastDatabaseKind = "webdav";
        Settings.LastWebDavUrl = url;
        Settings.LastWebDavUsername = username;
        Settings.LastDatabasePath = workingPath;
        WebDavUrl = url;
        WebDavUsername = username;
        _settingsStore.Save();
        UpdateDatabasePath();
        RememberRecentDatabase();
    }

    private void ShowUnlockError(string title, string message)
    {
        Unlock.ShowStatus(title, message, UnlockStatusSeverity.Error, recovery: true);
        ShowUnlockFailureActions();
        Announce(Loc.T("{0}: {1}", title, message));
    }

    private void SetUnlockControlsEnabled(bool enabled)
    {
        Unlock.SetBusy(!enabled);
        ChooseDatabaseButton.IsEnabled = enabled;
        OpenFromWebDavButton.IsEnabled = enabled;
        NewDatabaseButton.IsEnabled = enabled;
    }

    // x:Bind functions keep view-only conversions (bool -> Visibility, view
    // model severity -> WinUI enum) in the view instead of leaking UI types
    // into the view model.
    private Visibility ToVisibility(bool visible)
        => visible ? Visibility.Visible : Visibility.Collapsed;

    private InfoBarSeverity ToInfoBarSeverity(UnlockStatusSeverity severity) => severity switch
    {
        UnlockStatusSeverity.Success => InfoBarSeverity.Success,
        UnlockStatusSeverity.Warning => InfoBarSeverity.Warning,
        UnlockStatusSeverity.Error => InfoBarSeverity.Error,
        _ => InfoBarSeverity.Informational,
    };
}
