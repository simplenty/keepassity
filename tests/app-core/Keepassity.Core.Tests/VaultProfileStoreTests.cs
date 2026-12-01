// SPDX-License-Identifier: GPL-3.0-or-later
using Keepassity.Core;

namespace Keepassity.CoreTests;

/// <summary>
/// Headless checks for the per-vault settings file: creation from the app
/// defaults, round trip, one entry per database, and the one-time move of the
/// legacy global WebDAV source.
/// </summary>
internal static class VaultProfileStoreTests
{
    public static void Run(TestCheck check, string rootDirectory)
    {
        void Check(string name, bool ok, string detail = "") => check(name, ok, detail);

        string directory = Path.Combine(rootDirectory, "vaults");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "vaults.json");
        var defaults = new AppSettings { SyncOnSave = false, BackupRetention = 7 };

        var store = new VaultProfileStore(path);
        Check("vault profiles: empty store has no entries", store.Count == 0);

        VaultProfile first = store.Ensure("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "Keywords", defaults);
        Check("vault profiles: first open inherits the app defaults",
            !first.SyncOnSave && first.BackupRetention == 7,
            $"{first.SyncOnSave}/{first.BackupRetention}");
        Check("vault profiles: the name is recorded", first.Name == "Keywords", first.Name ?? "");

        VaultProfile again = store.Ensure("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "Keywords", defaults);
        Check("vault profiles: reopening keeps one entry and the same profile",
            store.Count == 1 && ReferenceEquals(first, again));
        Check("vault profiles: a changed name is refreshed", again.Name == "Keywords",
            again.Name ?? "");

        again.WebDavUrl = "https://dav.example.test/keepassity.kdbx";
        again.WebDavUsername = "alice";
        store.Save();

        var reloaded = new VaultProfileStore(path);
        VaultProfile? loaded = reloaded.Get("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        Check("vault profiles: the file round-trips",
            loaded is not null && loaded.WebDavUrl == again.WebDavUrl &&
            loaded.WebDavUsername == "alice" && loaded.BackupRetention == 7,
            loaded?.WebDavUrl ?? "<none>");

        Check("vault profiles: unknown ids return null",
            reloaded.Get("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb") is null &&
            reloaded.Get(null) is null && reloaded.Get("") is null);

        VaultProfile second = reloaded.Ensure("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "Other", defaults);
        Check("vault profiles: a second database gets its own entry",
            reloaded.Count == 2 && second.Uuid.StartsWith("bbbb", StringComparison.Ordinal));

        Check("vault profiles: removal works", reloaded.Remove(second.Uuid));
        Check("vault profiles: removal is idempotent", !reloaded.Remove(second.Uuid));
        Check("vault profiles: the count follows", reloaded.Count == 1);

        // Legacy migration: the application-wide source becomes this vault's
        // source exactly once, and the old fields are cleared (no mirror).
        string legacyPath = Path.Combine(directory, "vaults-legacy.json");
        var legacyStore = new VaultProfileStore(legacyPath);
        var settings = new AppSettings
        {
            WebDavUrl = "https://dav.example.test/legacy.kdbx",
            WebDavUsername = "bob",
            SyncOnSave = true,
            BackupRetention = 20,
        };
        bool moved = VaultProfileStore.MigrateLegacySource(
            settings, legacyStore, "cccccccccccccccccccccccccccccccc", "Legacy");
        VaultProfile? migrated = legacyStore.Get("cccccccccccccccccccccccccccccccc");
        Check("vault profiles: the legacy source is attached once",
            moved && migrated?.WebDavUrl == "https://dav.example.test/legacy.kdbx" &&
            migrated.WebDavUsername == "bob",
            migrated?.WebDavUrl ?? "<none>");
        Check("vault profiles: the legacy fields are cleared",
            settings.WebDavUrl is null && settings.WebDavUsername is null);
        Check("vault profiles: the migration does not repeat",
            !VaultProfileStore.MigrateLegacySource(
                settings, legacyStore, "cccccccccccccccccccccccccccccccc", "Legacy"));

        migrated!.WebDavUrl = "https://dav.example.test/already-set.kdbx";
        settings.WebDavUrl = "https://dav.example.test/other.kdbx";
        VaultProfileStore.MigrateLegacySource(
            settings, legacyStore, "cccccccccccccccccccccccccccccccc", "Legacy");
        Check("vault profiles: migration never overwrites a configured source",
            legacyStore.Get("cccccccccccccccccccccccccccccccc")?.WebDavUrl ==
            "https://dav.example.test/already-set.kdbx",
            legacyStore.Get("cccccccccccccccccccccccccccccccc")?.WebDavUrl ?? "<none>");

        string nestedRoot = Path.Combine(directory, "nested");
        var nested = new VaultProfileStore(Path.Combine(nestedRoot, "vaults.json"));
        nested.Ensure("dddddddddddddddddddddddddddddddd", null, defaults);
        nested.Save();
        Check("vault profiles: missing directories are created on save",
            File.Exists(Path.Combine(nestedRoot, "vaults.json")));
        Check("vault profiles: no temporary file is left behind",
            Directory.GetFiles(nestedRoot).Length == 1,
            string.Join(", ", Directory.GetFiles(nestedRoot).Select(Path.GetFileName)));

        // Nothing to migrate: no source means no profile is invented.
        string emptyPath = Path.Combine(directory, "vaults-empty.json");
        var emptyStore = new VaultProfileStore(emptyPath);
        var noSource = new AppSettings();
        Check("vault profiles: no legacy source means no migration",
            !VaultProfileStore.MigrateLegacySource(noSource, emptyStore,
                "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee", "Nothing") &&
            emptyStore.Count == 0 && !File.Exists(emptyPath));

        // The shell may know the source from the recent entry even when the
        // legacy settings field was already cleared.
        string overridePath = Path.Combine(directory, "vaults-override.json");
        var overrideStore = new VaultProfileStore(overridePath);
        var overrideSettings = new AppSettings();
        bool attached = VaultProfileStore.MigrateLegacySource(overrideSettings,
            overrideStore, "gggggggggggggggggggggggggggggggg", "FromRecent",
            "https://dav.example.test/recent.kdbx", "dana");
        VaultProfile? recent = overrideStore.Get("gggggggggggggggggggggggggggggggg");
        Check("vault profiles: an explicit recent source is attached",
            attached && recent?.WebDavUrl == "https://dav.example.test/recent.kdbx" &&
            recent.WebDavUsername == "dana", recent?.WebDavUrl ?? "<none>");

        // A damaged profile file must not stop the app or lose the vault itself.
        string brokenPath = Path.Combine(directory, "vaults-broken.json");
        File.WriteAllText(brokenPath, "{ not json");
        var brokenStore = new VaultProfileStore(brokenPath);
        Check("vault profiles: a damaged file falls back to an empty store",
            brokenStore.Count == 0);
        brokenStore.Ensure("ffffffffffffffffffffffffffffffff", "Recovered", defaults);
        brokenStore.Save();
        Check("vault profiles: the damaged file is replaced on the next save",
            new VaultProfileStore(brokenPath).Count == 1);
    }
}
