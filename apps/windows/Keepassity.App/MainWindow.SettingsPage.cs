// SPDX-License-Identifier: GPL-3.0-or-later
using Keepassity.Core;
using Keepassity.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Reflection;

namespace Keepassity.App;

/// <summary>
/// Settings / About panel host. The panel itself is a bound
/// <see cref="SettingsPanel"/>; this partial keeps only the WinUI plumbing:
/// right-panel lifetime, theme/language application, DPAPI and diagnostics.
/// </summary>
public sealed partial class MainWindow
{
    private sealed class SettingsHost : ISettingsHost
    {
        private readonly MainWindow _window;

        public SettingsHost(MainWindow window) => _window = window;

        public bool IsWebDavSource => _window._webDavSource;

        public string AppVersion
        {
            get
            {
                string version = typeof(MainWindow).Assembly
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                    ?.InformationalVersion
                    ?? typeof(MainWindow).Assembly.GetName().Version?.ToString(3)
                    ?? "unknown";
                // Deterministic builds append "+<source revision>"; the About
                // page shows the human-facing version only.
                int metadata = version.IndexOf('+');
                return metadata > 0 ? version[..metadata] : version;
            }
        }

        public IReadOnlyList<LanguageOption> Languages =>
            Loc.Choices()
                .Select(choice => new LanguageOption(choice.Setting, choice.DisplayName))
                .ToList();

        public void ApplyTheme(string theme) => _window.ApplyThemePreference(theme);

        public void ApplyLanguage(string setting)
        {
            _window.ApplyLanguageSetting(setting);
            _window.ReopenSettingsAfterLanguageChange();
        }

        public void SaveSettings() => _window._settingsStore.Save();

        public bool HasStoredPassword(string url, string username) =>
            _window._credentials.HasPassword(url, username);

        public bool DeleteStoredPassword(string url, string username) =>
            _window._credentials.DeletePassword(url, username);

        public void StorePassword(string url, string username, string password) =>
            _window._credentials.SavePassword(url, username, password);

        public Task<string> ExportDiagnosticsAsync() =>
            DiagnosticsService.ExportAsync(_window.Settings);

        public void ShowToast(string message, SettingsToastSeverity severity) =>
            _window.ShowToast(message, severity switch
            {
                SettingsToastSeverity.Success => InfoBarSeverity.Success,
                SettingsToastSeverity.Warning => InfoBarSeverity.Warning,
                SettingsToastSeverity.Error => InfoBarSeverity.Error,
                _ => InfoBarSeverity.Informational,
            });
    }

    private bool _openingSettings;

    /// <summary>
    /// The scope the reader last looked at in this session. The footer Settings
    /// entry restores it; entries that are about a database (the sync status
    /// button, the "configure WebDAV" hint) ask for the database scope directly.
    /// </summary>
    private SettingsScope _settingsScope = SettingsScope.Application;

    /// <summary>
    /// Open the settings place. Settings lives in the pane footer, which WinUI
    /// does not let us select programmatically (the assignment is ignored), so
    /// the group selection is cleared and the footer item is highlighted by hand
    /// until the page closes.
    /// </summary>
    /// <param name="scope">
    /// Scope to show, or null to restore the one the reader left. The first open
    /// of a session therefore lands on the application tab.
    /// </param>
    private async Task OpenSettingsAsync(SettingsScope? scope = null)
    {
        if (_openingSettings || _settingsHost is not null)
        {
            return;
        }
        if (scope is SettingsScope requested)
        {
            _settingsScope = requested;
        }
        _openingSettings = true;
        try
        {
            // SelectsOnInvoked is on for this item so the pane accepts the
            // selection; that also clears the group highlight. The assignment can
            // raise ItemInvoked again, hence the guard above.
            NavView.SelectedItem = SettingsNavItem;
            await ShowSettingsAsync();
        }
        finally
        {
            _openingSettings = false;
        }
    }

    private async void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_settingsHost is not null)
        {
            return;
        }
        await OpenSettingsAsync();
    }

}
