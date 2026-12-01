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

    /// <summary>
    /// Password generator page. It replaces the entry form inside the right pane
    /// while open; Back and Done return to the form. Every option change
    /// regenerates through the core and writes the result into the surrounding
    /// password box, so Done only restores the form and Save stores the entry.
    /// </summary>
    private void ShowPasswordGeneratorPage(PasswordBox target, UIElement form, string formTitle)
    {
        if (!_core.IsOpen)
        {
            ShowToast(Loc.T("Unlock the vault before generating a password."),
                InfoBarSeverity.Warning);
            return;
        }
        if (_detailPanelContent is null || _detailPanelTitle is null ||
            _detailPanelActions is null)
        {
            return;
        }
        var length = new NumberBox
        {
            Header = Loc.T("Length"),
            Value = 20,
            Minimum = 8,
            Maximum = 64,
            SmallChange = 1,
            LargeChange = 8,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(length, Loc.T("Password length"));
        AutomationProperties.SetAutomationId(length, "GeneratorLength");
        ToggleSwitch lowercase = CreateGeneratorToggle(Loc.T("Lowercase (a-z)"), isOn: true);
        ToggleSwitch uppercase = CreateGeneratorToggle(Loc.T("Uppercase (A-Z)"), isOn: true);
        ToggleSwitch digits = CreateGeneratorToggle(Loc.T("Digits (0-9)"), isOn: true);
        ToggleSwitch symbols = CreateGeneratorToggle(Loc.T("Symbols (!@#$…)"), isOn: true);
        ToggleSwitch excludeAmbiguous =
            CreateGeneratorToggle(Loc.T("Exclude ambiguous characters (I l 1 O 0 o)"), isOn: true);
        AutomationProperties.SetAutomationId(lowercase, "GeneratorLowercase");
        AutomationProperties.SetAutomationId(uppercase, "GeneratorUppercase");
        AutomationProperties.SetAutomationId(digits, "GeneratorDigits");
        AutomationProperties.SetAutomationId(symbols, "GeneratorSymbols");
        AutomationProperties.SetAutomationId(excludeAmbiguous, "GeneratorExcludeAmbiguous");
        var result = new TextBox
        {
            IsReadOnly = true,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 16,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            TextWrapping = TextWrapping.NoWrap,
        };
        AutomationProperties.SetName(result, Loc.T("Password"));
        AutomationProperties.SetAutomationId(result, "GeneratorResult");
        var copy = new Button { Content = CreateIconLabel(Loc.T("Copy"), "\uE8C8") };
        SetButtonAutomation(copy, Loc.T("Copy password"), null, "GeneratorCopyButton");
        copy.Click += (_, _) =>
        {
            if (result.Text.Length > 0)
            {
                CopyText(result.Text, Loc.T("Password copied"));
            }
        };
        var resultRow = new Grid { ColumnSpacing = 8 };
        resultRow.ColumnDefinitions.Add(
            new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        resultRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        resultRow.Children.Add(result);
        Grid.SetColumn(copy, 1);
        resultRow.Children.Add(copy);
        var resultLabel = new TextBlock
        {
            Text = Loc.T("Password"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        };
        var entropy = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Text = Loc.T("Entropy: —"),
        };
        AutomationProperties.SetAutomationId(entropy, "GeneratorEntropy");
        var hint = new TextBlock
        {
            FontSize = 11,
            MaxWidth = 460,
            HorizontalAlignment = HorizontalAlignment.Left,
            TextWrapping = TextWrapping.Wrap,
            Text = Loc.TLong("Generator.OptionsBody",
                "Options are applied by the core generator; the password is written " +
                "into the field and Save stores it with the entry."),
            Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"],
        };
        var status = new TextBlock
        {
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };
        AutomationProperties.SetAutomationId(status, "GeneratorStatus");
        var regenerate = new Button
        {
            Content = CreateIconLabel(Loc.T("Regenerate"), "\uE72C"),
        };
        SetButtonAutomation(regenerate, Loc.T("Regenerate password"), null,
            "GeneratorRegenerateButton");
        var done = new Button { Content = Loc.T("Done") };
        SetButtonAutomation(done, Loc.T("Close password generator"), null, "GeneratorDoneButton");
        var actions = new Grid();
        actions.ColumnDefinitions.Add(
            new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actions.Children.Add(regenerate);
        Grid.SetColumn(done, 1);
        actions.Children.Add(done);
        var toggles = new Grid { ColumnSpacing = 12, RowSpacing = 2 };
        toggles.ColumnDefinitions.Add(
            new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toggles.ColumnDefinitions.Add(
            new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toggles.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        toggles.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        toggles.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        ToggleSwitch[] classToggles = { lowercase, uppercase, digits, symbols };
        for (int index = 0; index < classToggles.Length; index++)
        {
            Grid.SetRow(classToggles[index], index / 2);
            Grid.SetColumn(classToggles[index], index % 2);
            toggles.Children.Add(classToggles[index]);
        }
        Grid.SetRow(excludeAmbiguous, 2);
        Grid.SetColumnSpan(excludeAmbiguous, 2);
        toggles.Children.Add(excludeAmbiguous);
        var content = new StackPanel { Spacing = 10, MaxWidth = 520 };
        content.Children.Add(resultLabel);
        content.Children.Add(resultRow);
        content.Children.Add(entropy);
        content.Children.Add(hint);
        content.Children.Add(new Border
        {
            Height = 1,
            Background = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"],
        });
        content.Children.Add(length);
        content.Children.Add(toggles);
        content.Children.Add(status);
        content.Children.Add(actions);
        int generation = 0;
        async Task RegenerateAsync()
        {
            int ticket = ++generation;
            int lengthValue = double.IsNaN(length.Value)
                ? 20
                : (int)Math.Clamp(length.Value, 8, 64);
            bool lowerOn = lowercase.IsOn;
            bool upperOn = uppercase.IsOn;
            bool digitsOn = digits.IsOn;
            bool symbolsOn = symbols.IsOn;
            if (!lowerOn && !upperOn && !digitsOn && !symbolsOn)
            {
                status.Text = Loc.T("Select at least one character class.");
                return;
            }
            try
            {
                PasswordGenerateDto generated = await _core.GeneratePasswordAsync(
                    lengthValue, excludeAmbiguous.IsOn, lowerOn, upperOn, digitsOn, symbolsOn);
                if (ticket != generation)
                {
                    return;
                }
                target.Password = generated.Password;
                result.Text = generated.Password;
                result.SelectionStart = result.Text.Length;
                entropy.Text = Loc.T("Entropy: {0:F1} bits", generated.EntropyBits);
                status.Text = Loc.T("Password generated. Save the entry to keep it.");
            }
            catch (Exception ex)
            {
                if (ticket == generation)
                {
                    status.Text = Loc.T("Generation failed: {0}", ex.Message);
                }
            }
        }
        void EnsureClassSelected(ToggleSwitch toggled)
        {
            if (toggled.IsOn || lowercase.IsOn || uppercase.IsOn || digits.IsOn ||
                symbols.IsOn)
            {
                return;
            }
            // At least one class must stay enabled: revert the change that would
            // empty the alphabet (the core rejects an empty charset).
            toggled.IsOn = true;
            status.Text = Loc.T("At least one character class must stay enabled.");
        }
        length.ValueChanged += (_, _) => _ = RegenerateAsync();
        lowercase.Toggled += (_, _) =>
        {
            EnsureClassSelected(lowercase);
            _ = RegenerateAsync();
        };
        uppercase.Toggled += (_, _) =>
        {
            EnsureClassSelected(uppercase);
            _ = RegenerateAsync();
        };
        digits.Toggled += (_, _) =>
        {
            EnsureClassSelected(digits);
            _ = RegenerateAsync();
        };
        symbols.Toggled += (_, _) =>
        {
            EnsureClassSelected(symbols);
            _ = RegenerateAsync();
        };
        excludeAmbiguous.Toggled += (_, _) => _ = RegenerateAsync();
        regenerate.Click += (_, _) => _ = RegenerateAsync();
        done.Click += (_, _) => RestoreForm();
        _ = RegenerateAsync();

        void RestoreForm()
        {
            if (_detailPanelContent is null || _detailPanelTitle is null ||
                _detailPanelActions is null)
            {
                return;
            }
            _detailPanelContent.Content = form;
            _detailPanelTitle.Text = formTitle;
            _detailPanelActions.Visibility = Visibility.Visible;
            _generatorReturn = null;
            target.Focus(FocusState.Programmatic);
        }

        _generatorReturn = RestoreForm;
        _detailPanelTitle!.Text = Loc.T("Generate password");
        _detailPanelActions!.Visibility = Visibility.Collapsed;
        _detailPanelContent!.Content = content;
    }
}
