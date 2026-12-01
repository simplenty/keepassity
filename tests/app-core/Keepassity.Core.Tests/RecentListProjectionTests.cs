// SPDX-License-Identifier: GPL-3.0-or-later
using Keepassity.Core;
using Keepassity.ViewModels;

namespace Keepassity.CoreTests;

/// <summary>
/// Headless checks for the recent-database list projection and the
/// accessibility text decisions (ADR-0035 M7-04). The rules were extracted
/// verbatim from the shell; these assertions freeze their current behavior.
/// </summary>
internal static class RecentListProjectionTests
{
    public static void Run(TestCheck check, string rootDirectory)
    {
        string directory = Path.Combine(rootDirectory, "recent-projection");
        Directory.CreateDirectory(directory);
        string vaultA = Path.Combine(directory, "a.kdbx");

        // secondary text: WebDAV entries show the remote URL, local ones the path
        var webDav = new RecentDatabaseEntry
        {
            Path = vaultA, Kind = "webdav", WebDavUrl = "https://dav.example.test/a.kdbx",
        };
        check("recent projection: webdav entry shows the remote url",
            RecentDatabaseList.SecondaryText(webDav) == "WebDAV · https://dav.example.test/a.kdbx",
            RecentDatabaseList.SecondaryText(webDav));

        var webDavNoUrl = new RecentDatabaseEntry
        {
            Path = vaultA, Kind = "webdav", WebDavUrl = "",
        };
        check("recent projection: webdav entry without url falls back to the path",
            RecentDatabaseList.SecondaryText(webDavNoUrl) == vaultA);

        var local = new RecentDatabaseEntry { Path = vaultA, Kind = "local" };
        check("recent projection: local entry shows the path",
            RecentDatabaseList.SecondaryText(local) == vaultA);

        // section visibility: only on the start page with something to show
        check("recent projection: section hidden while a database is open",
            !RecentDatabaseList.SectionVisible(false, 3));
        check("recent projection: section hidden when the list is empty",
            !RecentDatabaseList.SectionVisible(true, 0));
        check("recent projection: section visible on the start page with entries",
            RecentDatabaseList.SectionVisible(true, 2));

        // remember classification mirrors the shell's legacy bridge rules
        var (kind, url, user) = RecentDatabaseList.RememberArguments(true, null, "user");
        check("recent projection: webdav source without url is remembered local",
            kind == "local" && url is null && user is null,
            kind + " " + (url ?? "<null>"));

        (kind, url, user) = RecentDatabaseList.RememberArguments(true, "", "user");
        check("recent projection: blank webdav url is remembered local",
            kind == "local" && url is null && user is null);

        (kind, url, user) = RecentDatabaseList.RememberArguments(true, "https://dav.example.test/a.kdbx", "user");
        check("recent projection: webdav source keeps url and username",
            kind == "webdav" && url == "https://dav.example.test/a.kdbx" && user == "user");

        (kind, url, user) = RecentDatabaseList.RememberArguments(false, "https://stale.example.test/x.kdbx", "user");
        check("recent projection: local source drops a stale webdav target",
            kind == "local" && url is null && user is null);

        (kind, url, user) = RecentDatabaseList.RememberArguments(false, null, null);
        check("recent projection: plain local path is remembered local",
            kind == "local" && url is null && user is null);

        // webdav detection behind the select decision
        check("recent projection: webdav entry with url opens through webdav",
            RecentDatabaseList.IsWebDavEntry(webDav));
        check("recent projection: webdav entry without url opens local",
            !RecentDatabaseList.IsWebDavEntry(webDavNoUrl));
        check("recent projection: local entry with a stray url still opens local",
            !RecentDatabaseList.IsWebDavEntry(new RecentDatabaseEntry
            {
                Path = vaultA, Kind = "local", WebDavUrl = "https://dav.example.test/a.kdbx",
            }));
        check("recent projection: kind match is case-insensitive",
            RecentDatabaseList.IsWebDavEntry(new RecentDatabaseEntry
            {
                Path = vaultA, Kind = "WebDAV", WebDavUrl = "https://dav.example.test/a.kdbx",
            }));

        // accessibility text decisions
        check("accessibility: blank announcement is skipped",
            !AccessibilityText.ShouldAnnounce("") && !AccessibilityText.ShouldAnnounce("  ") &&
            !AccessibilityText.ShouldAnnounce(null));
        check("accessibility: real announcement is raised",
            AccessibilityText.ShouldAnnounce("Database locked"));
        check("accessibility: empty help text does not override",
            !AccessibilityText.ShouldSetHelpText("") && !AccessibilityText.ShouldSetHelpText("   ") &&
            !AccessibilityText.ShouldSetHelpText(null));
        check("accessibility: real help text is set",
            AccessibilityText.ShouldSetHelpText("Opens the selected entry"));
        check("accessibility: automation id only set when present",
            !AccessibilityText.ShouldSetAutomationId("") &&
            AccessibilityText.ShouldSetAutomationId("UnlockLanguageCombo"));

        // projection over the real store: newest-first plus the projection text
        string storePath = Path.Combine(directory, "projection.json");
        var store = new RecentDatabaseStore(storePath);
        store.Remember(Path.Combine(directory, "one.kdbx"), "local");
        store.Remember(Path.Combine(directory, "two.kdbx"), "webdav",
            "https://dav.example.test/two.kdbx", "user");
        store.Remember(Path.Combine(directory, "one.kdbx"), "local");
        check("recent projection: store is newest-first after re-remember",
            store.Entries.Count == 2 && store.Entries[0].Path == Path.Combine(directory, "one.kdbx"),
            store.Entries.Count.ToString());
        check("recent projection: secondary text follows each entry's kind",
            RecentDatabaseList.SecondaryText(store.Entries[0]).EndsWith("one.kdbx") &&
            RecentDatabaseList.SecondaryText(store.Entries[1]).StartsWith("WebDAV · "));
        check("recent projection: visibility over the live store",
            RecentDatabaseList.SectionVisible(true, store.Entries.Count) &&
            !RecentDatabaseList.SectionVisible(false, store.Entries.Count));
    }
}
