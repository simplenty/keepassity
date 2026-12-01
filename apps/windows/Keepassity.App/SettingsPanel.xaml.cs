// SPDX-License-Identifier: GPL-3.0-or-later
using Keepassity.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Keepassity.App;

/// <summary>
/// View for <see cref="SettingsViewModel"/>: appearance, language and behaviour,
/// laid out as grouped cards so every row follows the same pattern (name and
/// explanation on the left, the control on the right). Labels are view concerns;
/// data and decisions stay in the view model.
/// </summary>
public sealed partial class SettingsPanel : UserControl
{
    public SettingsPanel(SettingsViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        ThemeCombo.Items.Add(Loc.T("Use system setting"));
        ThemeCombo.Items.Add(Loc.T("Light"));
        ThemeCombo.Items.Add(Loc.T("Dark"));
        ThemeCombo.SelectedIndex = viewModel.ThemeIndex;
        LanguageCombo.ItemsSource = viewModel.Languages;
        LanguageCombo.DisplayMemberPath = nameof(LanguageOption.DisplayName);
        LanguageCombo.SelectedValuePath = nameof(LanguageOption.Setting);
        LanguageCombo.SelectedValue = viewModel.SelectedLanguage;
        ClipboardToggle.OnContent = Loc.T("On");
        ClipboardToggle.OffContent = Loc.T("Off");
        AutoLockToggle.OnContent = Loc.T("On");
        AutoLockToggle.OffContent = Loc.T("Off");
        StartMinimizedToggle.OnContent = Loc.T("On");
        StartMinimizedToggle.OffContent = Loc.T("Off");
    }

    public SettingsViewModel ViewModel { get; }

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ThemeCombo.SelectedIndex >= 0)
        {
            ViewModel.ThemeIndex = ThemeCombo.SelectedIndex;
        }
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LanguageCombo.SelectedItem is LanguageOption option &&
            !string.Equals(option.Setting, ViewModel.SelectedLanguage,
                StringComparison.OrdinalIgnoreCase))
        {
            ViewModel.SelectedLanguage = option.Setting;
        }
    }
}
