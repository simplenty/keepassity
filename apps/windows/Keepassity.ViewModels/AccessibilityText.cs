// SPDX-License-Identifier: GPL-3.0-or-later

namespace Keepassity.ViewModels;

/// <summary>
/// Pure accessibility-text decisions. The shell owns the UIA peers and the
/// live-region controls; the rules for when an announcement is worth raising
/// and how automated names are assembled live here so they stay testable
/// headless (ADR-0035).
/// </summary>
public static class AccessibilityText
{
    /// <summary>Blank or whitespace announcements would clear the live region
    /// without telling the user anything, so they are skipped.</summary>
    public static bool ShouldAnnounce(string? message)
    {
        return !string.IsNullOrWhiteSpace(message);
    }

    /// <summary>Help text is only set when it says something; an empty help
    /// text must not override a meaningful one.</summary>
    public static bool ShouldSetHelpText(string? helpText)
    {
        return !string.IsNullOrWhiteSpace(helpText);
    }

    /// <summary>The automation id is only set when present.</summary>
    public static bool ShouldSetAutomationId(string? automationId)
    {
        return !string.IsNullOrWhiteSpace(automationId);
    }
}
