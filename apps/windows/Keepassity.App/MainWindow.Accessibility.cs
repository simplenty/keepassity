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
    // ------------------------------------------------------ accessibility

    /// <summary>
    /// Writes a short status message to the hidden live region and raises both a
    /// live-region change and a UIA notification so screen readers announce
    /// unlock, save, sync and lock results instead of the user having to find
    /// the toast by hand.
    /// </summary>
    private void Announce(string message)
    {
        if (!AccessibilityText.ShouldAnnounce(message))
        {
            return;
        }
        try
        {
            StatusAnnouncement.Text = message;
            AutomationPeer? peer = GetOrCreateAutomationPeer(StatusAnnouncement);
            if (peer is null)
            {
                if (!_announcePeerWarningLogged)
                {
                    _announcePeerWarningLogged = true;
                    AppLog.Warn("screen-reader announcement: no automation peer available");
                }
            }
            else
            {
                peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                peer.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted,
                    AutomationNotificationProcessing.ImportantMostRecent, message,
                    "keepassity.status");
            }
            // Raising the same event on the now-visible toast gives screen readers
            // a second, on-screen live-region source for the announcement.
            if (Toast.IsOpen)
            {
                GetOrCreateAutomationPeer(Toast)
                    ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"screen-reader announcement failed: {ex.GetType().Name}");
        }
    }

    private static AutomationPeer? GetOrCreateAutomationPeer(FrameworkElement element)
        => FrameworkElementAutomationPeer.FromElement(element) ??
           FrameworkElementAutomationPeer.CreatePeerForElement(element);

    private static void SetButtonAutomation(Button button, string name, string? helpText = null,
        string? automationId = null)
    {
        AutomationProperties.SetName(button, name);
        if (AccessibilityText.ShouldSetHelpText(helpText))
        {
            AutomationProperties.SetHelpText(button, helpText);
        }
        if (AccessibilityText.ShouldSetAutomationId(automationId))
        {
            AutomationProperties.SetAutomationId(button, automationId);
        }
    }
}
