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

    private async Task ShowEntryAsync(EntryRowPresenter summary, bool animate = true)
    {
        int generation = ++_showGeneration;
        _currentSummary = summary;
        _passwordVisible = false;
        EntryFullDto full = await _core.GetEntryAsync(summary.Uuid);
        if (generation != _showGeneration)
        {
            return;
        }
        _currentFull = full;
        string groupName = _groupNames.GetValueOrDefault(full.GroupUuid, Loc.T("Vault"));
        CustomFieldDto? custom = full.CustomFields.FirstOrDefault(field => !IsTotpField(field.Key));
        Detail.Load(new EntryDetailInput(
            full.Title,
            groupName,
            full.Username,
            full.PasswordSecret,
            full.Url,
            full.Notes,
            full.Tags,
            custom?.Key,
            custom?.Value,
            full.Totp is not null));
        if (Detail.HasTotp)
        {
            Totp.SelectEntry(full.Uuid);
            await Totp.TickAsync();
            UpdateTotpPresentation();
        }
        else
        {
            Totp.SelectEntry(null);
            UpdateTotpPresentation();
        }
        if (animate)
        {
            AnimateDetailContent();
        }
    }

    private void ClearDetail()
    {
        _currentFull = null;
        _currentSummary = null;
        Detail.Clear(Loc.T("Select an entry"));
        Totp.Reset();
        UpdateTotpPresentation();
    }

    private async Task TickTotpAsync()
    {
        try
        {
            await Totp.TickAsync();
        }
        catch (Exception ex)
        {
            // Last-resort guard: a code refresh is cosmetic and must never take
            // down the window from a timer callback.
            AppLog.Warn($"TOTP refresh failed: {ex.Message}");
        }
        UpdateTotpPresentation();
        if (Detail.HasTotp)
        {
            ScheduleTotpTimerTick(DateTimeOffset.UtcNow);
        }
    }

    private void UpdateTotpPresentation()
    {
        bool sectionVisible = Detail.HasTotp;
        TotpSection.Visibility = ToVisibility(sectionVisible);
        TotpDivider.Visibility = TotpSection.Visibility;
        bool codeVisible = sectionVisible && Totp.HasCode;
        TotpRemainingText.Visibility = ToVisibility(codeVisible);
        TotpProgress.Visibility = ToVisibility(codeVisible);
        TotpCode.FontSize = codeVisible ? 24 : 13;
        if (sectionVisible && !Totp.HasCode)
        {
            TotpCode.Text = Totp.SourceFailed
                ? Loc.T("TOTP code unavailable")
                : Loc.T("No TOTP configured");
        }
        else if (!sectionVisible)
        {
            TotpCode.Text = string.Empty;
        }
        TotpProgress.Value = Totp.ProgressValue;
        TotpProgress.Maximum = Math.Max(1, Totp.Period);
        TotpRemainingText.Text = codeVisible
            ? Loc.T("Refreshes in {0}s", Totp.RemainingSeconds)
            : string.Empty;
    }

    private void ScheduleTotpTimerTick(DateTimeOffset now)
    {
        if (Totp.WindowEndUnix == long.MaxValue)
        {
            _totpTimer.Interval = TimeSpan.FromSeconds(1);
            return;
        }
        DateTimeOffset boundary = DateTimeOffset.FromUnixTimeSeconds(Totp.WindowEndUnix);
        TimeSpan untilBoundary = boundary - now;
        TimeSpan interval = TotpTiming.NextTick(untilBoundary);
        if (Math.Abs((_totpTimer.Interval - interval).TotalMilliseconds) >= 10)
        {
            // Changing the interval restarts the timer, so the next tick lands
            // on (or just after) the TOTP window boundary.
            _totpTimer.Interval = interval;
        }
    }
    private static bool IsTotpField(string key)
        => key == "otp"
           || key == "TOTP Seed"
           || key == "TOTP Settings"
           || key.StartsWith("TimeOtp-", StringComparison.OrdinalIgnoreCase);

    private void RevealPasswordButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentFull is null)
        {
            return;
        }
        _passwordVisible = !_passwordVisible;
        Detail.SetPasswordVisible(_passwordVisible);
    }

    private void CopyUsernameButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentFull is not null)
        {
            CopyText(_currentFull.Username, Loc.T("Username copied"));
        }
    }

    private void CopyPasswordButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentFull is not null)
        {
            CopyText(_currentFull.PasswordSecret, Loc.T("Password copied"));
        }
    }

    private void CopyUrlButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentFull is not null)
        {
            CopyText(_currentFull.Url, Loc.T("URL copied"));
        }
    }

    private void CopyTotpButton_Click(object sender, RoutedEventArgs e)
    {
        string? code = Totp.CurrentCode;
        if (!string.IsNullOrEmpty(code))
        {
            CopyText(code, Loc.T("One-time code copied"));
        }
    }

    private void CopyCustomFieldButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(Detail.CustomFieldValue))
        {
            CopyText(Detail.CustomFieldValue, Loc.T("Custom field copied"));
        }
    }

    private void CopyText(string text, string label)
    {
        var package = new DataPackage();
        package.SetText(text);
        // Keep copied secrets out of Win+V history and cloud clipboard where
        // Windows honors the request.
        var options = new ClipboardContentOptions
        {
            IsAllowedInHistory = false,
            IsRoamable = false,
        };
        try
        {
            Clipboard.SetContentWithOptions(package, options);
        }
        catch
        {
            // Older shells may not support content options; plain copy still works.
            Clipboard.SetContent(package);
        }
        _lastClipboardText = text;
        _clipboardTimer.Stop();
        if (Settings.ClearClipboardAfter30Seconds)
        {
            _clipboardTimer.Start();
            ShowToast(Loc.T("{0} — clears in 30 seconds", label), InfoBarSeverity.Success);
        }
        else
        {
            ShowToast(label, InfoBarSeverity.Success);
        }
    }

    private async void OpenUrlButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentFull is null)
        {
            return;
        }
        if (Uri.TryCreate(_currentFull.Url, UriKind.Absolute, out Uri? uri))
        {
            await Launcher.LaunchUriAsync(uri);
        }
    }

}
