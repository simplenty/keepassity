// SPDX-License-Identifier: GPL-3.0-or-later
using Keepassity.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Keepassity.App;

/// <summary>
/// View for the About card: version, licence text and the diagnostics export.
/// It is not a setting, so it is a panel of its own that the settings page puts
/// under the About group instead of a section of the preferences column.
/// </summary>
public sealed partial class AboutPanel : UserControl
{
    public AboutPanel(SettingsViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        LicenseLink.Content = Loc.T("GPL-3.0 license text");
        SourceLink.Content = Loc.T("Source code");
        DiagnosticsButton.Content = Loc.T("Export diagnostics…");
    }

    public SettingsViewModel ViewModel { get; }

    internal Image AboutIconElement => AboutIcon;

    private async void Diagnostics_Click(object sender, RoutedEventArgs e)
        => await ViewModel.ExportDiagnosticsAsync();
}
