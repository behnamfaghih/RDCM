using System.IO;
using System.Security.Cryptography;
using RDCM;

internal static class DiscoveryChecks
{
    public static void RunAll(Action<string, Action> run)
    {
        run("tags: first tagged save preserves the verified pre-change inventory", () => InFolder(folder =>
        {
            var path = Path.Combine(folder, "connections.json");
            var previous = new ProfileStore(path);
            var profile = new ConnectionProfile { Name = "Before 1.2", Host = "existing.example.com" };
            previous.Save([profile]);
            var legacyBytes = File.ReadAllBytes(path);
            var legacyDirectory = Path.Combine(folder, "profile-recovery", "before-1.2.0");
            Directory.CreateDirectory(legacyDirectory);
            var legacyPath = Path.Combine(legacyDirectory,
                $"20260101T0000000000000Z-{Guid.NewGuid():N}-{Convert.ToHexString(SHA256.HashData(legacyBytes))}.json");
            File.WriteAllBytes(legacyPath, legacyBytes);
            profile.Name = "Updated during 1.2";
            previous.Save([profile]);
            var original = File.ReadAllBytes(path);

            var upgraded = new ProfileStore(path, preserveUpgradeCheckpoint: true);
            var profiles = upgraded.Load();
            profiles[0].Tags = ["Production", "SQL"];
            upgraded.Save(profiles);
            var checkpoints = upgraded.GetRecoveryPoints();
            var checkpoint = checkpoints.Single(point => point.UpgradeVersion == "1.3.0");
            var legacyCheckpoint = checkpoints.Single(point => point.UpgradeVersion == "1.2.0");
            Check(File.ReadAllBytes(checkpoint.FilePath).SequenceEqual(original));
            Check(upgraded.ReadRecoveryPoint(checkpoint).Single() is { Name: "Updated during 1.2", Tags: null });
            Check(upgraded.ReadRecoveryPoint(legacyCheckpoint).Single().Name == "Before 1.2");
            Check(upgraded.PreviewRestore(profiles, checkpoint).CanApply &&
                upgraded.PreviewRestore(profiles, legacyCheckpoint).CanApply);

            var reopened = new ProfileStore(path, preserveUpgradeCheckpoint: true);
            profiles = reopened.Load();
            Check(profiles.Single().Tags!.SequenceEqual(["Production", "SQL"]));
            var point = reopened.Apply(reopened.PreviewTagChange(profiles, "SQL", "Database"));
            Check(reopened.ReadRecoveryPoint(point).Single().Tags!.SequenceEqual(["Production", "SQL"]));
            Check(!File.ReadAllBytes(reopened.BackupPath).SequenceEqual(original));
            Check(File.ReadAllBytes(checkpoint.FilePath).SequenceEqual(original));
            Check(File.ReadAllBytes(legacyCheckpoint.FilePath).SequenceEqual(legacyBytes));
        }));
        run("discovery: quoted group filters combine with existing free text", () =>
        {
            var profile = new ConnectionProfile { Name = "Build server", Host = "build.example.com", Group = "North Finance" };
            Check(ConnectionSearch.Matches(SearchQuery.Parse("build group:\"north finance\""), profile));
            Check(!ConnectionSearch.Matches(SearchQuery.Parse("build group:South"), profile));
        });
        run("tags: normalized Unicode, duplicate spellings and limits", () =>
        {
            var profile = new ConnectionProfile { Name = "Database", Host = "db.example.com",
                Tags = ["  Cafe\u0301  ", "café", "North   Finance", "資料"] };
            Check(profile.Tags!.SequenceEqual(["Café", "North Finance", "資料"]));
            Check(new ConnectionProfile { Tags = [] }.Tags is null);
            Check(new ConnectionProfile { Tags = ["Production"] }.Tags!.Single() == "Production");
            Check(!ProfileTags.TryNormalize([new string('a', ProfileTags.MaxLength + 1)], out _));
            Check(!ProfileTags.TryNormalize(Enumerable.Range(0, ProfileTags.MaxCount + 1).Select(i => $"{i}"), out _));
            Check(!ProfileTags.TryNormalize(["Bad\nTag"], out _));
            Check(!ProfileTags.TryNormalize(["\U000E0001", "Invisible"], out _));
            Check(!ProfileTags.TryNormalize(["\u200D"], out _));
            Check(ProfileTags.TryNormalize(["👩‍💻"], out _));
        });
        run("discovery: palette preserves an open endpoint and exact saved view names", () =>
        {
            var profile = new ConnectionProfile { Name = "Production 001", Host = "old.example.com", Port = 3390 };
            var session = SessionIdentity.Capture(profile);
            profile.Host = "new.example.com";
            profile.Port = 3391;
            profile.Tags = ["Production"];
            var row = new PaletteItem(PaletteItemKind.Session, session.Name, session.Address, "", "Session", null, () => { },
                [session.Address], true) { SearchProfile = profile, SearchSession = session };
            Check(CommandPaletteSearch.Filter("host:old port:3390 tag:Production", [row]).Single() == row);
            Check(CommandPaletteSearch.Filter("host:new", [row]).Count == 0);
            var view = new PaletteItem(PaletteItemKind.SavedView, "Production", null, "", "Saved view", null, () => { }, [], false);
            var candidates = Enumerable.Range(0, 250)
                .Select(i => new PaletteItem(PaletteItemKind.Connection, $"Production {i:D3}", null, "", "", null, () => { }, [], false))
                .Append(view).ToArray();
            Check(CommandPaletteSearch.Filter("Production", candidates).First() == view);
        });
        run("discovery: tags, quotes, flags and unknown fields have predictable matches", () =>
        {
            var profile = new ConnectionProfile { Name = "Database docs:sample", Host = "db.example.com", Port = 3390,
                Group = "North Finance", Tags = ["Production", "資料", "Café \"West\""] };
            Check(ConnectionSearch.Matches(SearchQuery.Parse("prod 資料 tag:\"Cafe\u0301 \\\"West\\\"\" host:example port:3390 fav:true recent:false"), profile, true, false));
            Check(!ConnectionSearch.Matches(SearchQuery.Parse("tag:prod"), profile));
            Check(!ConnectionSearch.Matches(SearchQuery.Parse("fav:true"), profile));
            Check(ConnectionSearch.Matches(SearchQuery.Parse("docs:sample"), profile));
            foreach (var bad in new[] { "tag:", "group:\"broken", "port:-1", "recent:maybe", "\"unterminated" })
                Check(SearchQuery.Parse(bad).Error is not null && !ConnectionSearch.Matches(SearchQuery.Parse(bad), profile));
        });
        run("tags: export, import, verified recovery and metadata-only changes", () => InFolder(folder =>
        {
            var export = Path.Combine(folder, "export.json");
            var store = new ProfileStore(Path.Combine(folder, "connections.json"));
            var a = new ConnectionProfile { Name = "Database", Host = "db.example.com", Tags = ["Production", "SQL"] };
            var b = new ConnectionProfile { Name = "Web", Host = "web.example.com", Tags = ["Production"] };
            store.Save([a]);
            ProfileStore.Export(export, [b]);
            var import = store.PreviewImport([a], export);
            Check(import.Rows.Single().Reason.Contains("Production"));
            Check(store.Load().Single().Tags!.Contains("SQL"));
            var point = store.Apply(import);
            var inventory = store.Load();
            var rename = store.PreviewTagChange(inventory, "Production", "Live");
            Check(rename.Rows.Count == 2 && rename.Rows.All(row => row.Reason.Contains("Live")));
            var beforeRename = store.Apply(rename);
            var updated = store.Load();
            Check(updated.Select(profile => profile.Id).SequenceEqual(inventory.Select(profile => profile.Id)));
            Check(updated.All(profile => profile.Tags!.Contains("Live")));
            var delete = store.PreviewTagChange(updated, "SQL", null);
            store.Apply(delete);
            var restore = store.PreviewRestore(store.Load(), beforeRename);
            Check(restore.Rows.Count(row => row.Action == "Replace" && row.Reason.Contains("Tags")) == 2);
            store.Apply(restore);
            Check(store.Load().Single(profile => profile.Id == a.Id).Tags!.Contains("SQL"));
            Check(store.ReadRecoveryPoint(point).Single().Tags!.Contains("Production"));
        }));
        run("tags: explicit restore preserves corrupt input without creating an unusable upgrade checkpoint", () => InFolder(folder =>
        {
            var path = Path.Combine(folder, "connections.json");
            var store = new ProfileStore(path);
            var legacy = new ConnectionProfile { Name = "Legacy", Host = "old.example.com", Tags = ["Existing"] };
            store.Save([legacy]);
            var point = store.Apply(store.PreviewTagChange([legacy], "Existing", "Renamed"));
            File.Delete(store.BackupPath);
            const string corrupt = """[{"Name":"Legacy","Host":"old.example.com","Tags":["bad\nname"]}]""";
            File.WriteAllText(path, corrupt);
            var recovering = new ProfileStore(path, preserveUpgradeCheckpoint: true);
            Throws<System.Text.Json.JsonException>(() => recovering.Load());
            Throws<InvalidDataException>(() => recovering.Save([legacy]));
            recovering.Apply(recovering.PreviewRestore([], point));
            Check(recovering.PreservedCorruptPath is { } preserved && File.ReadAllText(preserved) == corrupt);
            var restarted = new ProfileStore(path, preserveUpgradeCheckpoint: true);
            var current = restarted.Load();
            restarted.Save(current);
            Check(restarted.GetRecoveryPoints().Any(candidate => candidate.IsUpgradeCheckpoint) &&
                restarted.Load().Single().Tags!.Contains("Existing"));
        }));
        run("tags: old profiles load and malformed tag data keeps the previous inventory", () => InFolder(folder =>
        {
            var store = new ProfileStore(Path.Combine(folder, "connections.json"));
            var old = new ConnectionProfile { Name = "Legacy", Host = "old.example.com" };
            store.Save([old]);
            Check(store.Load().Single().Tags is null);
            store.Save([old]);
            var damaged = """[{"Name":"Legacy","Host":"old.example.com","Tags":["bad\nname"]}]""";
            File.WriteAllText(store.FilePath, damaged);
            Check(store.Load().Single().Name == "Legacy" && store.RecoveredFromBackup);
            Check(File.ReadAllText(store.FilePath) == damaged);
            var plan = ProfileChangePlan.Import([], ProfileStore.Deserialize(damaged));
            Check(!plan.CanApply && plan.Rows.Single().Reason.Contains("tag", StringComparison.OrdinalIgnoreCase));
        }));
        run("saved views: lifecycle, duplicate checks, restart, recovery and unknown version", () => InFolder(folder =>
        {
            var file = Path.Combine(folder, "savedviews.json");
            var store = new SavedViewStore(file);
            var view = new SavedView(Guid.NewGuid(), "Finance", "tag:SQL", ConnectionListMode.Favorites);
            Check(store.Load().Count == 0);
            Throws<InvalidDataException>(() => store.Save([view with { Name = "\U000E0001" }]));
            Throws<InvalidDataException>(() => store.Save([view with { Name = "\u0301" }]));
            store.Save([view]);
            var changed = view with { Name = "Databases", Search = "group:Finance" };
            var copy = changed with { Id = Guid.NewGuid(), Name = "Databases (copy)" };
            store.Save([changed, copy]);
            Check(new SavedViewStore(file).Load().SequenceEqual([changed, copy]));
            Throws<InvalidDataException>(() => store.Save([changed, view]));
            Throws<InvalidDataException>(() => store.Save([changed, copy with { Name = "databases" }]));
            store.Save([copy]);
            File.WriteAllText(file, """{"Version":1,"Views":[{"Id":"11111111-1111-1111-1111-111111111111","Name":"Finance","Search":"tag:SQL"}]}""");
            Check(store.Load().SequenceEqual([changed, copy]) && store.RecoveredFromBackup);
            File.WriteAllText(file, "damaged");
            Check(store.Load().Count == 2 && store.RecoveredFromBackup);
            store.Save([view]);
            Check(store.Load().Single() == view && File.Exists(file + ".bak"));
            File.WriteAllText(file, """{"Version":9,"Views":[]}""");
            Throws<NotSupportedException>(() => store.Load());
            Throws<NotSupportedException>(() => store.Save([]));
            Check(File.ReadAllText(file).Contains("9"));
        }));
        run("saved views: oversized recovery, preserved future backup and concurrent writers", () => InFolder(folder =>
        {
            var file = Path.Combine(folder, "savedviews.json");
            var store = new SavedViewStore(file);
            var view = new SavedView(Guid.NewGuid(), "First", "tag:SQL", ConnectionListMode.All);
            store.Save([view]);
            store.Save([view with { Name = "Second" }]);
            using (var oversized = File.Create(file)) oversized.SetLength(9 * 1024 * 1024);
            Check(store.Load().Single() == view && store.RecoveredFromBackup);
            store.Save([view]);
            Check(Directory.GetFiles(folder, "*.corrupt-*").Single() is { } preserved && new FileInfo(preserved).Length == 9 * 1024 * 1024);
            const string future = """{"Version":2,"Views":[]}""";
            File.WriteAllText(file + ".bak", future);
            Throws<NotSupportedException>(() => store.Save([view with { Name = "Blocked" }]));
            Check(File.ReadAllText(file + ".bak") == future && store.Load().Single() == view);
            File.Delete(file + ".bak");
            using var barrier = new Barrier(2);
            var writers = Enumerable.Range(0, 2).Select(index => Task.Run(() =>
            {
                var writer = new SavedViewStore(file);
                writer.Load();
                if (!barrier.SignalAndWait(TimeSpan.FromSeconds(10))) throw new InvalidOperationException("Concurrent test timed out.");
                try { writer.Save([view with { Name = $"Writer {index}" }]); return true; }
                catch (InvalidDataException) { return false; }
            })).ToArray();
            Task.WaitAll(writers);
            Check(writers.Count(result => result.Result) == 1);
        }));
        run("tags: a locked export target keeps the previous tagged export", () => InFolder(folder =>
        {
            var target = Path.Combine(folder, "profiles.json");
            var profile = new ConnectionProfile { Name = "Database", Host = "db.example.com", Tags = ["Production"] };
            ProfileStore.Export(target, [profile]);
            using (var held = File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                profile.Tags = ["Testing"];
                var blocked = false;
                try { ProfileStore.Export(target, [profile]); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { blocked = true; }
                Check(blocked);
            }
            Check(ProfileStore.ReadImport(target).Single().Tags!.Contains("Production"));
            Check(Directory.GetFiles(folder, "*.tmp").Length == 0);
        }));
    }

    private static void InFolder(Action<string> action)
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-discovery-tests-");
        try { action(folder.FullName); }
        finally { folder.Delete(recursive: true); }
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected exception was not raised.");
    }

    internal static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Discovery expectation failed.");
    }
}
