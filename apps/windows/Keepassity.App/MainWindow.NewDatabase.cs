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

    private async void NewDatabaseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }
        var nameBox = new TextBox
        {
            Header = Loc.T("Database name"),
            Text = "keepassity",
        };
        var targetChoices = new RadioButtons
        {
            Header = Loc.T("Save to"),
            ItemsSource = new[] { Loc.T("Local file"), "WebDAV" },
            SelectedIndex = 0,
        };
        var pathBox = new TextBox
        {
            Header = Loc.T("Save as"),
            Text = DefaultNewDatabasePath(),
        };
        var browse = new Button
        {
            Content = Loc.T("Browse…"),
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(8, 0, 0, 0),
        };
        var pathRow = new Grid();
        pathRow.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(1, GridUnitType.Star),
        });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = GridLength.Auto,
        });
        Grid.SetColumn(pathBox, 0);
        Grid.SetColumn(browse, 1);
        pathRow.Children.Add(pathBox);
        pathRow.Children.Add(browse);
        var localPanel = new StackPanel { Spacing = 12 };
        localPanel.Children.Add(pathRow);
        var urlBox = new TextBox
        {
            Header = Loc.T("WebDAV file URL"),
            Text = Settings.LastWebDavUrl ?? WebDavUrl ?? string.Empty,
            PlaceholderText = "https://dav.jianguoyun.com/dav/keepassity/Keywords.kdbx",
        };
        var userBox = new TextBox
        {
            Header = Loc.T("WebDAV username"),
            Text = Settings.LastWebDavUsername ?? WebDavUsername ?? string.Empty,
        };
        var remotePasswordBox = new PasswordBox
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
        var webdavPanel = new StackPanel { Spacing = 12, Visibility = Visibility.Collapsed };
        webdavPanel.Children.Add(urlBox);
        webdavPanel.Children.Add(userBox);
        webdavPanel.Children.Add(remotePasswordBox);
        webdavPanel.Children.Add(rememberBox);
        webdavPanel.Children.Add(new TextBlock
        {
            Text = Loc.TLong("Dialog.NewDatabaseWebDavBody",
                "The new database is uploaded to this URL first. An existing remote " +
                "file is never overwritten."),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"],
        });
        var passwordBox = new PasswordBox
        {
            Header = Loc.T("Master password"),
            PasswordRevealMode = PasswordRevealMode.Peek,
        };
        var confirmBox = new PasswordBox
        {
            Header = Loc.T("Confirm master password"),
            PasswordRevealMode = PasswordRevealMode.Peek,
        };
        var errorText = new TextBlock
        {
            Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(nameBox);
        content.Children.Add(targetChoices);
        content.Children.Add(localPanel);
        content.Children.Add(webdavPanel);
        content.Children.Add(passwordBox);
        content.Children.Add(confirmBox);
        content.Children.Add(errorText);
        content.Children.Add(new TextBlock
        {
            Text = Loc.TLong("Dialog.NewDatabaseBody",
                "Creates an empty KDBX 4.0 database with a General group. " +
                "The master password is not stored."),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"],
        });
        var dialog = new ContentDialog
        {
            Title = Loc.T("New database"),
            Content = content,
            PrimaryButtonText = Loc.T("Create"),
            CloseButtonText = Loc.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Root.XamlRoot,
        };
        targetChoices.SelectionChanged += (_, _) =>
        {
            bool webdav = targetChoices.SelectedIndex == 1;
            localPanel.Visibility = webdav ? Visibility.Collapsed : Visibility.Visible;
            webdavPanel.Visibility = webdav ? Visibility.Visible : Visibility.Collapsed;
        };
        browse.Click += async (_, _) =>
        {
            var picker = new FolderPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            };
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker,
                WinRT.Interop.WindowNative.GetWindowHandle(this));
            StorageFolder? folder = await picker.PickSingleFolderAsync();
            if (folder is null)
            {
                return;
            }
            string stem = string.IsNullOrWhiteSpace(nameBox.Text) ? "keepassity" : nameBox.Text.Trim();
            pathBox.Text = Path.Combine(folder.Path, stem + ".kdbx");
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            string error = ValidateNewDatabaseNameAndPassword(nameBox.Text,
                passwordBox.Password, confirmBox.Password);
            if (error.Length == 0 && targetChoices.SelectedIndex == 0)
            {
                error = ValidateLocalDatabasePath(pathBox.Text);
            }
            if (error.Length == 0 && targetChoices.SelectedIndex == 1)
            {
                string url = urlBox.Text.Trim();
                string username = userBox.Text.Trim();
                if (!IsWebDavUrl(url))
                {
                    error = Loc.T("Enter an absolute http(s) URL for the new database.");
                }
                else if (username.Length == 0)
                {
                    error = Loc.T("Enter the WebDAV username.");
                }
                else if (remotePasswordBox.Password.Length == 0 &&
                         _credentials.LoadPassword(url, username) is null)
                {
                    error = Loc.T("Enter the WebDAV password (or use a URL whose credential is stored).");
                }
            }
            if (error.Length == 0)
            {
                return;
            }
            args.Cancel = true;
            errorText.Text = error;
            errorText.Visibility = Visibility.Visible;
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }
        string databaseName = nameBox.Text.Trim();
        string password = passwordBox.Password;
        bool useWebDav = targetChoices.SelectedIndex == 1;
        string path = string.Empty;
        if (ValidateNewDatabaseNameAndPassword(databaseName, password,
                confirmBox.Password).Length > 0)
        {
            return;
        }
        if (!useWebDav)
        {
            try
            {
                path = Path.GetFullPath(pathBox.Text.Trim());
            }
            catch
            {
                return;
            }
            if (ValidateLocalDatabasePath(path).Length > 0)
            {
                return;
            }
        }
        string remoteUrl = urlBox.Text.Trim();
        string remoteUsername = userBox.Text.Trim();
        string remotePassword = remotePasswordBox.Password.Length > 0
            ? remotePasswordBox.Password
            : _credentials.LoadPassword(remoteUrl, remoteUsername) ?? string.Empty;
        bool rememberPassword = rememberBox.IsChecked == true;

        _busy = true;
        SetUnlockControlsEnabled(false);
        Unlock.ClearStatus();
        try
        {
            byte[] bytes = await _core.CreateDatabaseAsync(databaseName, password);
            if (useWebDav)
            {
                string workingPath = RemoteDatabaseStore.PathFor(remoteUrl, remoteUsername);
                // Claim the local working copy before creating the remote file:
                // when another window owns this path, no database may be created
                // on the server that this window then cannot open.
                if (!TryAcquireVaultLock(workingPath))
                {
                    throw new InvalidOperationException(Loc.T(
                        "The database is open in another Keepassity window. " +
                        "Close it there first."));
                }
                string? etag;
                using (var dav = await CreateWebDavClientAsync(remoteUrl, remoteUsername, remotePassword))
                {
                    try
                    {
                        etag = await dav.UploadAsync(bytes, ifMatch: null);
                    }
                    catch (WebDavException ex) when (ex.Conflict)
                    {
                        throw new InvalidOperationException(Loc.T(
                            "The remote file already exists. Choose another URL or open it " +
                            "from WebDAV."));
                    }
                }
                if (rememberPassword)
                {
                    _credentials.SavePassword(remoteUrl, remoteUsername, remotePassword);
                }
                // The remote file exists now; the local working copy must be
                // durable and carry a clean baseline, so it goes through the
                // same write ordering as a save instead of a direct file write.
                await _newDatabase.CommitRemoteAsync(remoteUrl, remoteUsername, bytes, etag,
                    BackupRetention);
                ApplyWebDavSource(remoteUrl, remoteUsername, workingPath);
                RememberVaultFingerprint(workingPath);
                await _core.OpenAsync(workingPath, password);
                _masterPassword = password;
                _selectedGroupUuid = null;
                await ReloadVaultAsync(null);
                UpdateDatabasePath();
                RememberRecentDatabase();
                ShowMain();
                MasterPassword.Password = string.Empty;
                SetSyncStatus("Synced");
                ShowToast(Loc.T("Database created on WebDAV"), InfoBarSeverity.Success);
            }
            else
            {
                if (File.Exists(path))
                {
                    throw new InvalidOperationException(
                        Loc.T("That file already exists. Choose another path."));
                }
                if (!TryAcquireVaultLock(path))
                {
                    throw new InvalidOperationException(Loc.T(
                        "The database is open in another Keepassity window. " +
                        "Close it there first."));
                }
                // Flushed temporary + create-only move: the file is either the
                // complete new database or it does not exist yet.
                _newDatabase.CreateLocal(path, bytes);
                _dbPath = path;
                _webDavSource = false;
                _sourceWebDavUrl = null;
                RememberVaultFingerprint(path);
                await _core.OpenAsync(path, password);
                _masterPassword = password;
                _selectedGroupUuid = null;
                Settings.LastDatabaseKind = "local";
                Settings.LastWebDavUrl = null;
                Settings.LastWebDavUsername = null;
                Settings.LastDatabasePath = path;
                // A brand-new database starts without a sync target; carrying over
                // the previous WebDAV URL could overwrite that remote file.
                WebDavUrl = null;
                WebDavUsername = null;
                _settingsStore.Save();
                await ReloadVaultAsync(null);
                UpdateDatabasePath();
                RememberRecentDatabase();
                ShowMain();
                MasterPassword.Password = string.Empty;
                SetSyncStatus("Local only");
                ShowToast(Loc.T("Database created"), InfoBarSeverity.Success);
            }
        }
        catch (Exception ex)
        {
            Unlock.ShowStatus(Loc.T("Cannot create database"), ex.Message,
                UnlockStatusSeverity.Error, recovery: true);
        }
        finally
        {
            _busy = false;
            SetUnlockControlsEnabled(true);
            passwordBox.Password = string.Empty;
            confirmBox.Password = string.Empty;
            remotePasswordBox.Password = string.Empty;
        }
    }

    private static string ValidateNewDatabaseNameAndPassword(string name, string password,
        string confirm)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Loc.T("Enter a database name.");
        }
        if (password.Length == 0)
        {
            return Loc.T("Enter a master password.");
        }
        if (password != confirm)
        {
            return Loc.T("The master passwords do not match.");
        }
        return string.Empty;
    }

    private static string ValidateLocalDatabasePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Loc.T("Choose where to save the database.");
        }
        if (!path.EndsWith(".kdbx", StringComparison.OrdinalIgnoreCase))
        {
            return Loc.T("The file name must end in .kdbx.");
        }
        return string.Empty;
    }
    private static string DefaultNewDatabasePath()
    {
        string directory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrEmpty(directory))
        {
            directory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }
        string path = Path.Combine(directory, "keepassity.kdbx");
        int suffix = 2;
        while (File.Exists(path))
        {
            path = Path.Combine(directory, $"keepassity-{suffix++}.kdbx");
        }
        return path;
    }
}
