// SPDX-License-Identifier: GPL-3.0-or-later
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Keepassity.App;

/// <summary>Which owner the settings page is showing.</summary>
public enum SettingsScope
{
    /// <summary>Settings stored in the application settings file: every database.</summary>
    Application = 0,

    /// <summary>Settings stored in or next to the open database file.</summary>
    Database = 1,
}

/// <summary>
/// The settings place: one fixed page header and a two-item scope switch (a
/// WinUI <see cref="Pivot"/>) whose tabs own the application settings and the
/// open database's settings. Each tab scrolls on its own, so switching scopes
/// never carries the other tab's offset along.
///
/// The panels are built by the shell because they need the view models; the page
/// only places them and decides whether the database scope exists at all. Without
/// an open database the database tab is removed instead of being shown disabled:
/// there is no object, so there is nothing to configure.
/// </summary>
public sealed partial class SettingsPage : UserControl
{
    private readonly bool _hasDatabase;

    /// <summary>Raised when the reader picks the other scope.</summary>
    public event Action<SettingsScope>? ScopeChanged;

    /// <param name="application">The application-wide settings panel.</param>
    /// <param name="database">The open database panel, or null when locked.</param>
    /// <param name="about">The version, licence and diagnostics panel.</param>
    /// <param name="initialScope">Scope to select when the page is built.</param>
    public SettingsPage(UIElement application, UIElement? database, UIElement about,
        SettingsScope initialScope)
    {
        InitializeComponent();
        ApplicationHost.Children.Add(application);
        AboutHost.Children.Add(about);
        _hasDatabase = database is not null;
        if (database is null)
        {
            // No database: remove the whole scope item, not just its content, so
            // neither a grey tab nor an empty page can suggest there is something
            // to configure.
            ScopePivot.Items.Remove(DatabasePivotItem);
            ScopePivot.SelectedItem = ApplicationPivotItem;
        }
        else
        {
            DatabaseHost.Children.Add(database);
            ScopePivot.SelectedItem = initialScope == SettingsScope.Database
                ? DatabasePivotItem
                : ApplicationPivotItem;
        }
    }

    /// <summary>The scope the reader is looking at now.</summary>
    public SettingsScope CurrentScope =>
        _hasDatabase && ReferenceEquals(ScopePivot.SelectedItem, DatabasePivotItem)
            ? SettingsScope.Database
            : SettingsScope.Application;

    private void ScopePivot_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Remembering the scope is the host's job; the page reports every change
        // and does not reset the content, because both panels were built once.
        if (_hasDatabase)
        {
            ScopeChanged?.Invoke(CurrentScope);
        }
    }
}
