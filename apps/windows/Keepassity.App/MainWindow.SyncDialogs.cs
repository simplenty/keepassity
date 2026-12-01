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

    private async Task<SyncConflictChoice> ShowConflictDialogAsync(SyncConflictContext context)
    {
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock
        {
            Text = Loc.TLong("Dialog.ConflictBody",
                "Local and remote both changed. Conflict copies have been saved before " +
                "asking what to do."),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
        });
        panel.Children.Add(new TextBlock
        {
            Text = Loc.T("Local copy: {0}", Path.GetFileName(context.LocalCopy)) + "\n" +
                   Loc.T("Remote copy: {0}", Path.GetFileName(context.RemoteCopy)),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });
        if (context.Conflicts.Count > 0)
        {
            var lines = context.Conflicts.Take(6).Select(conflict =>
            {
                string fields = conflict.Fields.Count == 0
                    ? Loc.T("entry changed on both sides")
                    : string.Join(", ", conflict.Fields);
                return $"• {conflict.Kind}: {fields}";
            });
            panel.Children.Add(new TextBlock
            {
                Text = string.Join("\n", lines),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
            });
        }

        SyncConflictChoice choice = SyncConflictChoice.Cancel;
        var keepBoth = new Button
        {
            Content = Loc.T("Keep both (recommended)"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
        };
        var keepLocal = new Button
        {
            Content = Loc.T("Keep local"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var keepRemote = new Button
        {
            Content = Loc.T("Keep remote"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var cancel = new Button
        {
            Content = Loc.T("Cancel and keep both files untouched"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        panel.Children.Add(keepBoth);
        panel.Children.Add(keepLocal);
        panel.Children.Add(keepRemote);
        panel.Children.Add(cancel);
        var dialog = new ContentDialog
        {
            Title = Loc.T("Sync conflict"),
            Content = panel,
            XamlRoot = Root.XamlRoot,
        };
        keepBoth.Click += (_, _) =>
        {
            choice = SyncConflictChoice.KeepBoth;
            dialog.Hide();
        };
        keepLocal.Click += (_, _) =>
        {
            choice = SyncConflictChoice.KeepLocal;
            dialog.Hide();
        };
        keepRemote.Click += (_, _) =>
        {
            choice = SyncConflictChoice.KeepRemote;
            dialog.Hide();
        };
        cancel.Click += (_, _) =>
        {
            choice = SyncConflictChoice.Cancel;
            dialog.Hide();
        };
        dialog.Opened += (_, _) => keepBoth.Focus(FocusState.Programmatic);
        await dialog.ShowAsync();
        return choice;
    }

    /// <summary>
    /// Turn the coordinator's report into the localized follow-up the user sees.
    /// The status line was already reported through the progress callback; this is
    /// only the toast, including the conflict copy names.
    /// </summary>
    private async Task ShowSyncReportAsync(SyncReport report, bool startup)
    {
        if (report.Notice == SyncNotice.None)
        {
            if (report.Outcome == SyncOutcome.Offline && !startup)
            {
                ShowToast(Loc.T("Sync skipped: {0}", report.Reason),
                    InfoBarSeverity.Warning);
            }
            return;
        }
        string copies = Loc.T("local: {0}; remote: {1}",
            Path.GetFileName(report.LocalCopy ?? string.Empty),
            Path.GetFileName(report.RemoteCopy ?? string.Empty));
        switch (report.Notice)
        {
            case SyncNotice.Downloaded:
                ShowToast(Loc.T("Downloaded remote changes"), InfoBarSeverity.Success);
                break;
            case SyncNotice.MergedAutomatically:
                ShowToast(Loc.T("Merged remote changes automatically ({0}).", copies),
                    InfoBarSeverity.Success);
                break;
            case SyncNotice.MergedKeptBoth:
                ShowToast(Loc.T("Kept both versions; merged and uploaded ({0}).", copies),
                    InfoBarSeverity.Success);
                break;
            case SyncNotice.KeptLocal:
                ShowToast(Loc.T("Kept local version; remote copy was saved."),
                    InfoBarSeverity.Success);
                break;
            case SyncNotice.KeptRemote:
                ShowToast(Loc.T("Kept remote version; local copy was saved."),
                    InfoBarSeverity.Success);
                break;
            case SyncNotice.ConflictPaused:
                ShowToast(Loc.T("Sync paused. Local and remote are unchanged; conflict copies were saved."),
                    InfoBarSeverity.Warning);
                break;
            case SyncNotice.MergedRemoteChanged:
                ShowToast(Loc.T("Remote changed again; merged locally, will retry next sync."),
                    InfoBarSeverity.Warning);
                break;
            case SyncNotice.KeptLocalRemoteChanged:
                ShowToast(Loc.T("Remote changed again; local version kept, will retry next sync."),
                    InfoBarSeverity.Warning);
                break;
            case SyncNotice.LocalChangedWhileSyncing:
                ShowToast(Loc.T("The vault changed while syncing; the sync paused and " +
                                "nothing was overwritten."),
                    InfoBarSeverity.Warning);
                break;
            case SyncNotice.RemoteUnreadable:
                ShowToast(report.RemoteCopy is null
                        ? Loc.T("The remote database cannot be opened with this password; " +
                                "the local copy was kept.")
                        : Loc.T("The remote database cannot be opened with this password; " +
                                "the local copy was kept and the unreadable remote was " +
                                "saved as {0}.", Path.GetFileName(report.RemoteCopy)),
                    InfoBarSeverity.Warning);
                if (!startup && await ShowRemoteRepairDialogAsync())
                {
                    _repairUnreadableRemoteOnce = true;
                    // The current run still holds the sync gate; retry after it ends.
                    DispatcherQueue.TryEnqueue(() => _ = SyncAsync());
                }
                break;
            case SyncNotice.RemoteRepaired:
                ShowToast(report.RemoteCopy is null
                        ? Loc.T("The remote copy was unreadable; it has been replaced with " +
                                "the local copy.")
                        : Loc.T("The remote copy was unreadable; it has been replaced with " +
                                "the local copy (saved as {0}).",
                            Path.GetFileName(report.RemoteCopy)),
                    InfoBarSeverity.Success);
                break;
            case SyncNotice.RemoteUnreadableRemoteChanged:
                ShowToast(Loc.T("Remote changed again while repairing; will retry next sync."),
                    InfoBarSeverity.Warning);
                break;
        }
    }

    /// <summary>
    /// Ask before replacing an unreadable remote copy. The dialog is marshalled to
    /// the UI thread because sync reporting may resume on a worker thread.
    /// </summary>
    private Task<bool> ShowRemoteRepairDialogAsync()
    {
        var completion = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                var dialog = new ContentDialog
                {
                    Title = Loc.T("Remote database unreadable"),
                    Content = Loc.T("The remote database cannot be opened with the current " +
                                    "password. It may be corrupt, or it may be a valid " +
                                    "database protected by a different master password from " +
                                    "another device. Replace it with the local copy? The " +
                                    "unreadable remote file will be overwritten (a local copy " +
                                    "of it is kept)."),
                    PrimaryButtonText = Loc.T("Replace remote with local copy"),
                    CloseButtonText = Loc.T("Cancel"),
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = Root.XamlRoot,
                };
                ContentDialogResult result = await dialog.ShowAsync();
                completion.TrySetResult(result == ContentDialogResult.Primary);
            }
            catch (Exception ex)
            {
                AppLog.Warn($"remote repair dialog failed: {ex.Message}");
                completion.TrySetResult(false);
            }
        });
        return completion.Task;
    }

    private async Task ShowBackupsAsync()
    {
        if (_dbPath is null || _core.IsOpen == false)
        {
            return;
        }
        List<BackupEntry> backups = BackupService.ListBackups(_dbPath);
        if (backups.Count == 0)
        {
            ShowToast(Loc.T("No backups yet. They are created before each save."), InfoBarSeverity.Informational);
            return;
        }
        var choices = new ComboBox
        {
            Header = Loc.T("Backup"),
            ItemsSource = backups,
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock
        {
            Text = Loc.T("Restoring backs up the current database first. Keeping {0} copies.", BackupRetention),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });
        content.Children.Add(choices);
        if (await ShowDetailPanelAsync(Loc.T("Restore backup"), content, Loc.T("Restore"),
                primaryGlyph: "\uE777") !=
                RightPanelResult.Primary ||
            choices.SelectedItem is not BackupEntry selected)
        {
            return;
        }
        if (string.IsNullOrEmpty(_masterPassword))
        {
            ShowToast(Loc.T("Unlock the vault before restoring a backup."), InfoBarSeverity.Warning);
            return;
        }
        try
        {
            byte[] selectedBytes = await File.ReadAllBytesAsync(selected.Path);
            // Verify the exact bytes that will be restored. Opening the backup
            // path in a probe would verify whatever the file holds at that
            // moment, which may no longer be the snapshot read above.
            await _core.VerifyAsync(selectedBytes, _masterPassword);
            if (!await SaveAsync(silent: true, syncAfterSave: false))
            {
                // Restoring replaces the file; never continue when the current
                // state could not be written to disk first.
                return;
            }
            // The session keeps the write gate across the restore and the core
            // reopen, so a concurrent sync write cannot land in between.
            await _vault.RestoreAsync(selectedBytes, BackupRetention,
                ReopenFromLocalAsync);
            MarkLocalDirty();
            ShowToast(Loc.T("Backup restored"), InfoBarSeverity.Success);
            if (IsSyncConfigured)
            {
                _ = SyncAsync();
            }
        }
        catch (CoreException ex) when (ex.Code == "VaultChanged")
        {
            ShowToast(Loc.T("The database was changed outside Keepassity. Reopen it " +
                            "before saving; nothing was overwritten."),
                InfoBarSeverity.Error);
        }
        catch (Exception ex)
        {
            ShowToast(Loc.T("Restore failed: {0}", ex.Message), InfoBarSeverity.Error);
        }
    }

}
