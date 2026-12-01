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
    // ------------------------------------------------------ keyboard input

    /// <summary>
    /// Conventional desktop shortcuts. Accelerators live on the window content
    /// root so they work regardless of which control has focus; the chosen keys
    /// (Ctrl+F, Ctrl+L, Ctrl+N, Ctrl+S, F5) are not text-editing commands.
    /// Escape is intentionally not an accelerator: Root_KeyDown already closes
    /// the open right/detail panel, and flyouts close themselves natively.
    /// </summary>
    private void RegisterKeyboardAccelerators()
    {
        AddKeyboardAccelerator(VirtualKey.F, VirtualKeyModifiers.Control,
            FocusSearchShortcut);
        AddKeyboardAccelerator(VirtualKey.L, VirtualKeyModifiers.Control,
            LockShortcut);
        AddKeyboardAccelerator(VirtualKey.N, VirtualKeyModifiers.Control,
            NewEntryShortcut);
        AddKeyboardAccelerator(VirtualKey.S, VirtualKeyModifiers.Control,
            SaveShortcut);
        AddKeyboardAccelerator(VirtualKey.F5, VirtualKeyModifiers.None,
            SyncShortcut);
    }

    private void AddKeyboardAccelerator(VirtualKey key, VirtualKeyModifiers modifiers,
        Action action)
    {
        var accelerator = new KeyboardAccelerator
        {
            Key = key,
            Modifiers = modifiers,
        };
        accelerator.Invoked += (_, args) =>
        {
            args.Handled = true;
            try
            {
                action();
            }
            catch (Exception ex)
            {
                AppLog.Error($"keyboard shortcut {key} failed", ex);
            }
        };
        Root.KeyboardAccelerators.Add(accelerator);
    }

    private void FocusSearchShortcut()
    {
        if (MainRoot.Visibility != Visibility.Visible || _busy)
        {
            return;
        }
        ClosePanels();
        SearchBox.Focus(FocusState.Programmatic);
    }

    private void LockShortcut()
    {
        if (_core.IsOpen && !_busy)
        {
            _ = LockVaultAsync();
        }
    }

    private void NewEntryShortcut()
    {
        // Never stack a second editor on top of an open panel or an in-flight
        // save: the shortcut is only live when the workspace is idle.
        if (!_core.IsOpen || _busy || _rightPanelOpen || _detailPanelOpen)
        {
            return;
        }
        NewEntryButton_Click(this, new RoutedEventArgs());
    }

    private void SyncShortcut()
    {
        if (!_core.IsOpen || _busy || !IsSyncConfigured)
        {
            return;
        }
        _ = SyncAsync();
    }

    private void SaveShortcut()
    {
        if (!_core.IsOpen)
        {
            return;
        }
        // Every edit path saves the database immediately, so Ctrl+S never needs
        // to write the vault. Mapping it to "sync now" is the honest meaning of
        // save for a synced database; without WebDAV it just reports the truth.
        if (IsSyncConfigured)
        {
            ShowToast(Loc.T("Changes are saved automatically; syncing now…"),
                InfoBarSeverity.Informational);
            _ = SyncAsync();
        }
        else
        {
            ShowToast(Loc.T("Every change is saved automatically — nothing to save."),
                InfoBarSeverity.Informational);
        }
    }

}
