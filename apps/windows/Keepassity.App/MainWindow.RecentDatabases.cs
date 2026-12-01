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

    // ------------------------------------------------- recent databases

    private void RememberRecentDatabase()
    {
        if (_dbPath is null)
        {
            return;
        }
        (string kind, string? url, string? username) = RecentDatabaseList.RememberArguments(
            _webDavSource, _sourceWebDavUrl, WebDavUsername);
        _recentDatabases.Remember(_dbPath, kind, url, username);
        RefreshRecentDatabaseList();
    }

    private void RefreshRecentDatabaseList()
    {
        RecentDatabasesPanel.Children.Clear();
        IReadOnlyList<RecentDatabaseEntry> entries = _recentDatabases.Entries;
        foreach (RecentDatabaseEntry entry in entries)
        {
            var content = new StackPanel { Spacing = 2 };
            content.Children.Add(new TextBlock
            {
                Text = entry.DisplayName,
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            string secondary = RecentDatabaseList.SecondaryText(entry);
            content.Children.Add(new TextBlock
            {
                Text = secondary,
                FontSize = 10,
                MaxWidth = 320,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"],
            });
            var button = new Button
            {
                Content = content,
                Style = (Style)Root.Resources["ToolbarButton"],
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 8, 12, 8),
            };
            AutomationProperties.SetName(button,
                Loc.T("Open recent database {0}", entry.DisplayName));
            AutomationProperties.SetHelpText(button, secondary);
            button.Click += (_, _) => SelectRecentDatabase(entry);
            var menu = new MenuFlyout();
            var remove = new MenuFlyoutItem { Text = Loc.T("Remove from recent list") };
            remove.Click += (_, _) =>
            {
                _recentDatabases.Remove(entry.Path);
                RefreshRecentDatabaseList();
            };
            menu.Items.Add(remove);
            button.ContextFlyout = menu;
            RecentDatabasesPanel.Children.Add(button);
        }
        // The start page gets the list; when a database is already selected the
        // unlock form takes its place.
        RecentDatabasesSection.Visibility = RecentDatabaseList.SectionVisible(
            _dbPath is null, entries.Count)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void SelectRecentDatabase(RecentDatabaseEntry entry)
    {
        if (_busy)
        {
            return;
        }
        if (!File.Exists(entry.Path))
        {
            Unlock.ShowStatus(Loc.T("Database file not found"),
                Loc.TLong("Unlock.DatabaseMissingBody",
                    "The database file is no longer at this path. It may have " +
                    "moved or be on a drive that is not connected. Use " +
                    "\"Open local file…\" to locate it again."),
                UnlockStatusSeverity.Warning);
            AppLog.Warn("recent database path is missing");
            return;
        }
        bool webDav = RecentDatabaseList.IsWebDavEntry(entry);
        _dbPath = entry.Path;
        _webDavSource = webDav;
        _sourceWebDavUrl = webDav ? entry.WebDavUrl : null;
        Settings.LastDatabasePath = entry.Path;
        Settings.LastDatabaseKind = webDav ? "webdav" : "local";
        Settings.LastWebDavUrl = webDav ? entry.WebDavUrl : null;
        Settings.LastWebDavUsername = webDav ? entry.WebDavUsername : null;
        // Keep the sync target consistent with the selected database: a local
        // file must never inherit another database's WebDAV target.
        WebDavUrl = webDav ? entry.WebDavUrl : null;
        WebDavUsername = webDav ? entry.WebDavUsername : null;
        _settingsStore.Save();
        Unlock.ClearStatus();
        UpdateDatabasePath();
        MasterPassword.Focus(FocusState.Programmatic);
    }
}
