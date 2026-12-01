// SPDX-License-Identifier: GPL-3.0-or-later
using Keepassity.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Keepassity.App;

/// <summary>
/// The database settings page: facts about the open file, the WebDAV source with
/// its single credential action, the switches that commit straight away (sync on
/// save, local backups) and the KDBX settings that only reach the file through
/// "Save to database". Labels and layout are view concerns; the values and the
/// dirty tracking live in <see cref="DatabaseSettingsViewModel"/>.
///
/// The WebDAV source is shown but cannot be edited here: the source a database
/// was opened from is part of its identity, so switching it means opening the
/// database from the other address (ADR-0034). The password box is never bound;
/// its text is read only when the Save connection button is pressed, and the
/// button stays disabled while the box is empty.
/// </summary>
public sealed partial class DatabaseSettingsPanel : UserControl
{
    public DatabaseSettingsPanel(DatabaseSettingsViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        SaveConnectionButton.Content = Loc.T("Save connection");
        SyncNowButton.Content = Loc.T("Sync now");
        ChangeEncryptionButton.Content = Loc.T("Change encryption parameters…");
        RestoreEncryptionButton.Content = Loc.T("Restore the saved parameters");
        SaveDatabaseSettingsButton.Content = Loc.T("Save to database");
        // The application page already spells the switch states out through the
        // catalog; do the same here so an English UI never shows the framework's
        // system-language default text next to the English rows.
        SyncOnSaveToggle.OnContent = Loc.T("On");
        SyncOnSaveToggle.OffContent = Loc.T("Off");
        RecycleBinToggle.OnContent = Loc.T("On");
        RecycleBinToggle.OffContent = Loc.T("Off");
        // The visible label for these controls is the row title in the XAML. A
        // second Header would draw that text twice and push the control down, so
        // the accessible name carries it instead and the layout stays one row.
        AutomationProperties.SetName(SyncOnSaveToggle, Loc.T("Sync after saving changes"));
        AutomationProperties.SetName(RetentionBox, Loc.T("Backup copies to keep"));
        AutomationProperties.SetName(RecycleBinToggle, Loc.T("Move deleted entries to the Recycle Bin"));
        AutomationProperties.SetName(HistoryBox, Loc.T("Old versions kept per entry"));
        AutomationProperties.SetName(WebDavPasswordBox, Loc.T("WebDAV password"));
        WebDavPasswordBox.PlaceholderText = Loc.T("Leave blank to keep the stored password");
    }

    public DatabaseSettingsViewModel ViewModel { get; }

    /// <summary>Password currently typed in the page; never stored by the view.</summary>
    public string WebDavPassword => WebDavPasswordBox.Password;

    public event EventHandler? SaveConnectionRequested;
    public event EventHandler? SyncNowRequested;
    public event EventHandler? ChangeEncryptionRequested;
    public event EventHandler? RestoreEncryptionRequested;
    public event EventHandler? SaveDatabaseSettingsRequested;

    /// <summary>Show a one-line result under the buttons.</summary>
    public void SetStatus(string message) => ShowStatus(message);

    /// <summary>Clear the password box after it was stored.</summary>
    public void ClearPassword()
    {
        WebDavPasswordBox.Password = string.Empty;
        SaveConnectionButton.IsEnabled = false;
    }

    /// <summary>x:Bind helper: show an element only when the condition holds.</summary>
    public Visibility ToVisibility(bool condition) =>
        condition ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>x:Bind helper: show an element only when the condition does not hold.</summary>
    public Visibility CollapsedWhen(bool condition) =>
        condition ? Visibility.Collapsed : Visibility.Visible;

    private void ShowStatus(string message)
    {
        StatusText.Text = message;
        StatusText.Visibility = Visibility.Visible;
    }

    private void WebDavPasswordBox_PasswordChanged(object sender, RoutedEventArgs e) =>
        SaveConnectionButton.IsEnabled = WebDavPasswordBox.Password.Length > 0;

    private void SaveConnectionButton_Click(object sender, RoutedEventArgs e) =>
        SaveConnectionRequested?.Invoke(this, EventArgs.Empty);

    private void SyncNowButton_Click(object sender, RoutedEventArgs e) =>
        SyncNowRequested?.Invoke(this, EventArgs.Empty);

    private void ChangeEncryptionButton_Click(object sender, RoutedEventArgs e) =>
        ChangeEncryptionRequested?.Invoke(this, EventArgs.Empty);

    private void RestoreEncryptionButton_Click(object sender, RoutedEventArgs e) =>
        RestoreEncryptionRequested?.Invoke(this, EventArgs.Empty);

    private void SaveDatabaseSettingsButton_Click(object sender, RoutedEventArgs e) =>
        SaveDatabaseSettingsRequested?.Invoke(this, EventArgs.Empty);
}
