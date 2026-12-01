// SPDX-License-Identifier: GPL-3.0-or-later
using Keepassity.Core;

namespace Keepassity.ViewModels;

/// <summary>
/// Pure decisions for the start page's recent-database list: the secondary
/// line, the section visibility, the remember classification and the WebDAV
/// detection. The shell builds the actual controls; these rules stay testable
/// headless (ADR-0035).
/// </summary>
public static class RecentDatabaseList
{
    /// <summary>Second line under the display name: the remote URL for a
    /// WebDAV database, otherwise the local path.</summary>
    public static string SecondaryText(RecentDatabaseEntry entry)
    {
        return IsWebDavEntry(entry)
            ? "WebDAV · " + entry.WebDavUrl
            : entry.Path;
    }

    /// <summary>The list shows only while no database is open and at least one
    /// entry exists; the unlock form takes the section's place otherwise.</summary>
    public static bool SectionVisible(bool noDatabaseOpen, int entryCount)
    {
        return noDatabaseOpen && entryCount > 0;
    }

    /// <summary>How the current database is recorded: a WebDAV source without a
    /// usable URL is stored as a plain local path; a local file never inherits
    /// a stale WebDAV target.</summary>
    public static (string Kind, string? Url, string? Username) RememberArguments(
        bool webDavSource, string? sourceWebDavUrl, string? webDavUsername)
    {
        if (webDavSource && string.IsNullOrWhiteSpace(sourceWebDavUrl))
        {
            // A local working copy without a known remote URL is just a path.
            return ("local", null, null);
        }
        return webDavSource
            ? ("webdav", sourceWebDavUrl, webDavUsername)
            : ("local", null, null);
    }

    /// <summary>An entry opens through WebDAV only when its kind says so and a
    /// remote URL is actually present.</summary>
    public static bool IsWebDavEntry(RecentDatabaseEntry entry)
    {
        return string.Equals(entry.Kind, "webdav", StringComparison.OrdinalIgnoreCase) &&
               !string.IsNullOrWhiteSpace(entry.WebDavUrl);
    }
}
