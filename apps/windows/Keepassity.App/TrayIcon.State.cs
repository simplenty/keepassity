// SPDX-License-Identifier: GPL-3.0-or-later
using H.NotifyIcon;
using H.NotifyIcon.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;
using Windows.UI;
using WinRT.Interop;

namespace Keepassity.App;

public sealed partial class TrayIcon : IDisposable
{

    /// <summary>
    /// Re-renders the menu and tooltip after the shell language changed. The flyout
    /// items are reused (not recreated) so an open menu and the click handlers stay
    /// valid; only their text is replaced.
    /// </summary>
    public void ApplyLanguage()
    {
        if (_disposed)
        {
            return;
        }
        _showItem.Text = Loc.T("Show Keepassity");
        _lockItem.Text = Loc.T("Lock");
        _exitItem.Text = Loc.T("Exit Keepassity");
        UpdateToolTip();
    }

    /// <summary>
    /// Reflects the vault state in the menu and the tray tooltip. The Lock command
    /// is only meaningful while a database is open.
    /// </summary>
    public void SetVaultState(bool unlocked, string? databaseName)
    {
        if (_disposed)
        {
            return;
        }
        _lockItem.IsEnabled = unlocked;
        _unlocked = unlocked;
        _databaseName = databaseName;
        UpdateToolTip();
    }

    private void UpdateToolTip()
    {
        if (_disposed)
        {
            return;
        }
        string state = Loc.T(_unlocked ? "unlocked" : "locked");
        _icon.ToolTipText = string.IsNullOrWhiteSpace(_databaseName)
            ? Loc.T("Keepassity - {0}", state)
            : Loc.T("Keepassity - {0} ({1})", _databaseName, state);
    }

    public void ShowInfo(string title, string message)
    {
        if (_disposed)
        {
            return;
        }
        _icon.ShowNotification(title, message);
    }

    private static void Invoke(Action action)
    {
        try
        {
            action();
        }
        catch
        {
            // A tray callback must not take down the application.
        }
    }

    private sealed class TrayCommand : System.Windows.Input.ICommand
    {
        private readonly Action _action;

        public TrayCommand(Action action) => _action = action;

        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => Invoke(_action);
    }
}
