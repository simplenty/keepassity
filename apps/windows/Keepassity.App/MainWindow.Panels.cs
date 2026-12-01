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
    // ------------------------------------------------------- right-side panel

    private static StackPanel CreateIconLabel(string text, string glyph)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
        };
        panel.Children.Add(new FontIcon { Glyph = glyph, FontSize = 12 });
        panel.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return panel;
    }

    private Button CreateToolbarButton(string text, string glyph)
    {
        var button = new Button
        {
            Content = CreateIconLabel(text, glyph),
            Style = (Style)Root.Resources["ToolbarButton"],
        };
        // Dynamic buttons carry no accessible name from an icon-only label;
        // derive it from the visible text.
        AutomationProperties.SetName(button, text);
        return button;
    }

    private static Button CreateActionButton(string text, string glyph, bool accent)
    {
        var button = new Button { Content = CreateIconLabel(text, glyph) };
        if (accent)
        {
            button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        }
        AutomationProperties.SetName(button, text);
        return button;
    }

    private void RightPanel_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape)
        {
            return;
        }
        if (_rightPanelOpen)
        {
            CloseRightPanel();
            e.Handled = true;
        }
        else if (_detailPanelOpen)
        {
            CloseDetailPanel();
            e.Handled = true;
        }
    }

    private void EnsureRightPanel()
    {
        if (_rightPanel is not null)
        {
            return;
        }
        _rightPanel = new Grid { Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(_rightPanel, "RightPanel");
        _rightPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _rightPanel.RowDefinitions.Add(
            new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _rightPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Grid { Padding = new Thickness(32, 22, 32, 18) };
        _rightPanelTitle = new TextBlock
        {
            FontSize = 22,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        AutomationProperties.SetAutomationId(_rightPanelTitle, "RightPanelTitle");
        header.Children.Add(_rightPanelTitle);
        _rightPanel.Children.Add(header);

        _rightPanelContent = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(32, 0, 32, 0),
        };
        var scroll = new ScrollViewer
        {
            Content = _rightPanelContent,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(0, 0, 8, 0),
        };
        Grid.SetRow(scroll, 1);
        _rightPanel.Children.Add(scroll);

        _rightPanelActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Padding = new Thickness(32, 16, 32, 24),
        };
        Grid.SetRow(_rightPanelActions, 2);
        _rightPanel.Children.Add(_rightPanelActions);
        WorkspacePanel.Children.Add(_rightPanel);
    }

    private void SetRightPanelUnderlyingVisible(bool visible)
    {
        foreach (UIElement child in WorkspacePanel.Children)
        {
            if (!ReferenceEquals(child, _rightPanel))
            {
                child.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    private void SetDetailPanelUnderlyingVisible(bool visible)
    {
        foreach (UIElement child in DetailPane.Children)
        {
            if (!ReferenceEquals(child, _detailPanel))
            {
                child.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    private async Task<RightPanelResult> ShowRightPanelAsync(string title, UIElement content,
        string primaryText, string? secondaryText = null, string? closeText = null,
        string primaryGlyph = "\uE74E")
    {
        if (_rightPanelOpen)
        {
            return RightPanelResult.Close;
        }
        closeText ??= Loc.T("Cancel");
        CloseDetailPanel();
        EnsureRightPanel();
        _rightPanelOpen = true;
        _rightPanelTitle!.Text = title;
        AutomationProperties.SetName(_rightPanel, Loc.T("{0} panel", title));
        _rightPanelContent!.Content = content;
        _rightPanelActions!.Children.Clear();
        var completion = new TaskCompletionSource<RightPanelResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _rightPanelCompletion = completion;
        void Finish(RightPanelResult result) => completion.TrySetResult(result);

        if (!string.IsNullOrWhiteSpace(closeText))
        {
            var close = CreateActionButton(closeText, "\uE711", accent: false);
            close.Click += (_, _) => Finish(RightPanelResult.Close);
            _rightPanelActions.Children.Add(close);
        }
        if (!string.IsNullOrWhiteSpace(secondaryText))
        {
            var secondary = CreateActionButton(secondaryText, "\uE74D", accent: false);
            secondary.Click += (_, _) => Finish(RightPanelResult.Secondary);
            _rightPanelActions.Children.Add(secondary);
        }
        var primary = CreateActionButton(primaryText, primaryGlyph, accent: true);
        primary.Click += (_, _) => Finish(RightPanelResult.Primary);
        _rightPanelActions.Children.Add(primary);

        SetRightPanelUnderlyingVisible(false);
        _rightPanel!.Visibility = Visibility.Visible;
        AnimatePanelIn(_rightPanel);
        RightPanelResult result = await completion.Task;
        await AnimatePanelOutAsync(_rightPanel);
        SetRightPanelUnderlyingVisible(true);
        _rightPanelContent.Content = null;
        _rightPanelActions.Children.Clear();
        _rightPanelOpen = false;
        _rightPanelCompletion = null;
        return result;
    }

    private void CloseRightPanel()
    {
        if (_rightPanelOpen)
        {
            _rightPanelCompletion?.TrySetResult(RightPanelResult.Close);
        }
    }

    private void EnsureDetailPanel()
    {
        if (_detailPanel is not null)
        {
            return;
        }
        _detailPanel = new Grid
        {
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(-32, -22, -32, -24),
        };
        AutomationProperties.SetAutomationId(_detailPanel, "DetailDialog");
        _detailPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _detailPanel.RowDefinitions.Add(
            new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _detailPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Grid { Padding = new Thickness(32, 22, 32, 18) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(
            new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var back = CreateToolbarButton(Loc.T("Back"), "\uE72B");
        back.Click += (_, _) =>
        {
            // While the generator page is open, Back returns to the entry form
            // instead of closing the whole dialog.
            if (_generatorReturn is not null)
            {
                Action restore = _generatorReturn;
                _generatorReturn = null;
                restore();
                return;
            }
            CloseDetailPanel();
        };
        header.Children.Add(back);
        _detailPanelTitle = new TextBlock
        {
            FontSize = 22,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        AutomationProperties.SetAutomationId(_detailPanelTitle, "DetailDialogTitle");
        Grid.SetColumn(_detailPanelTitle, 1);
        header.Children.Add(_detailPanelTitle);
        _detailPanel.Children.Add(header);

        _detailPanelContent = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(32, 0, 32, 0),
        };
        var scroll = new ScrollViewer
        {
            Content = _detailPanelContent,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(0, 0, 8, 0),
        };
        Grid.SetRow(scroll, 1);
        _detailPanel.Children.Add(scroll);

        _detailPanelActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Padding = new Thickness(32, 16, 32, 24),
        };
        Grid.SetRow(_detailPanelActions, 2);
        _detailPanel.Children.Add(_detailPanelActions);
        Grid.SetRow(_detailPanel, 0);
        Grid.SetRowSpan(_detailPanel, 2);
        DetailPane.Children.Add(_detailPanel);
    }

    private async Task<RightPanelResult> ShowDetailPanelAsync(string title, UIElement content,
        string primaryText, string? secondaryText = null, string? closeText = null,
        string primaryGlyph = "\uE74E")
    {
        if (_detailPanelOpen)
        {
            return RightPanelResult.Close;
        }
        closeText ??= Loc.T("Cancel");
        CloseRightPanel();
        EnsureDetailPanel();
        _detailPanelOpen = true;
        _detailPanelTitle!.Text = title;
        AutomationProperties.SetName(_detailPanel, Loc.T("{0} dialog", title));
        _detailPanelContent!.Content = content;
        _detailPanelActions!.Children.Clear();
        _detailPanelActions.Visibility = Visibility.Visible;
        _generatorReturn = null;
        var completion = new TaskCompletionSource<RightPanelResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _detailPanelCompletion = completion;
        void Finish(RightPanelResult result) => completion.TrySetResult(result);

        if (!string.IsNullOrWhiteSpace(closeText))
        {
            var close = CreateActionButton(closeText, "\uE711", accent: false);
            close.Click += (_, _) => Finish(RightPanelResult.Close);
            _detailPanelActions.Children.Add(close);
        }
        if (!string.IsNullOrWhiteSpace(secondaryText))
        {
            var secondary = CreateActionButton(secondaryText, "\uE74D", accent: false);
            secondary.Click += (_, _) => Finish(RightPanelResult.Secondary);
            _detailPanelActions.Children.Add(secondary);
        }
        var primary = CreateActionButton(primaryText, primaryGlyph, accent: true);
        primary.Click += (_, _) => Finish(RightPanelResult.Primary);
        _detailPanelActions.Children.Add(primary);

        SetDetailPanelUnderlyingVisible(false);
        _detailPanel!.Visibility = Visibility.Visible;
        AnimatePanelIn(_detailPanel);
        RightPanelResult result = await completion.Task;
        await AnimatePanelOutAsync(_detailPanel);
        SetDetailPanelUnderlyingVisible(true);
        _detailPanelContent.Content = null;
        _detailPanelActions.Children.Clear();
        _detailPanelOpen = false;
        _detailPanelCompletion = null;
        return result;
    }

    private void CloseDetailPanel()
    {
        if (_detailPanelOpen)
        {
            _detailPanelCompletion?.TrySetResult(RightPanelResult.Close);
        }
    }

    private void ClosePanels()
    {
        CloseRightPanel();
        CloseDetailPanel();
        CloseSettingsPage();
    }

    private void ShowToast(string message, InfoBarSeverity severity)
    {
        Toast.Message = message;
        Toast.Severity = severity;
        Toast.IsOpen = true;
        _toastTimer.Stop();
        _toastTimer.Start();
        Announce(message);
    }
}
