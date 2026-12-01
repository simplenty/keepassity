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
    // -------------------------------------------------------------- about

    private async Task ApplyAboutIconAsync(Image image)
    {
        if (await SetImageFromFileAsync(image, AppAssets.AppIconPreviewPath))
        {
            image.Visibility = Visibility.Visible;
        }
    }

    /// <summary>
    /// Loads a PNG next to the executable into an Image element. Unpackaged
    /// WinUI 3 apps cannot rely on ms-appx URIs for files copied next to the
    /// executable, so the bytes are streamed into a BitmapImage instead.
    /// </summary>
    private static async Task<bool> SetImageFromFileAsync(Image image, string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                AppLog.Warn("about icon asset is missing next to the executable");
                return false;
            }
            byte[] bytes = await File.ReadAllBytesAsync(path);
            using var stream = new InMemoryRandomAccessStream();
            var writer = new DataWriter(stream);
            try
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
            }
            finally
            {
                writer.DetachStream();
                writer.Dispose();
            }
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            image.Source = bitmap;
            AppLog.Info("about icon loaded from Assets/app-icon-256.png");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("about icon could not be loaded", ex);
            return false;
        }
    }

    private void ApplyWindowBackdrop()
    {
        Color pageColor = Root.RequestedTheme switch
        {
            ElementTheme.Light => Color.FromArgb(255, 243, 243, 243),
            ElementTheme.Dark => Color.FromArgb(255, 32, 32, 32),
            _ => Root.ActualTheme == ElementTheme.Light
                ? Color.FromArgb(255, 243, 243, 243)
                : Color.FromArgb(255, 32, 32, 32),
        };
        try
        {
            if (Root.RequestedTheme == ElementTheme.Default)
            {
                // Mica follows the system theme; only use it when the app does too.
                SystemBackdrop = new MicaBackdrop();
                Root.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            }
            else
            {
                SystemBackdrop = null;
                Root.Background = new SolidColorBrush(pageColor);
            }
        }
        catch
        {
            // Mica is unavailable on some Windows builds; keep the solid fallback.
            SystemBackdrop = null;
            Root.Background = new SolidColorBrush(pageColor);
        }
    }

    private void ApplyTitleBarTheme()
    {
        var titleBar = AppWindow.TitleBar;
        bool light = Root.ActualTheme == ElementTheme.Light;
        var transparent = Color.FromArgb(0, 0, 0, 0);
        var foreground = light
            ? Color.FromArgb(255, 28, 30, 36)
            : Color.FromArgb(255, 245, 247, 250);
        var inactive = light
            ? Color.FromArgb(255, 110, 116, 128)
            : Color.FromArgb(255, 170, 176, 188);
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonInactiveForegroundColor = inactive;
        titleBar.ButtonBackgroundColor = transparent;
        titleBar.ButtonInactiveBackgroundColor = transparent;
        titleBar.ButtonHoverBackgroundColor = light
            ? Color.FromArgb(255, 228, 231, 236)
            : Color.FromArgb(255, 48, 52, 62);
        titleBar.ButtonHoverForegroundColor = foreground;
        titleBar.ButtonPressedBackgroundColor = light
            ? Color.FromArgb(255, 212, 217, 224)
            : Color.FromArgb(255, 64, 70, 84);
        titleBar.ButtonPressedForegroundColor = foreground;
    }

    /// <summary>The two workspace columns slide in independently.</summary>
    private void AnimateWorkspace()
    {
        // Clear any previous whole-workspace animation state and animate the
        // middle list and the detail column as separate surfaces instead.
        WorkspacePanel.Opacity = 1;
        WorkspacePanel.RenderTransform = null;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = new Duration(TimeSpan.FromMilliseconds(280));
        var middleTransform = new TranslateTransform { X = 18 };
        var detailTransform = new TranslateTransform { X = 18 };
        EntryColumn.RenderTransform = middleTransform;
        EntryColumn.Opacity = 0;
        DetailPane.RenderTransform = detailTransform;
        DetailPane.Opacity = 0;

        var storyboard = new Storyboard();
        void AddSlide(TranslateTransform transform)
        {
            var slide = new DoubleAnimation
            {
                To = 0,
                Duration = duration,
                EasingFunction = ease,
            };
            Storyboard.SetTarget(slide, transform);
            Storyboard.SetTargetProperty(slide, "X");
            storyboard.Children.Add(slide);
        }
        AddSlide(middleTransform);
        var middleFade = new DoubleAnimation
        {
            To = 1,
            Duration = duration,
            EasingFunction = ease,
        };
        Storyboard.SetTarget(middleFade, EntryColumn);
        Storyboard.SetTargetProperty(middleFade, "Opacity");
        storyboard.Children.Add(middleFade);

        AddSlide(detailTransform);
        var detailFade = new DoubleAnimation
        {
            To = 1,
            Duration = duration,
            EasingFunction = ease,
        };
        Storyboard.SetTarget(detailFade, DetailPane);
        Storyboard.SetTargetProperty(detailFade, "Opacity");
        storyboard.Children.Add(detailFade);

        storyboard.Begin();
    }

    /// <summary>Slide and fade a full-width or detail-column page into view.</summary>
    private static void AnimatePanelIn(Grid panel, double offset = 28, int milliseconds = 220)
    {
        var transform = new TranslateTransform { X = offset };
        panel.RenderTransform = transform;
        panel.Opacity = 0;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = new Duration(TimeSpan.FromMilliseconds(milliseconds));
        var storyboard = new Storyboard();
        var slide = new DoubleAnimation { To = 0, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(slide, transform);
        Storyboard.SetTargetProperty(slide, "X");
        var fade = new DoubleAnimation { To = 1, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(fade, panel);
        Storyboard.SetTargetProperty(fade, "Opacity");
        storyboard.Children.Add(slide);
        storyboard.Children.Add(fade);
        storyboard.Begin();
    }

    /// <summary>Fade a page out before the caller restores the content below it.</summary>
    private static Task AnimatePanelOutAsync(Grid panel, double offset = 18,
        int milliseconds = 140)
    {
        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var transform = panel.RenderTransform as TranslateTransform ?? new TranslateTransform();
        panel.RenderTransform = transform;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var duration = new Duration(TimeSpan.FromMilliseconds(milliseconds));
        var storyboard = new Storyboard();
        var slide = new DoubleAnimation { To = offset, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(slide, transform);
        Storyboard.SetTargetProperty(slide, "X");
        var fade = new DoubleAnimation { To = 0, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(fade, panel);
        Storyboard.SetTargetProperty(fade, "Opacity");
        storyboard.Children.Add(slide);
        storyboard.Children.Add(fade);
        storyboard.Completed += (_, _) =>
        {
            panel.Visibility = Visibility.Collapsed;
            panel.Opacity = 1;
            transform.X = 0;
            completion.TrySetResult();
        };
        storyboard.Begin();
        return completion.Task;
    }

    /// <summary>Small cross-fade when the selected entry details change.</summary>
    private void AnimateDetailContent()
    {
        if (_detailPanelOpen)
        {
            return;
        }
        var transform = new TranslateTransform { X = 7 };
        DetailPane.RenderTransform = transform;
        DetailPane.Opacity = 0.72;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = new Duration(TimeSpan.FromMilliseconds(170));
        var storyboard = new Storyboard();
        var slide = new DoubleAnimation { To = 0, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(slide, transform);
        Storyboard.SetTargetProperty(slide, "X");
        var fade = new DoubleAnimation { To = 1, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(fade, DetailPane);
        Storyboard.SetTargetProperty(fade, "Opacity");
        storyboard.Children.Add(slide);
        storyboard.Children.Add(fade);
        storyboard.Begin();
    }

}
