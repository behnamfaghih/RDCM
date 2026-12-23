using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json.Nodes;
using System.Windows;
using RDCM;

/// <summary>Data written by a newer RDCM is never silently dropped, partly overwritten, or carried into exports.</summary>
internal static class ForwardCompatibilityChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Canary = "canary-value-not-a-real-secret-41d7";

    public static void RunAll(Action<string, Action> run)
    {
        run("forward compatibility: profiles and settings from 1.0 to this version load as recognised and survive saves", ExistingFormats);
        run("forward compatibility: a file with unknown and nested profile members is kept aside unchanged when saved", UnknownProfileMembers);
        run("forward compatibility: a backup with newer members is moved aside instead of being overwritten", NewerBackupMovedAside);
        run("forward compatibility: a failed save leaves the newer file and backup unchanged and can be retried", FailedSave);
        run("forward compatibility: an external change still refuses a save that would keep the newer file aside", StaleSource);
        run("forward compatibility: a refused or failed save leaves a newer backup where recovery expects it", NewerBackupKeptOnFailure);
        run("forward compatibility: a newer-format profile file is never read partly, recovered over or replaced", NewerFormat);
        run("forward compatibility: damaged profiles still recover from a backup with newer members and keep both copies", DamagedWithNewerBackup);
        run("forward compatibility: a newer-format backup doesn't block restoring damaged profiles, and is kept", DamagedWithNewerFormatBackup);
        run("forward compatibility: credential-like members aren't imported, exported, backed up, checkpointed or shown", SensitiveMembers);
        run("forward compatibility: settings with unknown members keep known values and are kept aside unchanged when saved", UnknownSettings);
        run("forward compatibility: saved views with unknown members are reported as newer and left untouched", UnknownSavedViews);
        run("forward compatibility: templates with unknown members are kept as a separate copy, never dropped", UnknownTemplates);
        run("forward compatibility D8: object roots without Version cannot be overwritten or discarded", Versionless);
        run("forward compatibility D9: rotation keeps intervening writes and newer template backups byte for byte", Rotation);
        run("forward compatibility D10: unusual property names stay out of diagnostic messages", UntrustedNames);
        run("forward compatibility: a backup holding details an older version dropped is kept, byte for byte, by the next save", DroppedDetailsKept);
        run("forward compatibility: a failed or contended rotation keeps the backup with dropped details, and a retry keeps it once", DroppedDetailsFailureAndRetry);
        run("forward compatibility: ordinary edits, deletions and older-only data keep no extra copy of the backup", DroppedDetailsNegativeControls);
        run("forward compatibility: a save adding a later detail or removing profiles keeps the dropped details first, across failure, contention and reopening", DroppedDetailsProtectedBeforeCommit);
        run("forward compatibility: a protected backup goes back after a failed save only while the primary is provably unchanged", ProtectedBackupRollback);
        run("forward compatibility: null entries load, recover, rotate and checkpoint as invalid rows without failing the store", NullEntries);
        run("forward compatibility: well-formed data nested beyond the supported depth is newer data, never damage, and is kept", OverDepth);
        run("forward compatibility: an object-root profile file nested beyond the scan is refused, never recovered over, saved or restored over", ObjectRootBeyondScan);
        run("forward compatibility: an over-depth saved-views backup keeps its exact bytes across contention and retry", OverDepthSavedViewsBackup);
    }

    // A profile file whose top level is an object is a newer format however deep it is. Nesting beyond the bounded
    // scan must not turn it into damage that a usable backup recovers over.
    private static void ObjectRootBeyondScan() => WithFolder(folder =>
    {
        var path = SeedProfiles(folder, "Lab");
        var seed = new ProfileStore(path);
        seed.Apply(seed.PreviewImport(seed.Load(), WriteImport(folder, """[{"Name":"Imported","Host":"fictional.example.test"}]""")));
        Require(new ProfileStore(path + ".bak").Load().Count > 0, "The fixture's backup isn't usable.");
        File.WriteAllText(path, "{\"Profiles\":[],\"" + Canary + "\":" + Nest(StoredJson.ScanDepth + 10) + "}");
        var before = Fingerprints(path, path + ".bak");
        var points = RecoveryFiles(folder).Length;
        var others = Directory.GetFiles(folder).Length;

        var store = new ProfileStore(path);
        var load = Try(() => store.Load());
        Require(load is NotSupportedException && !store.RecoveredFromBackup && !load.Message.Contains(Canary) &&
            !store.MatchesWorkspaceRevision(Hash(File.ReadAllBytes(path))),
            "An object root nested beyond the scan was treated as damage and recovered over from the backup.");
        var save = Try(() => store.Save([Profile("Replacement")]));
        Require(save is NotSupportedException && !save.Message.Contains(Canary), "An ordinary save replaced the object root nested beyond the scan.");
        var restore = Try(() => store.Apply(store.PreviewRestore([], store.GetRecoveryPoints().First())));
        Require(restore is NotSupportedException && !restore.Message.Contains(Canary), "A reviewed restore replaced the object root nested beyond the scan.");
        Require(Fingerprints(path, path + ".bak").SequenceEqual(before) && RecoveryFiles(folder).Length == points &&
            Directory.GetFiles(folder).Length == others, "A refused change wrote, moved or added a file.");

        // Negative control: an object root damaged within the supported depth is ordinary damage. It still recovers from
        // the backup, and the next save keeps it by its bytes.
        File.WriteAllText(path, "{\"Profiles\":[{\"" + Canary + "\":");
        var damaged = File.ReadAllBytes(path);
        var recovering = new ProfileStore(path);
        var recovered = recovering.Load();
        Require(recovering.RecoveredFromBackup && recovered.Count > 0, "A shallowly damaged object root didn't recover from the backup.");
        recovering.Save(recovered);
        Require(File.ReadAllBytes(recovering.PreservedCorruptPath!).SequenceEqual(damaged), "The shallowly damaged object root wasn't kept.");
    });

    // Saved views rotate the previous primary into the backup on an ordinary save. Well-formed data nested beyond the
    // supported depth is a later version's, so the backup's exact bytes must survive: refused or kept aside, once.
    private static void OverDepthSavedViewsBackup()
    {
        static (string Path, string Valid) Seed(string folder)
        {
            var path = Path.Combine(folder, "savedviews.json");
            var writer = new SavedViewStore(path);
            writer.Save([new SavedView(Guid.NewGuid(), "First", "", ConnectionListMode.All)]);
            writer.Save([new SavedView(Guid.NewGuid(), "Second", "", ConnectionListMode.All)]);
            return (path, File.ReadAllText(path));
        }
        static int Holding(string folder, byte[] data) =>
            Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Count(file => File.ReadAllBytes(file).SequenceEqual(data));

        // Control: an ordinarily damaged backup, or a well-formed one this version reads but rejects, is replaced by the
        // previous primary, and nothing extra is kept.
        foreach (var ordinary in new[] { "{ damaged", """{"Version":1,"Views":null}""" })
            WithFolder(folder =>
            {
                var (path, _) = Seed(folder);
                File.WriteAllText(path + ".bak", ordinary);
                var previous = File.ReadAllBytes(path);
                var store = new SavedViewStore(path);
                store.Save([.. store.Load(), new SavedView(Guid.NewGuid(), "Third", "", ConnectionListMode.All)]);
                Require(File.ReadAllBytes(path + ".bak").SequenceEqual(previous) && Directory.GetFiles(folder).Length == 2,
                    "A damaged saved-views backup wasn't replaced normally.");
            });

        WithFolder(folder =>
        {
            var (path, valid) = Seed(folder);
            File.WriteAllText(path + ".bak", "{\"Version\":1,\"Views\":[],\"" + Canary + "\":" + Nest(200) + "}");
            var deep = File.ReadAllBytes(path + ".bak");

            // Contention: another writer changes the primary after this window read it. The save is refused before
            // anything moves.
            var store = new SavedViewStore(path);
            var views = store.Load();
            var outside = valid.Replace("Second", "Outside", StringComparison.Ordinal);
            File.WriteAllText(path, outside);
            Require(Try(() => store.Save([.. views, new SavedView(Guid.NewGuid(), "Third", "", ConnectionListMode.All)])) is InvalidDataException &&
                File.ReadAllText(path) == outside && File.ReadAllBytes(path + ".bak").SequenceEqual(deep),
                "A contended save changed the primary or the over-depth backup.");

            // Retry, twice: each ordinary save is either refused or completes, and the backup's bytes survive exactly once.
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                var retry = new SavedViewStore(path);
                var failure = Try(() => retry.Save([.. retry.Load(), new SavedView(Guid.NewGuid(), $"Retry {attempt}", "", ConnectionListMode.All)]));
                Require(failure is null or NotSupportedException && (failure is null || !failure.Message.Contains(Canary)),
                    $"Retry {attempt}: the save failed unexpectedly or quoted the backup.");
                Require(Holding(folder, deep) == 1, $"Retry {attempt}: the over-depth saved-views backup was lost or copied again.");
            }
        });
    }

    // A JSON row for a 1.5.3-format profile, with extra members appended verbatim.
    private static string Row(Guid id, string extra = "") =>
        "{\"Id\":\"" + id + "\",\"Name\":\"Lab\",\"Host\":\"fictional.example.test\",\"Port\":3389,\"Username\":\"\",\"Group\":\"Lab\",\"Notes\":\"\"" + extra + "}";

    private static string Nest(int depth) => new string('[', depth) + new string(']', depth);

    private static StoredJson.Shape Classify(string json) => StoredJson.Classify(System.Text.Encoding.UTF8.GetBytes(json));

    // A null entry is an invalid row: the store returns it and the window skips and counts it, as in 1.5.3. The store's
    // own bookkeeping must skip it too: on load, when judging a displaced backup, and when keeping an upgrade checkpoint.
    private static void NullEntries()
    {
        // Primary load, then ordinary saves: the rows come back as before, the next save rotates the file into the backup
        // by its bytes, and an outside change is still refused.
        WithFolder(folder =>
        {
            var path = Path.Combine(folder, "connections.json");
            var id = Guid.NewGuid();
            File.WriteAllText(path, $"[null,{Row(id)},null]");
            var original = File.ReadAllBytes(path);
            var store = new ProfileStore(path);
            var loaded = store.Load();
            Require(loaded.Count == 3 && loaded[0] is null && loaded[2] is null && loaded[1].Id == id && store.UnrecognisedField is null &&
                !store.RecoveredFromBackup && store.MatchesWorkspaceRevision(Hash(original)),
                "A primary with null entries didn't load its rows as before.");
            var usable = loaded.OfType<ConnectionProfile>().ToList();
            usable[0].Notes = "Edited";
            store.Save(usable);
            Require(File.ReadAllBytes(path + ".bak").SequenceEqual(original) && NewerCopies(folder).Length == 0 &&
                store.PreservedNewerDataPath is null, "The save didn't rotate the primary with null entries into the backup unchanged.");
            var outside = $"[null,{Row(id)}]";
            File.WriteAllText(path, outside);
            Require(Try(() => store.Save(usable)) is ProfileSourceChangedException && File.ReadAllText(path) == outside,
                "A save after an outside change wasn't refused.");
        });

        // A backup with a null entry and details 1.5.3 dropped is still kept, byte for byte, by the next save.
        WithFolder(folder =>
        {
            var path = SeedLaterDetails(folder);
            SaveAsRelease153(path, _ => { });
            var backup = path + ".bak";
            var rows = (JsonArray)JsonNode.Parse(File.ReadAllText(backup))!;
            rows.Insert(0, null);
            File.WriteAllText(backup, rows.ToJsonString());
            var expected = File.ReadAllBytes(backup);
            var store = new ProfileStore(path);
            store.Save(store.Load());
            Require(NewerCopies(folder) is [var kept] && File.ReadAllBytes(kept).SequenceEqual(expected) &&
                SamePath(store.PreservedNewerDataPath, kept) && store.PreservedBackupHadDroppedDetails,
                "A backup with a null entry and dropped details wasn't kept by its bytes.");
        });

        // Recovery from a backup with a null entry keeps the damaged file, and the following ordinary save rotates normally.
        WithFolder(folder =>
        {
            var path = Path.Combine(folder, "connections.json");
            var id = Guid.NewGuid();
            File.WriteAllText(path + ".bak", $"[null,{Row(id)}]");
            File.WriteAllText(path, "[{ damaged");
            var damaged = File.ReadAllBytes(path);
            var backup = File.ReadAllBytes(path + ".bak");
            var store = new ProfileStore(path);
            var recovered = store.Load();
            Require(store.RecoveredFromBackup && recovered.Count == 2 && recovered[0] is null && recovered[1].Id == id,
                "The backup with a null entry wasn't recovered as before.");
            store.Save(recovered.OfType<ConnectionProfile>().ToList());
            Require(File.ReadAllBytes(store.PreservedCorruptPath!).SequenceEqual(damaged) && File.ReadAllBytes(path + ".bak").SequenceEqual(backup),
                "Recovering lost the damaged file or changed the backup.");
            var saved = File.ReadAllBytes(path);
            store.Save(store.Load());
            Require(File.ReadAllBytes(path + ".bak").SequenceEqual(saved) && NewerCopies(folder).Length == 0,
                "The save after recovery didn't replace the recognised backup with a null entry normally.");
        });

        // The first save with display preferences keeps the file with its null entry, unchanged, as the 1.7.0 checkpoint.
        WithFolder(folder =>
        {
            var path = Path.Combine(folder, "connections.json");
            File.WriteAllText(path, $"[null,{Row(Guid.NewGuid())}]");
            var original = File.ReadAllBytes(path);
            var store = new ProfileStore(path, preserveUpgradeCheckpoint: true);
            var usable = store.Load().OfType<ConnectionProfile>().ToList();
            usable[0].Display = LaterDisplay;
            store.Save(usable);
            var directory = Path.Combine(folder, "profile-recovery", $"before-{ProfileStore.DisplayCheckpointVersion}");
            Require(Directory.GetFiles(directory, "*.json") is [var checkpoint] && File.ReadAllBytes(checkpoint).SequenceEqual(original),
                "The display checkpoint wasn't kept from the file with a null entry.");
        });
    }

    // System.Text.Json reads 64 nested containers. Well-formed data nested deeper came from a later version or another
    // program, so it is newer data: never recovered over, replaced or rotated away. Data damaged only beyond that depth,
    // or nested beyond the bounded scan, is uncertain: a backup like it is kept, a primary like it stays recoverable.
    private static void OverDepth()
    {
        var deep = Nest(200);
        Require(Try(() => System.Text.Json.JsonDocument.Parse(Nest(64)).Dispose()) is null &&
            Try(() => System.Text.Json.JsonDocument.Parse(Nest(65)).Dispose()) is System.Text.Json.JsonException &&
            Classify(Nest(64)) == StoredJson.Shape.Damaged && Classify(Nest(65)) == StoredJson.Shape.Newer &&
            Classify("﻿{\"Future\":1}") == StoredJson.Shape.Newer && Classify(deep) == StoredJson.Shape.Newer &&
            Classify(new string('[', 200)) == StoredJson.Shape.Uncertain &&
            Classify(Nest(StoredJson.ScanDepth + 10)) == StoredJson.Shape.Uncertain &&
            Classify("[{ damaged") == StoredJson.Shape.Damaged && Classify("{") == StoredJson.Shape.Damaged &&
            Classify("[1]") == StoredJson.Shape.Damaged && Classify("") == StoredJson.Shape.Damaged &&
            Classify(Nest(3) + " trailing") == StoredJson.Shape.Damaged,
            "Stored JSON was classified against the wrong depth, or shallow damage was taken for newer data.");

        var objectRoot = "{\"Profiles\":[],\"" + Canary + "\":" + deep + "}";
        var arrayRoot = "[" + Row(Guid.NewGuid(), ",\"" + Canary + "\":" + deep) + "]";

        // An over-depth primary is refused like a newer format: not recovered over, saved over or restored over, and
        // the refusal quotes nothing from the file.
        foreach (var future in new[] { objectRoot, arrayRoot })
            WithFolder(folder =>
            {
                var path = SeedProfiles(folder, "Lab");
                var seed = new ProfileStore(path);
                seed.Apply(seed.PreviewImport(seed.Load(), WriteImport(folder, """[{"Name":"Imported","Host":"fictional.example.test"}]""")));
                File.WriteAllText(path, future);
                var before = Fingerprints(path, path + ".bak");
                var points = RecoveryFiles(folder).Length;
                var store = new ProfileStore(path);
                var failure = Try(() => store.Load());
                Require(failure is NotSupportedException && !store.RecoveredFromBackup && !failure.Message.Contains(Canary) &&
                    !store.MatchesWorkspaceRevision(Hash(File.ReadAllBytes(path))), "An over-depth primary was treated as damage.");
                var restore = store.PreviewRestore([], store.GetRecoveryPoints().First());
                Require(Try(() => store.Apply(restore)) is NotSupportedException && Try(() => store.Save([Profile("Replacement")])) is NotSupportedException &&
                    Fingerprints(path, path + ".bak").SequenceEqual(before) && RecoveryFiles(folder).Length == points && NewerCopies(folder).Length == 0,
                    "A restore or save replaced an over-depth primary, or wrote a file.");
            });

        // A primary damaged only beyond the supported depth stays recoverable, and is kept by its bytes.
        WithFolder(folder =>
        {
            var path = SeedProfiles(folder, "Lab");
            File.WriteAllText(path, "[" + Row(Guid.NewGuid(), ",\"Future\":" + new string('[', 200)));
            var damaged = File.ReadAllBytes(path);
            var store = new ProfileStore(path);
            var recovered = store.Load();
            Require(store.RecoveredFromBackup && recovered.Single().Name == "Lab", "A primary damaged beyond the depth didn't recover.");
            store.Save(recovered);
            Require(File.ReadAllBytes(store.PreservedCorruptPath!).SequenceEqual(damaged), "The damaged over-depth primary wasn't kept.");
        });

        // A backup displaced by an ordinary save: over-depth and uncertain data is kept once, byte for byte, and reported;
        // ordinary damage is replaced as before.
        foreach (var (name, content, kept) in new (string, string, bool)[]
        {
            ("over-depth object", objectRoot, true),
            ("over-depth array", arrayRoot, true),
            ("damaged beyond the supported depth", "[" + new string('[', 200), true),
            ("nested beyond the scan", Nest(StoredJson.ScanDepth + 10), true),
            ("shallow damage", "[{ damaged", false),
            ("well-formed but invalid", "[1]", false),
            ("truncated object", "{", false),
        })
            WithFolder(folder =>
            {
                var path = SeedProfiles(folder, "Lab");
                File.WriteAllText(path + ".bak", content);
                var backup = File.ReadAllBytes(path + ".bak");
                var primary = File.ReadAllBytes(path);
                var store = new ProfileStore(path);
                var profiles = store.Load();
                Require(!store.RecoveredFromBackup && profiles.Single().Name == "Lab", $"{name}: the valid primary wasn't used.");
                profiles[0].Notes = "Edited";
                store.Save(profiles);
                Require(File.ReadAllBytes(path + ".bak").SequenceEqual(primary), $"{name}: the previous primary didn't rotate into the backup.");
                if (kept)
                    Require(NewerCopies(folder) is [var copy] && File.ReadAllBytes(copy).SequenceEqual(backup) &&
                        SamePath(store.PreservedNewerDataPath, copy) && !store.PreservedBackupHadDroppedDetails,
                        $"{name}: the backup wasn't kept by its bytes and reported.");
                else
                    Require(NewerCopies(folder).Length == 0 && store.PreservedNewerDataPath is null, $"{name}: ordinary damage was kept.");
                store.Save(profiles);
                Require(NewerCopies(folder).Length == (kept ? 1 : 0), $"{name}: a later save kept another copy.");
            });

        // A failed rotation puts the over-depth backup back unchanged; the retry keeps it once.
        WithFolder(folder =>
        {
            var path = SeedProfiles(folder, "Lab");
            File.WriteAllText(path + ".bak", arrayRoot);
            var backup = File.ReadAllBytes(path + ".bak");
            var store = new ProfileStore(path);
            var profiles = store.Load();
            store.RotationProbe = step =>
            {
                if (step == BackupRotationStep.MovedAside) throw new IOException("Simulated failure after displacement.");
            };
            store.Save(profiles);
            Require(File.ReadAllBytes(path + ".bak").SequenceEqual(backup) && NewerCopies(folder).Length == 0 && store.PreservedNewerDataPath is null,
                "A failed rotation lost or moved the over-depth backup.");
            store.RotationProbe = null;
            store.Save(store.Load());
            Require(NewerCopies(folder) is [var copy] && File.ReadAllBytes(copy).SequenceEqual(backup) && SamePath(store.PreservedNewerDataPath, copy),
                "The retry didn't keep the over-depth backup.");
        });

        // Damaged primary with an over-depth backup: the backup can't repair it and doesn't block a restore; it is kept, and
        // neither message quotes the files.
        WithFolder(folder =>
        {
            var path = SeedProfiles(folder, "Lab");
            var seed = new ProfileStore(path);
            seed.Apply(seed.PreviewImport(seed.Load(), WriteImport(folder, """[{"Name":"Imported","Host":"fictional.example.test"}]""")));
            File.WriteAllText(path + ".bak", objectRoot);
            File.WriteAllText(path, "[{\"" + Canary + "\":" + new string('[', 200));
            var damaged = File.ReadAllBytes(path);
            var backup = File.ReadAllBytes(path + ".bak");
            var store = new ProfileStore(path);
            var failure = Try(() => store.Load());
            Require(failure is System.Text.Json.JsonException && !store.RecoveredFromBackup && !failure.Message.Contains(Canary) &&
                failure.Message.Length < 600, "An over-depth backup was recovered from, or a message quoted the files.");
            store.Apply(store.PreviewRestore([], store.GetRecoveryPoints().First()));
            var restored = store.Load();
            Require(restored.Single().Name == "Lab" &&
                File.ReadAllBytes(Directory.GetFiles(folder, "connections.json.corrupt-*.json").Single()).SequenceEqual(damaged) &&
                File.ReadAllBytes(path + ".bak").SequenceEqual(backup), "The restore lost the damaged file or the over-depth backup.");
            restored[0].Notes = "After restore";
            store.Save(restored);
            Require(NewerCopies(folder) is [var copy] && File.ReadAllBytes(copy).SequenceEqual(backup),
                "The next save rotated over the over-depth backup.");
        });

        // Templates: an over-depth backup is kept by the same rotation; ordinary damage is still replaced.
        WithFolder(folder =>
        {
            var templates = Path.Combine(folder, "templates.json");
            var library = new TemplateStore(templates);
            library.Load();
            library.Save([new ConnectionTemplate(Guid.NewGuid(), "Lab", 3389, "Lab")]);
            File.WriteAllText(templates + ".bak", "{\"Version\":1,\"Templates\":[],\"Extra\":" + deep + "}");
            var expected = File.ReadAllBytes(templates + ".bak");
            library.Save(library.Load());
            Require(library.PreservedNewerDataPath is { } kept && File.ReadAllBytes(kept).SequenceEqual(expected),
                "The over-depth template backup was not preserved.");
            File.WriteAllText(templates + ".bak", "{ damaged");
            library.Save(library.Load());
            Require(library.PreservedNewerDataPath is null, "A damaged template backup was kept.");
        });
    }

    // The backup with dropped details was kept before commit, then the save failed. It may go back under the backup name
    // only while the primary is the revision it was judged against; otherwise a later save could rotate it away.
    private static void ProtectedBackupRollback()
    {
        foreach (var mode in new[] { "external label", "unverifiable primary", "unchanged primary" })
            WithFolder(folder =>
            {
                var path = SeedLaterDetails(folder);
                var current = File.ReadAllBytes(path);
                SaveAsRelease153(path, profiles => profiles[3]!["Port"] = 3390);
                var older = File.ReadAllBytes(path);
                var backup = path + ".bak";

                // Another writer's revision of the primary: the older save plus an environment label on the first profile.
                var outside = WithFolderPath(folder, "outside");
                var outsideProfiles = new ProfileStore(path).Load();
                outsideProfiles[0].Environment = ProfileEnvironment.Production;
                ProfileStore.Export(Path.Combine(outside, "edit.json"), outsideProfiles);
                var external = File.ReadAllBytes(Path.Combine(outside, "edit.json"));

                var store = new ProfileStore(path);
                var profiles = store.Load();
                var deltaId = profiles[3].Id;
                profiles[3].Environment = ProfileEnvironment.Test;
                FileStream? holder = null;
                store.AfterBackupProtected = () =>
                {
                    Require(!File.Exists(backup) && File.ReadAllBytes(NewerCopies(folder).Single()).SequenceEqual(current),
                        $"{mode}: the backup wasn't protected before commit.");
                    if (mode == "external label") File.WriteAllBytes(path, external);
                    else if (mode == "unverifiable primary")
                    {
                        holder = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
                        throw new IOException("Simulated failure while another program writes the primary.");
                    }
                    else throw new IOException("Simulated failure after protection.");
                };
                Exception? failure;
                try { failure = Try(() => store.Save(profiles)); }
                finally { holder?.Dispose(); }
                store.AfterBackupProtected = null;
                var primary = mode == "external label" ? external : older;
                Require(File.ReadAllBytes(path).SequenceEqual(primary), $"{mode}: the failed save changed the primary.");

                if (mode == "unchanged primary")
                {
                    // Proven unchanged: the backup goes back byte for byte, nothing is kept, and the original failure surfaces.
                    Require(failure is IOException && File.ReadAllBytes(backup).SequenceEqual(current) && NewerCopies(folder).Length == 0 &&
                        store.PreservedNewerDataPath is null && !store.PreservedBackupHadDroppedDetails,
                        $"{mode}: the protected backup wasn't put back unchanged.");
                    store.Save(profiles);
                    var retained = NewerCopies(folder).Single();
                    Require(File.ReadAllBytes(retained).SequenceEqual(current) && SamePath(store.PreservedNewerDataPath, retained) &&
                        store.PreservedBackupHadDroppedDetails, $"{mode}: the retry didn't keep the backup once.");
                    SavedInNewSession(path);
                    Require(NewerCopies(folder).Length == 1 && File.ReadAllBytes(retained).SequenceEqual(current),
                        $"{mode}: a later save kept another copy.");
                    return;
                }

                // Changed or unverifiable: the protected backup stays kept, byte for byte, nothing occupies the backup name
                // on its behalf, and the failure names the kept file without any value from it.
                var kept = NewerCopies(folder).Single();
                Require(failure is ProfileSourceChangedException && File.ReadAllBytes(kept).SequenceEqual(current) && !File.Exists(backup) &&
                    SamePath(store.PreservedNewerDataPath, kept) && store.PreservedBackupHadDroppedDetails,
                    $"{mode}: the protected backup was put back where a later save can replace it, or wasn't reported.");
                var message = failure!.Message;
                Require(message.Contains(Path.GetFileName(kept), StringComparison.Ordinal) && !message.Contains(folder, StringComparison.OrdinalIgnoreCase) &&
                    !message.Contains("Second line", StringComparison.Ordinal) && !message.Contains("Alpha", StringComparison.Ordinal),
                    $"{mode}: the failure didn't name the kept file, or quoted its contents.");

                // Reopen and save again, twice: the outside edit and this edit both survive, the kept file is unchanged and
                // no second copy is made.
                var reopened = new ProfileStore(path);
                var loaded = reopened.Load();
                Require(reopened.PreservedNewerDataPath is null && loaded[3].Port == 3390 &&
                    (mode != "external label" || loaded[0].Environment == ProfileEnvironment.Production),
                    $"{mode}: reopening lost the outside edit.");
                loaded.Single(profile => profile.Id == deltaId).Environment = ProfileEnvironment.Test;
                reopened.Save(loaded);
                Require(reopened.PreservedNewerDataPath is null && !reopened.PreservedBackupHadDroppedDetails &&
                    File.ReadAllBytes(backup).SequenceEqual(primary), $"{mode}: the reopened save didn't rotate the primary normally.");
                SavedInNewSession(path);
                var saved = new ProfileStore(path).Load();
                Require(NewerCopies(folder).Single() == kept && File.ReadAllBytes(kept).SequenceEqual(current) &&
                    saved.Single(profile => profile.Id == deltaId).Environment == ProfileEnvironment.Test &&
                    (mode != "external label" || saved[0].Environment == ProfileEnvironment.Production),
                    $"{mode}: later saves changed or duplicated the kept file, or lost an edit.");
            });
    }

    private static readonly ProfileDisplay LaterDisplay = new() { Width = 1280, Height = 720 };

    // Profiles written by this version with each detail 1.5.3 and older drop on save: multi-line notes, display
    // preferences and an environment label. The fourth profile has none.
    private static string SeedLaterDetails(string folder)
    {
        var path = SeedProfiles(folder, "Alpha", "Bravo", "Charlie", "Delta");
        var store = new ProfileStore(path);
        var profiles = store.Load();
        profiles[0].Notes = "First line\nSecond line";
        profiles[1].Display = LaterDisplay;
        profiles[2].Environment = ProfileEnvironment.Production;
        store.Save(profiles);
        return path;
    }

    // What an evidenced 1.5.3 save does: it reads leniently, drops the members it doesn't know, keeps the one-line
    // Notes, and rotates the previous primary into the backup by its actual bytes.
    private static void SaveAsRelease153(string path, Action<JsonArray> edit)
    {
        var profiles = (JsonArray)JsonNode.Parse(File.ReadAllText(path))!;
        foreach (var profile in profiles)
            foreach (var member in new[] { "Display", "MultilineNotes", "Environment", "AdminSession", "Gateway", "ReconnectAttempts", "WakeOnLan" })
                profile!.AsObject().Remove(member);
        edit(profiles);
        File.Copy(path, path + ".bak", overwrite: true);
        File.WriteAllText(path, profiles.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }

    private static ProfileStore SavedInNewSession(string path)
    {
        var store = new ProfileStore(path);
        store.Save(store.Load());
        return store;
    }

    private static string WithFolderPath(string folder, string name) => Directory.CreateDirectory(Path.Combine(folder, name)).FullName;

    private static void DroppedDetailsKept()
    {
        foreach (var mode in new[] { "unchanged save", "real edit", "reviewed import" })
            WithFolder(folder =>
            {
                var path = SeedLaterDetails(folder);
                var current = File.ReadAllBytes(path);
                SaveAsRelease153(path, profiles => profiles[3]!["Port"] = 3390);
                var older = File.ReadAllBytes(path);
                Require(File.ReadAllBytes(path + ".bak").SequenceEqual(current), "The fixture didn't rotate like 1.5.3.");

                var store = new ProfileStore(path);
                var profiles = store.Load();
                Require(store.UnrecognisedField is null && profiles[3].Port == 3390 && profiles[0].Notes == "First line / Second line" &&
                    profiles.All(profile => profile.Display is null && profile.Environment is null), "The older save didn't load as recognised.");
                if (mode == "reviewed import")
                    store.Apply(store.PreviewImport(profiles, WriteImport(folder, """[{"Name":"Imported","Host":"fictional.example.test"}]""")));
                else
                {
                    if (mode == "real edit")
                    {
                        profiles[3].Name = "Delta edited";
                        profiles[3].Environment = ProfileEnvironment.Test;
                    }
                    store.Save(profiles);
                }
                var kept = NewerCopies(folder).Single();
                Require(File.ReadAllBytes(kept).SequenceEqual(current) && SamePath(store.PreservedNewerDataPath, kept) &&
                    store.PreservedBackupHadDroppedDetails && File.ReadAllBytes(path + ".bak").SequenceEqual(older),
                    $"After a {mode}, the only copy of the dropped details was rotated away or not reported.");
                var saved = new ProfileStore(path).Load();
                var delta = saved.Single(profile => profile.Id == profiles[3].Id);
                Require(delta.Port == 3390 && (mode != "real edit" || delta.Name == "Delta edited" && delta.Environment == ProfileEnvironment.Test) &&
                    (mode != "reviewed import" || saved.Count == 5), $"A {mode} lost the older version's port edit or this version's change.");
                var recovered = new ProfileStore(kept).Load();
                Require(recovered.Count == 4 && recovered[0].Notes == "First line\nSecond line" && recovered[1].Display == LaterDisplay &&
                    recovered[2].Environment == ProfileEnvironment.Production && recovered[3].Port == 3389,
                    "The kept file doesn't hold the dropped details exactly.");

                store.Save(store.Load());
                var reopened = SavedInNewSession(path);
                Require(NewerCopies(folder).Length == 1 && !store.PreservedBackupHadDroppedDetails && reopened.PreservedNewerDataPath is null &&
                    File.ReadAllBytes(kept).SequenceEqual(current), "Later saves kept another copy or changed the kept file.");
            });
    }

    private static void DroppedDetailsFailureAndRetry() => WithFolder(folder =>
    {
        var path = SeedLaterDetails(folder);
        var current = File.ReadAllBytes(path);
        SaveAsRelease153(path, profiles => profiles[3]!["Port"] = 3390);
        var backup = path + ".bak";

        // Refused before anything moves: the primary changed after it was read.
        var stale = new ProfileStore(path);
        var staleProfiles = stale.Load();
        Mutate(path, items => items[3]!["Name"] = "Changed outside RDPlex");
        Require(Try(() => stale.Save(staleProfiles)) is ProfileSourceChangedException && File.ReadAllBytes(backup).SequenceEqual(current) &&
            NewerCopies(folder).Length == 0, "A refused save moved the backup with the dropped details.");

        // The primary commits, then the rotation fails after moving the backup aside: the backup goes back unchanged.
        var store = new ProfileStore(path);
        var profiles = store.Load();
        store.RotationProbe = step =>
        {
            if (step == BackupRotationStep.MovedAside) throw new IOException("Simulated failure after displacement.");
        };
        store.Save(profiles);
        Require(File.ReadAllBytes(backup).SequenceEqual(current) && NewerCopies(folder).Length == 0 && store.PreservedNewerDataPath is null &&
            !store.PreservedBackupHadDroppedDetails, "A failed rotation lost, moved or misreported the backup with the dropped details.");

        // Retry: kept once, by its actual bytes, and reported.
        store.RotationProbe = null;
        store.Save(store.Load());
        var kept = NewerCopies(folder).Single();
        Require(File.ReadAllBytes(kept).SequenceEqual(current) && SamePath(store.PreservedNewerDataPath, kept) && store.PreservedBackupHadDroppedDetails,
            "A retry didn't keep the backup with the dropped details.");

        // Another writer puts a file at the backup name during the rotation: both revisions survive byte for byte.
        var other = WithFolderPath(folder, "contended");
        var contendedPath = SeedLaterDetails(other);
        var contendedCurrent = File.ReadAllBytes(contendedPath);
        SaveAsRelease153(contendedPath, items => items[3]!["Port"] = 3390);
        var intervening = File.ReadAllBytes(contendedPath);
        var contended = new ProfileStore(contendedPath);
        contended.RotationProbe = step =>
        {
            if (step == BackupRotationStep.MovedAside) File.WriteAllBytes(contendedPath + ".bak", intervening);
        };
        contended.Save(contended.Load());
        var copies = NewerCopies(other).Select(File.ReadAllBytes).ToArray();
        Require(copies.Length == 2 && copies.Any(copy => copy.SequenceEqual(contendedCurrent)) && copies.Any(copy => copy.SequenceEqual(intervening)) &&
            contended.PreservedBackupHadDroppedDetails, "A contended rotation lost the dropped details or the intervening write.");
        Require(contended.PreservedNewerDataPath is { } shown && File.ReadAllBytes(shown).SequenceEqual(contendedCurrent),
            "The reported file isn't the backup with the dropped details.");

        // The intervening write is itself another revision with dropped details: both are kept, and the one reported is
        // still the backup this save displaced, byte for byte.
        var rival = WithFolderPath(folder, "rival");
        var rivalPath = SeedLaterDetails(rival);
        var rivalCurrent = File.ReadAllBytes(rivalPath);
        SaveAsRelease153(rivalPath, items => items[3]!["Port"] = 3390);
        var rivalWrite = rivalCurrent.Concat("\r\n"u8.ToArray()).ToArray();
        var rivalStore = new ProfileStore(rivalPath);
        rivalStore.RotationProbe = step =>
        {
            if (step == BackupRotationStep.MovedAside) File.WriteAllBytes(rivalPath + ".bak", rivalWrite);
        };
        rivalStore.Save(rivalStore.Load());
        var rivalCopies = NewerCopies(rival).Select(File.ReadAllBytes).ToArray();
        Require(rivalCopies.Length == 2 && rivalCopies.Any(copy => copy.SequenceEqual(rivalWrite)) &&
            rivalStore.PreservedNewerDataPath is { } rivalShown && File.ReadAllBytes(rivalShown).SequenceEqual(rivalCurrent) &&
            rivalStore.PreservedBackupHadDroppedDetails, "A contended rotation reported another revision instead of the dropped details.");
    });

    // A save that adds a later detail, or removes the profiles the backup has details for, leaves nothing for a later save
    // to recognise the backup by. So the backup is kept before the primary commits, and the save fails if it can't be.
    private static void DroppedDetailsProtectedBeforeCommit()
    {
        foreach (var mode in new[] { "label", "deletion" })
            foreach (var contended in new[] { false, true })
                WithFolder(folder =>
                {
                    var path = SeedLaterDetails(folder);
                    var current = File.ReadAllBytes(path);
                    SaveAsRelease153(path, profiles => profiles[3]!["Port"] = 3390);
                    var backup = path + ".bak";
                    var deltaId = Guid.Empty;
                    var label = $"{mode}{(contended ? ", contended" : "")}";
                    List<ConnectionProfile> Edit(ProfileStore store)
                    {
                        var profiles = store.Load();
                        deltaId = profiles[3].Id;
                        profiles[3].Name = "Delta edited";
                        if (mode == "label") profiles[3].Environment = ProfileEnvironment.Test;
                        return mode == "label" ? profiles : profiles.Skip(3).ToList();
                    }

                    // Refused before anything moves: the primary changed after it was read.
                    var stale = new ProfileStore(path);
                    var staleEdit = Edit(stale);
                    Mutate(path, items => items[3]!["Port"] = 3391);
                    var older = File.ReadAllBytes(path);
                    Require(Try(() => stale.Save(staleEdit)) is ProfileSourceChangedException && File.ReadAllBytes(backup).SequenceEqual(current) &&
                        NewerCopies(folder).Length == 0, $"{label}: a refused save moved the backup with the dropped details.");

                    // Attempt 1: the backup can't be moved aside, so nothing is committed.
                    var first = new ProfileStore(path);
                    var firstEdit = Edit(first);
                    using (new FileStream(backup, FileMode.Open, FileAccess.Read, FileShare.Read))
                        Require(Try(() => first.Save(firstEdit)) is IOException, $"{label}: a save committed without protecting the dropped details.");
                    Require(File.ReadAllBytes(path).SequenceEqual(older) && File.ReadAllBytes(backup).SequenceEqual(current) &&
                        NewerCopies(folder).Length == 0 && first.PreservedNewerDataPath is null, $"{label}: a failed save changed the files.");

                    // Attempt 2, reopened: the primary commits, then the rotation fails. Another writer may also put a different
                    // revision with dropped details at the backup name. Nothing is put back where the next save would replace it.
                    var other = current.Concat("\r\n"u8.ToArray()).ToArray();
                    var second = new ProfileStore(path);
                    var secondEdit = Edit(second);
                    second.RotationProbe = step =>
                    {
                        if (contended && step == BackupRotationStep.Replaced) File.WriteAllBytes(backup, other);
                        if (step == BackupRotationStep.MovedAside) throw new IOException("Simulated rotation failure.");
                    };
                    second.Save(secondEdit);
                    var copies = NewerCopies(folder);
                    var reported = second.PreservedNewerDataPath ?? "";
                    Require(copies.Length == (contended ? 2 : 1) && reported.Length > 0 && copies.Any(copy => SamePath(reported, copy)) && File.ReadAllBytes(reported).SequenceEqual(current) &&
                        second.PreservedBackupHadDroppedDetails && (!contended || copies.Any(copy => File.ReadAllBytes(copy).SequenceEqual(other))) &&
                        (!File.Exists(backup) || !File.ReadAllBytes(backup).SequenceEqual(current) && !File.ReadAllBytes(backup).SequenceEqual(other)),
                        $"{label}: a failed rotation left the dropped details where a later save replaces them, or misreported them.");

                    // Attempt 3, reopened: the edit is saved, the kept files are unchanged, and no further copy is made.
                    var third = new ProfileStore(path);
                    var saved = third.Load();
                    var delta = saved.Single(profile => profile.Id == deltaId);
                    Require(delta.Name == "Delta edited" && delta.Port == 3391 && (mode == "label" ? delta.Environment == ProfileEnvironment.Test : saved.Count == 1),
                        $"{label}: the edit wasn't saved.");
                    third.Save(saved);
                    Require(NewerCopies(folder).Length == copies.Length && File.ReadAllBytes(reported).SequenceEqual(current) &&
                        third.PreservedNewerDataPath is null && !third.PreservedBackupHadDroppedDetails,
                        $"{label}: a later save changed the kept file or kept another copy.");
                });
    }

    private static void DroppedDetailsNegativeControls() => WithFolder(folder =>
    {
        // Deleting, in this version, the only profile with a later detail is an ordinary deletion.
        var path = SeedProfiles(WithFolderPath(folder, "deletion"), "Alpha", "Bravo");
        var store = new ProfileStore(path);
        var profiles = store.Load();
        profiles[1].Environment = ProfileEnvironment.Test;
        store.Save(profiles);
        store.Save(profiles.Take(1).ToArray());
        var reopened = SavedInNewSession(path);
        Require(NewerCopies(Path.GetDirectoryName(path)!).Length == 0 && reopened.PreservedNewerDataPath is null && !reopened.PreservedBackupHadDroppedDetails,
            "A deletion made in this version kept a copy of the backup.");

        // Clearing details over several saves in one session.
        path = SeedProfiles(WithFolderPath(folder, "session"), "Alpha", "Bravo");
        store = new ProfileStore(path);
        profiles = store.Load();
        profiles[0].Environment = ProfileEnvironment.Production;
        profiles[1].Environment = ProfileEnvironment.Test;
        store.Save(profiles);
        profiles[1].Environment = null;
        store.Save(profiles);
        profiles[0].Environment = null;
        store.Save(profiles);
        store.Save(profiles);
        Require(NewerCopies(Path.GetDirectoryName(path)!).Length == 0 && store.PreservedNewerDataPath is null,
            "Edits within one session kept a copy of the backup.");

        // Clearing one detail while the file still has others, then saving in a later session.
        path = SeedProfiles(WithFolderPath(folder, "remaining"), "Alpha", "Bravo");
        store = new ProfileStore(path);
        profiles = store.Load();
        profiles[0].Environment = ProfileEnvironment.Production;
        profiles[1].Environment = ProfileEnvironment.Test;
        store.Save(profiles);
        profiles[1].Environment = null;
        store.Save(profiles);
        reopened = SavedInNewSession(path);
        Require(NewerCopies(Path.GetDirectoryName(path)!).Length == 0 && reopened.PreservedNewerDataPath is null,
            "Clearing one detail while others remain kept a copy of the backup.");

        // Data that never had later details, saved by 1.5.3 and then by this version.
        path = SeedProfiles(WithFolderPath(folder, "older"), "Alpha", "Bravo");
        SaveAsRelease153(path, items => items[1]!["Port"] = 3390);
        var older = File.ReadAllBytes(path);
        SavedInNewSession(path);
        Require(NewerCopies(Path.GetDirectoryName(path)!).Length == 0 && File.ReadAllBytes(path + ".bak").SequenceEqual(older),
            "Older-only data kept a copy of the backup.");

        // A damaged backup is still replaced by rotation, as before.
        path = SeedProfiles(WithFolderPath(folder, "damaged"), "Alpha");
        File.WriteAllText(path + ".bak", "[{ damaged");
        var primary = File.ReadAllBytes(path);
        SavedInNewSession(path);
        Require(NewerCopies(Path.GetDirectoryName(path)!).Length == 0 && File.ReadAllBytes(path + ".bak").SequenceEqual(primary),
            "A damaged backup was kept as if it held dropped details.");

        // Documented limit: clearing, in this version, the last later detail of a profile that still exists, then saving
        // in a later session, looks exactly like an older save. The backup is kept once and reported.
        path = SeedProfiles(WithFolderPath(folder, "limit"), "Alpha");
        store = new ProfileStore(path);
        profiles = store.Load();
        profiles[0].Environment = ProfileEnvironment.Test;
        store.Save(profiles);
        var labelled = File.ReadAllBytes(path);
        profiles[0].Environment = null;
        store.Save(profiles);
        reopened = SavedInNewSession(path);
        var limit = NewerCopies(Path.GetDirectoryName(path)!);
        Require(limit.Length == 1 && File.ReadAllBytes(limit[0]).SequenceEqual(labelled) && reopened.PreservedBackupHadDroppedDetails,
            "The documented limit changed.");
        SavedInNewSession(path);
        Require(NewerCopies(Path.GetDirectoryName(path)!).Length == 1, "The documented limit kept more than one copy.");
    });

    private static void Versionless() => WithFolder(folder =>
    {
        var path = SeedProfiles(folder, "Lab");
        var store = new ProfileStore(path);
        store.Apply(store.PreviewImport(store.Load(), WriteImport(folder, """[{"Name":"New","Host":"test.invalid"}]""")));
        const string future = """{"Profiles":[],"Future":true}""";
        File.WriteAllText(path, future);
        var before = Fingerprints(path, path + ".bak");
        Require(Try(() => store.Load()) is NotSupportedException && !store.RecoveredFromBackup &&
            !store.MatchesWorkspaceRevision(Hash(File.ReadAllBytes(path))), "A versionless object was used as an inventory.");
        var restore = store.PreviewRestore([], store.GetRecoveryPoints().First());
        Require(Try(() => store.Apply(restore)) is NotSupportedException &&
            Try(() => store.Save([])) is NotSupportedException && before.SequenceEqual(Fingerprints(path, path + ".bak")),
            "A restore or save overwrote the versionless object.");
        File.WriteAllText(path, "[]");
        File.WriteAllText(path + ".bak", future);
        store.Save(store.Load());
        Require(File.ReadAllText(NewerCopies(folder).Single()) == future, "A versionless backup disappeared.");
        File.WriteAllText(path, "{");
        var restored = store.Load();
        Require(store.RecoveredFromBackup, "A truncated object must still recover.");
        store.Save(restored);
        Require(File.ReadAllText(store.PreservedCorruptPath!) == "{", "The damaged primary disappeared.");
    });

    private static void Rotation() => WithFolder(folder =>
    {
        var path = SeedProfiles(folder, "Lab");
        var store = new ProfileStore(path);
        var original = File.ReadAllBytes(path);
        var backup = path + ".bak";
        File.WriteAllText(backup, """[{"Future":"initial"}]""");
        var first = File.ReadAllBytes(backup);
        byte[] second = " [{\"Future\":\"intervening\"}] "u8.ToArray();
        store.RotationProbe = step =>
        {
            if (step == BackupRotationStep.Replaced)
                Require(File.ReadAllBytes(backup).SequenceEqual(first), "The backup moved before primary replacement.");
            else if (step == BackupRotationStep.MovedAside) File.WriteAllBytes(backup, second);
        };
        store.Save(store.Load());
        var copies = NewerCopies(folder).Select(File.ReadAllBytes).ToArray();
        Require(copies.Length == 2 && copies.Any(x => x.SequenceEqual(first)) && copies.Any(x => x.SequenceEqual(second)) &&
            File.ReadAllBytes(backup).SequenceEqual(original), "Rotation lost a revision of the backup.");
        store.RotationProbe = step =>
        {
            if (step != BackupRotationStep.MovedAside) return;
            File.WriteAllBytes(backup, second);
            throw new IOException("Simulated failure after displacement.");
        };
        var inventory = store.Load();
        store.Save(inventory); // The primary has already committed. Both backup revisions must remain.
        Require(File.ReadAllBytes(backup).SequenceEqual(second) &&
            NewerCopies(folder).Any(file => File.ReadAllBytes(file).SequenceEqual(original)), "Rollback overwrote a concurrent revision.");
        store.RotationProbe = null;
        store.Save(inventory);
        Require(NewerCopies(folder).Count(f => File.ReadAllBytes(f).SequenceEqual(second)) == 2, "Retry dropped the replacement.");

        store.RotationProbe = step =>
        {
            if (step == BackupRotationStep.MovedAside) throw new IOException("Interrupted backup installation.");
        };
        var recognised = File.ReadAllBytes(backup);
        store.Save(store.Load());
        Require(File.ReadAllBytes(backup).SequenceEqual(recognised), "Failed installation deleted the recognised backup.");

        foreach (var nonIo in new[] { false, true })
        {
            var previous = File.ReadAllBytes(path);
            var leftovers = Directory.GetFiles(folder, "*.tmp.previous");
            var visited = new List<BackupRotationStep>();
            store.RotationProbe = step =>
            {
                visited.Add(step);
                Require(File.ReadAllBytes(path).SequenceEqual(previous), "Primary incomplete during " + step);
                if (step != BackupRotationStep.Installing) return;
                if (nonIo) throw new InvalidDataException("Simulated invalid rotation.");
                throw new UnauthorizedAccessException("Simulated installation denial.");
            };
            store.Save(store.Load());
            var retained = Directory.GetFiles(folder, "*.tmp.previous").Except(leftovers).Single();
            Require(visited.SequenceEqual(Enum.GetValues<BackupRotationStep>()) &&
                File.ReadAllBytes(retained).SequenceEqual(previous) && File.ReadAllBytes(backup).SequenceEqual(recognised) &&
                store.PreservedNewerDataPath is null, "Failed rotation lost bytes or falsely reported newer data.");
            File.WriteAllText(path, "{");
            var recovered = store.Load();
            Require(store.RecoveredFromBackup && recovered.Single().Name == "Lab", "Lost recovery after installation failure.");
            store.RotationProbe = null;
            store.Save(recovered);
            store.Save(store.Load());
            Require(File.ReadAllBytes(backup).SequenceEqual(previous), "Retry after interrupted rotation failed.");
        }

        var templates = Path.Combine(folder, "templates.json");
        var library = new TemplateStore(templates);
        library.Load();
        library.Save([new ConnectionTemplate(Guid.NewGuid(), "Lab", 3389, "Lab")]);
        File.Copy(templates, templates + ".bak");
        Mutate(templates + ".bak", root => root["Extra"] = Canary);
        var expected = File.ReadAllBytes(templates + ".bak");
        library.Save(library.Load());
        Require(library.PreservedNewerDataPath is { } kept && File.ReadAllBytes(kept).SequenceEqual(expected),
            "The template backup was not preserved.");
    });

    private static void UntrustedNames()
    {
        Require(ProfileStore.DescribeField("$[0].Password") == "“Password” in entry 1", "Expected the fixed ignored-field label.");
        foreach (var name in new[] { Canary, "x\nsecret", "x\u202Esecret", new string('S', 500), "BearerSecretToken123", "BearerSecretToken", "PasswordHash", "PrivateKey", "CredentialValue", "ApiKey" })
        {
            var path = "$[0]." + name;
            var error = new System.Text.Json.JsonException(name, path, 2, 3);
            Require(!ProfileStore.DescribeField(path).Contains(name) && !ProfileStore.SafeJsonMessage(error).Contains(name),
                "An unsafe field was displayed.");
        }
    }

    private static void ExistingFormats() => WithFolder(folder =>
    {
        var id = Guid.NewGuid();
        var path = Path.Combine(folder, "connections.json");
        string[] releases =
        [
            // 1.0 and 1.1: no derived address, resources or tags.
            $$"""[{"Id":"{{id}}","Name":"Lab","Host":"fictional.example.test","Port":3389,"Username":"","Group":"Lab","Notes":""}]""",
            // 1.2: the derived Address and local resources.
            $$"""[{"Id":"{{id}}","Name":"Lab","Host":"fictional.example.test","Port":3390,"Username":"","Group":"Lab","Notes":"","LocalResources":{"Clipboard":1,"Drives":2,"Printers":0,"Microphone":0},"Address":"fictional.example.test:3390"}]""",
            // 1.3 and later: tags.
            $$"""[{"Id":"{{id}}","Name":"Lab","Host":"fictional.example.test","Port":3389,"Username":"","Group":"Lab","Notes":"","Tags":["SQL"],"Address":"fictional.example.test"}]"""
        ];
        foreach (var json in releases)
        {
            File.WriteAllText(path, json);
            var store = new ProfileStore(path);
            var profiles = store.Load();
            Require(store.UnrecognisedField is null && profiles.Single().Id == id, "An older profile file was reported as newer.");
            profiles[0].Notes = "Edited";
            store.Save(profiles);
            var reopened = new ProfileStore(path);
            Require(reopened.Load().Single().Notes == "Edited" && reopened.UnrecognisedField is null && store.PreservedNewerDataPath is null,
                "An older profile file didn't survive an ordinary save.");
        }
        var current = new ProfileStore(path);
        var written = current.Load();
        written[0].Tags = ["SQL", "Production"];
        written[0].LocalResources = new() { Clipboard = RedirectionPreference.Block };
        current.Save(written);
        var check = new ProfileStore(path);
        Require(check.Load().Count == 1 && check.UnrecognisedField is null, "A profile file written by this version was reported as newer.");

        var settingsPath = Path.Combine(folder, "settings.json");
        var settings = new AppSettingsStore(settingsPath);
        settings.Load();
        settings.Save(new()
        {
            Appearance = "Dark", CollapsedGroups = ["Lab"], FavoriteProfileIds = [id],
            MainWindow = new() { Left = 10, Top = 10, Width = 900, Height = 700, Format = 2, Dpi = 96 },
            RecentConnections = [new() { ProfileId = id, LastConnected = DateTimeOffset.UtcNow }]
        });
        var reloaded = new AppSettingsStore(settingsPath);
        Require(reloaded.Load().Appearance == "Dark" && reloaded.UnrecognisedField is null, "Current settings were reported as newer.");

        var viewsPath = Path.Combine(folder, "savedviews.json");
        new SavedViewStore(viewsPath).Save([new SavedView(Guid.NewGuid(), "Production", "sql", ConnectionListMode.Recent)]);
        Require(new SavedViewStore(viewsPath).Load().Single().Mode == ConnectionListMode.Recent, "Current saved views no longer load.");
        Require(NewerCopies(folder).Length == 0, "A recognised file was copied as newer data.");
    });

    private static void UnknownProfileMembers() => WithFolder(folder =>
    {
        var path = SeedProfiles(folder, "Lab", "Build");
        Mutate(path, profiles =>
        {
            profiles[1]!["LocalResources"] = new JsonObject { ["Clipboard"] = 1, ["Camera"] = 2 };
            profiles[1]!["Future"] = new JsonObject { ["Mode"] = "fast", ["Levels"] = new JsonArray(1, 2) };
        });
        var original = File.ReadAllBytes(path);
        var store = new ProfileStore(path);
        var profiles = store.Load();
        Require(store.UnrecognisedField == "$[1].LocalResources.Camera" &&
            profiles[1].LocalResources?.Clipboard == RedirectionPreference.Allow && profiles.Count == 2,
            "The nested unrecognised member wasn't reported, or the recognised values weren't loaded.");
        Require(ProfileStore.DescribeField(store.UnrecognisedField!) == "“LocalResources.Camera” in entry 2", "The member description changed.");
        Require(File.ReadAllBytes(path).SequenceEqual(original) && NewerCopies(folder).Length == 0, "Loading changed or copied the file.");

        var backup = File.ReadAllBytes(path + ".bak");
        profiles[0].Notes = "Edited";
        store.Save(profiles);
        var copy = NewerCopies(folder).Single();
        Require(File.ReadAllBytes(copy).SequenceEqual(original) && SamePath(store.PreservedNewerDataPath, copy) &&
            File.ReadAllBytes(path + ".bak").SequenceEqual(backup), "The save didn't keep the newer file aside unchanged, or rotated it into the backup.");
        var saved = File.ReadAllText(path);
        Require(saved.Contains("Edited") && !saved.Contains("Camera") && !saved.Contains("Future"), "The save didn't write recognised data only.");

        var reopened = new ProfileStore(path);
        var again = reopened.Load();
        Require(reopened.UnrecognisedField is null && again.Count == 2, "The saved file was still reported as newer.");
        again[1].Notes = "Second save";
        reopened.Save(again);
        Require(NewerCopies(folder).Length == 1 && reopened.PreservedNewerDataPath is null, "A recognised file was copied again.");
    });

    private static void NewerBackupMovedAside() => WithFolder(folder =>
    {
        var path = SeedProfiles(folder, "Lab");
        // For example, an older release saved past newer data, which survives only in the backup.
        Mutate(path + ".bak", profiles => profiles[0]!["Future"] = "only here");
        var primary = File.ReadAllBytes(path);
        var backup = File.ReadAllBytes(path + ".bak");
        var store = new ProfileStore(path);
        var profiles = store.Load();
        Require(store.UnrecognisedField is null, "A recognised primary was reported as newer.");
        profiles[0].Notes = "Edited";
        store.Save(profiles);
        var aside = NewerCopies(folder).Single();
        Require(File.ReadAllBytes(aside).SequenceEqual(backup) && File.ReadAllBytes(path + ".bak").SequenceEqual(primary) &&
            SamePath(store.PreservedNewerDataPath, aside), "The backup's newer data was overwritten by rotation.");
        profiles[0].Notes = "Edited again";
        store.Save(profiles);
        Require(NewerCopies(folder).Length == 1 && store.PreservedNewerDataPath is null, "A recognised backup was moved aside.");
    });

    private static void FailedSave() => WithFolder(folder =>
    {
        var path = SeedProfiles(folder, "Lab");
        Mutate(path, profiles => profiles[0]!["Future"] = true);
        var before = Fingerprints(path, path + ".bak");
        var store = new ProfileStore(path);
        var profiles = store.Load();
        profiles[0].Notes = "Edited";

        var directory = new DirectoryInfo(folder);
        var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.CreateFiles, AccessControlType.Deny);
        var security = directory.GetAccessControl();
        security.AddAccessRule(deny);
        directory.SetAccessControl(security);
        Exception? failure;
        try { failure = Try(() => store.Save(profiles)); }
        finally
        {
            security = directory.GetAccessControl();
            security.RemoveAccessRule(deny);
            directory.SetAccessControl(security);
        }
        Require(failure is UnauthorizedAccessException or IOException, $"The blocked save reported success ({failure?.GetType().Name}).");
        Require(Fingerprints(path, path + ".bak").SequenceEqual(before) && NewerCopies(folder).Length == 0 && store.UnrecognisedField is not null,
            "A failed save changed the profiles, the backup or the protection.");

        store.Save(profiles);
        Require(NewerCopies(folder).Length == 1 && File.ReadAllText(path).Contains("Edited"), "The save couldn't be retried after it failed.");
    });

    private static void StaleSource() => WithFolder(folder =>
    {
        var path = SeedProfiles(folder, "Lab");
        Mutate(path, profiles => profiles[0]!["Future"] = true);
        var store = new ProfileStore(path);
        var profiles = store.Load();
        Mutate(path, profiles => profiles[0]!["Name"] = "Changed outside RDPlex");
        var external = Fingerprints(path, path + ".bak");
        profiles[0].Notes = "Stale edit";
        Require(Try(() => store.Save(profiles)) is ProfileSourceChangedException, "A stale save wasn't refused.");
        Require(Fingerprints(path, path + ".bak").SequenceEqual(external) && NewerCopies(folder).Length == 0,
            "A refused stale save changed files or left a copy.");
    });

    private static void NewerBackupKeptOnFailure() => WithFolder(folder =>
    {
        var path = SeedProfiles(folder, "Lab");
        Mutate(path + ".bak", profiles => profiles[0]!["Future"] = "only here");
        var primary = File.ReadAllBytes(path);
        var backup = File.ReadAllBytes(path + ".bak");
        var before = Fingerprints(path, path + ".bak");

        var stale = new ProfileStore(path);
        var profiles = stale.Load();
        profiles[0].Notes = "Stale edit";
        Mutate(path, items => items[0]!["Name"] = "Changed outside RDPlex");
        Require(Try(() => stale.Save(profiles)) is ProfileSourceChangedException && File.ReadAllBytes(path + ".bak").SequenceEqual(backup) &&
            NewerCopies(folder).Length == 0, "A refused stale save moved the newer backup.");
        File.WriteAllBytes(path, primary);

        var reviewer = new ProfileStore(path);
        var plan = reviewer.PreviewImport(reviewer.Load(), WriteImport(folder, """[{"Name":"Imported","Host":"fictional.example.test"}]"""));
        var blocker = Path.Combine(folder, "profile-recovery");
        File.WriteAllText(blocker, "A file where the recovery folder belongs");
        Require(Try(() => reviewer.Apply(plan)) is IOException && Fingerprints(path, path + ".bak").SequenceEqual(before) &&
            NewerCopies(folder).Length == 0, "A reviewed change that couldn't write its recovery point moved the newer backup.");
        File.Delete(blocker);

        var writer = new ProfileStore(path);
        var items = writer.Load();
        items[0].Notes = "Edited";
        Exception? failure;
        // Without delete sharing, Windows can't replace the primary after the save has staged its data.
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            failure = Try(() => writer.Save(items));
        Require(failure is IOException or UnauthorizedAccessException && Fingerprints(path, path + ".bak").SequenceEqual(before) &&
            NewerCopies(folder).Length == 0, $"A failed replacement took the newer backup out of recovery ({failure?.GetType().Name}).");
        writer.Save(items);
        var aside = NewerCopies(folder).Single();
        Require(File.ReadAllBytes(aside).SequenceEqual(backup) && SamePath(writer.PreservedNewerDataPath, aside) &&
            File.ReadAllBytes(path + ".bak").SequenceEqual(primary), "The retried save didn't keep the newer backup aside.");
    });

    private static void NewerFormat() => WithFolder(folder =>
    {
        var path = SeedProfiles(folder, "Lab");
        var seed = new ProfileStore(path);
        var current = seed.Load();
        seed.Apply(seed.PreviewImport(current, WriteImport(folder, """[{"Name":"Imported","Host":"fictional.example.test"}]""")));
        File.WriteAllText(path, """{"Version":2,"Connections":[{"Name":"From a later release"}]}""");
        var before = Fingerprints(path, path + ".bak");
        var points = RecoveryFiles(folder).Length;

        var store = new ProfileStore(path);
        Require(Try(() => store.Load()) is NotSupportedException && !store.RecoveredFromBackup,
            "A newer format was read partly or recovered over from the backup.");
        Require(Try(() => store.Save([Profile("Replacement")])) is NotSupportedException, "An ordinary save replaced a newer format.");
        var restore = store.PreviewRestore([], store.GetRecoveryPoints().First());
        Require(Try(() => store.Apply(restore)) is NotSupportedException, "A restore replaced a newer format.");
        Require(Fingerprints(path, path + ".bak").SequenceEqual(before) && RecoveryFiles(folder).Length == points &&
            !store.MatchesWorkspaceRevision(Hash(File.ReadAllBytes(path))),
            "A refused change wrote files, created a recovery point, or allowed a workspace backup.");
    });

    private static void DamagedWithNewerBackup() => WithFolder(folder =>
    {
        var path = SeedProfiles(folder, "Lab");
        Mutate(path + ".bak", profiles => profiles[0]!["Future"] = "kept");
        File.WriteAllText(path, "[{ damaged");
        var damaged = File.ReadAllBytes(path);
        var backup = File.ReadAllBytes(path + ".bak");
        var store = new ProfileStore(path);
        var profiles = store.Load();
        Require(store.RecoveredFromBackup && store.UnrecognisedField == "$[0].Future", "The backup's newer member wasn't reported.");
        store.Save(profiles);
        var corrupt = Directory.GetFiles(folder, "connections.json.corrupt-*.json").Single();
        Require(File.ReadAllBytes(corrupt).SequenceEqual(damaged) && File.ReadAllBytes(path + ".bak").SequenceEqual(backup),
            "Recovering from the backup lost the damaged file or changed the backup.");
        profiles[0].Notes = "Next save";
        store.Save(profiles);
        Require(File.ReadAllBytes(NewerCopies(folder).Single()).SequenceEqual(backup),
            "The next save rotated over the backup that held newer data.");
    });

    private static void DamagedWithNewerFormatBackup() => WithFolder(folder =>
    {
        var path = SeedProfiles(folder, "Lab");
        var seed = new ProfileStore(path);
        seed.Apply(seed.PreviewImport(seed.Load(), WriteImport(folder, """[{"Name":"Imported","Host":"fictional.example.test"}]""")));
        File.WriteAllText(path + ".bak", """{"Version":2,"Connections":[{"Name":"From a later release"}]}""");
        File.WriteAllText(path, "[{ damaged");
        var damaged = File.ReadAllBytes(path);
        var backup = File.ReadAllBytes(path + ".bak");

        var store = new ProfileStore(path);
        Require(Try(() => store.Load()) is System.Text.Json.JsonException && !store.RecoveredFromBackup,
            "A newer-format backup replaced the damaged-file path, so recovery points couldn't be restored.");
        store.Apply(store.PreviewRestore([], store.GetRecoveryPoints().First()));
        var restored = store.Load();
        Require(restored.Single().Name == "Lab" &&
            File.ReadAllBytes(Directory.GetFiles(folder, "connections.json.corrupt-*.json").Single()).SequenceEqual(damaged) &&
            File.ReadAllBytes(path + ".bak").SequenceEqual(backup), "The restore lost the damaged file or the newer-format backup.");
        restored[0].Notes = "After restore";
        store.Save(restored);
        Require(File.ReadAllBytes(NewerCopies(folder).Single()).SequenceEqual(backup), "The next save rotated over the newer-format backup.");
    });

    private static void SensitiveMembers() => WithFolder(folder =>
    {
        var path = Path.Combine(folder, "connections.json");
        var store = new ProfileStore(path);
        store.Load();
        var import = WriteImport(folder, $$"""[{"Name":"Imported","Host":"fictional.example.test","Password":"{{Canary}}"}]""");
        var plan = store.PreviewImport([], import);
        Require(plan.Summary.Contains("“Password” in entry 1") && !plan.Summary.Contains(Canary) && !File.Exists(path),
            "The import preview showed the value or wrote before approval.");
        store.Apply(plan);
        Require(!File.ReadAllText(path).Contains(Canary) && RecoveryFiles(folder).All(file => !File.ReadAllText(file).Contains(Canary)),
            "An imported credential-like value reached the saved profiles or a recovery point.");

        Mutate(path, profiles => profiles[0]!["Password"] = Canary);
        var withValue = File.ReadAllBytes(path);
        // The installed app's store also writes the one-time upgrade checkpoint, which must hold recognised data only.
        store = new ProfileStore(path, preserveUpgradeCheckpoint: true);
        var loaded = store.Load();
        Require(store.UnrecognisedField == "$[0].Password", "The credential-like member wasn't reported as unrecognised.");
        var export = Path.Combine(folder, "export.json");
        ProfileStore.Export(export, loaded);
        Require(!File.ReadAllText(export).Contains(Canary), "A profile export carried the unrecognised value.");

        var settings = new AppSettingsStore(Path.Combine(folder, "settings.json"));
        var preferences = settings.Load();
        var views = new SavedViewStore(Path.Combine(folder, "savedviews.json"));
        var archive = Path.Combine(folder, "workspace.rdcmbackup");
        WorkspaceBackupArchive.Export(archive, WorkspaceBackupCapture.Take(store, settings, new TemplateStore(Path.Combine(folder, "templates.json")),
            views, loaded, views.Load(), preferences.Appearance, false, false, [], [], [], true, false, false, CancellationToken.None), true, CancellationToken.None);
        Require(!ArchiveText(archive).Contains(Canary), "A workspace backup carried the unrecognised value.");

        var review = store.PreviewImport(loaded, WriteImport(folder, """[{"Name":"Second","Host":"fictional.example.test"}]"""));
        Require(File.ReadAllBytes(path).SequenceEqual(withValue) && NewerCopies(folder).Length == 0, "A review that wasn't applied changed files.");
        store.Apply(review);
        Require(File.ReadAllBytes(NewerCopies(folder).Single()).SequenceEqual(withValue) && !File.ReadAllText(path).Contains(Canary) &&
            RecoveryFiles(folder).All(file => !File.ReadAllText(file).Contains(Canary)) &&
            Directory.GetFiles(Path.Combine(folder, "profile-recovery", "before-1.3.0")).Length == 1,
            "A reviewed change lost the original, or wrote the value to the profiles, a recovery point or the upgrade checkpoint.");
    });

    private static void UnknownSettings() => WithFolder(folder =>
    {
        var path = Path.Combine(folder, "settings.json");
        var seed = new AppSettingsStore(path);
        seed.Load();
        seed.Save(new() { Appearance = "Dark", CompactConnectionList = true,
            MainWindow = new() { Left = 10, Top = 10, Width = 900, Height = 700, Format = 2, Dpi = 96 } });
        Mutate(path, root =>
        {
            root["MainWindow"]!["Snapped"] = true;
            root["AccentColour"] = "Teal";
        });
        var original = File.ReadAllBytes(path);
        var store = new AppSettingsStore(path);
        var settings = store.Load();
        Require(settings.Appearance == "Dark" && settings.CompactConnectionList && settings.MainWindow?.Width == 900 &&
            store.UnrecognisedField == "$.MainWindow.Snapped" && store.MatchesWorkspaceRevision(Hash(original)),
            "Settings with newer members didn't keep their recognised values.");
        settings.SidebarCollapsed = true;
        store.Save(settings);
        var copy = Directory.GetFiles(folder, "settings.json.newer-*.json").Single();
        var saved = File.ReadAllText(path);
        Require(File.ReadAllBytes(copy).SequenceEqual(original) && SamePath(store.PreservedNewerDataPath, copy) &&
            !saved.Contains("Snapped") && !saved.Contains("AccentColour"), "The settings save didn't keep a byte-identical copy first.");
        var reopened = new AppSettingsStore(path);
        Require(reopened.Load().SidebarCollapsed && reopened.UnrecognisedField is null, "The saved settings were still reported as newer.");
    });

    private static void UnknownSavedViews() => WithFolder(folder =>
    {
        var path = Path.Combine(folder, "savedviews.json");
        new SavedViewStore(path).Save([new SavedView(Guid.NewGuid(), "Production", "sql", ConnectionListMode.All)]);
        Mutate(path, root => root["Views"]![0]!["Colour"] = "red");
        var before = Fingerprints(path, path + ".bak");
        var store = new SavedViewStore(path);
        Require(Try(() => store.Load()) is NotSupportedException, "Saved views with newer members were loaded partly.");
        Require(Try(() => store.Save([new SavedView(Guid.NewGuid(), "Replacement", "", ConnectionListMode.All)])) is NotSupportedException &&
            Fingerprints(path, path + ".bak").SequenceEqual(before), "Saved views with newer members were overwritten.");

        File.WriteAllText(path, """{"Version":1,"Views":[{"Id":5}]}""");
        Require(Try(() => new SavedViewStore(path).Load()) is InvalidDataException, "Malformed saved views weren't reported as invalid.");

        File.Delete(path);
        var writer = new SavedViewStore(path);
        writer.Save([new SavedView(Guid.NewGuid(), "First", "", ConnectionListMode.All)]);
        writer.Save([new SavedView(Guid.NewGuid(), "Second", "", ConnectionListMode.All)]);
        var valid = File.ReadAllText(path);
        File.WriteAllText(path, """{"Version":1,"Views":null,"Future":true}""");
        var damaged = new SavedViewStore(path);
        Require(damaged.Load().Single().Name == "First" && damaged.RecoveredFromBackup,
            "A damaged primary with an unknown member didn't recover from its backup.");
        File.WriteAllText(path, valid);
        Mutate(path + ".bak", root => root["Views"]![0]!["Colour"] = "red");
        before = Fingerprints(path, path + ".bak");
        var current = new SavedViewStore(path);
        var views = current.Load();
        Require(Try(() => current.Save(views)) is NotSupportedException && Fingerprints(path, path + ".bak").SequenceEqual(before),
            "A backup with newer members was overwritten.");
    });

    private static void UnknownTemplates() => WithFolder(folder =>
    {
        var path = Path.Combine(folder, "templates.json");
        var seed = new TemplateStore(path);
        seed.Load();
        seed.Save([new ConnectionTemplate(Guid.NewGuid(), "Base", 3389, "Lab")]);
        seed.Load();
        seed.Save([new ConnectionTemplate(Guid.NewGuid(), "SQL", 3389, "Lab")]);
        Mutate(path, root => root["Templates"]![0]!["Colour"] = "red");
        var newer = File.ReadAllBytes(path);
        var store = new TemplateStore(path);
        var templates = store.Load();
        Require(store.RecoveredFromBackup && File.ReadAllBytes(path).SequenceEqual(newer), "Templates with newer members were read partly.");
        store.Save(templates);
        Require(File.ReadAllBytes(Directory.GetFiles(folder, "templates.json.corrupt-*").Single()).SequenceEqual(newer),
            "Templates with newer members weren't kept as a separate copy.");
    });

    /// <summary>The window explains newer data without values, keeps copies when it saves, and leaves a newer format untouched.</summary>
    public static void Desktop() => WithFolder(folder =>
    {
        var path = SeedProfiles(folder, "Lab");
        Mutate(path, profiles => profiles[0]!["Password"] = Canary);
        var settingsPath = Path.Combine(folder, "settings.json");
        var settingsSeed = new AppSettingsStore(settingsPath);
        settingsSeed.Load();
        settingsSeed.Save(new() { Appearance = "Dark" });
        Mutate(settingsPath, root => root["AccentColour"] = "Teal");
        var profileBytes = File.ReadAllBytes(path);
        var settingsBytes = File.ReadAllBytes(settingsPath);
        var saveProfiles = typeof(MainWindow).GetMethod("SaveProfiles", Private)!;

        var window = Window(folder);
        try
        {
            var notices = Notices(window);
            Require(notices.Any(notice => notice.Title == "Connections include newer details" && notice.Details.Contains("“Password” in entry 1")) &&
                notices.Any(notice => notice.Title == "Preferences include newer details" && notice.Details.Contains("“AccentColour”")) &&
                notices.All(notice => !(notice.Message + notice.Details).Contains(Canary)),
                "The startup notices didn't name the newer details, or showed a value.");
            Require(window.Profiles.Single().Name == "Lab" && File.ReadAllBytes(path).SequenceEqual(profileBytes), "Opening the window changed the file.");
            Require(window.IsWorkspaceFile(path) && window.IsWorkspaceFile(path.ToUpperInvariant() + ".BAK") && window.IsWorkspaceFile(settingsPath) &&
                window.IsWorkspaceFile(Path.Combine(folder, "savedviews.json")) && !window.IsWorkspaceFile(Path.Combine(folder, "export.json")),
                "Export could replace RDPlex's own data files.");
            var link = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "elsewhere")).FullName, "export.json");
            Require(CreateHardLink(link, path, IntPtr.Zero), "The test couldn't create a second path to the connections file.");
            try { Require(window.IsWorkspaceFile(link), "Export could replace the connections file through another path to it."); }
            finally { File.Delete(link); }
            window.Profiles[0].Notes = "Edited";
            var saved = false;
            var dialogs = WithDialogClosed(window, () => saved = (bool)saveProfiles.Invoke(window, null)!);
            Require(saved && File.ReadAllBytes(NewerCopies(folder).Single()).SequenceEqual(profileBytes) &&
                dialogs.SequenceEqual(["Previous connections file kept"]) && !File.ReadAllText(path).Contains(Canary),
                "The window's save didn't keep the newer file aside and report it.");
            dialogs = WithDialogClosed(window, () => saved = (bool)saveProfiles.Invoke(window, null)!);
            Require(saved && dialogs.Count == 0, "A later ordinary save reported a kept file again.");
            typeof(MainWindow).GetMethod("SavePreferences", Private)!.Invoke(window, [null]);
            var keptSettings = Path.GetFileName(Directory.GetFiles(folder, "settings.json.newer-*.json").Single());
            Require(((System.Windows.Controls.TextBlock)window.FindName("StatusText")).Text.Contains(keptSettings),
                "Saving preferences didn't name the kept preferences file.");
        }
        finally { CloseWindow(window); }
        Require(File.ReadAllBytes(Directory.GetFiles(folder, "settings.json.newer-*.json").Single()).SequenceEqual(settingsBytes) &&
            !File.ReadAllText(settingsPath).Contains("AccentColour"), "Saving preferences didn't keep the newer file aside exactly once.");

        File.WriteAllText(path, """{"Version":2,"Connections":[]}""");
        var before = Fingerprints(path, path + ".bak");
        window = Window(folder);
        try
        {
            Require(Notices(window).Any(notice => notice.Title == "Connections need a newer version of RDPlex") && window.Profiles.Count == 0,
                "A newer-format file wasn't explained at startup.");
            var saved = true;
            WithDialogClosed(window, () => saved = (bool)saveProfiles.Invoke(window, null)!);
            Require(!saved, "A save was allowed over a newer-format file.");
        }
        finally { CloseWindow(window); }
        Require(Fingerprints(path, path + ".bak").SequenceEqual(before), "The window changed a newer-format file.");
    });

    public static void ExportAndExit() => WithFolder(folder =>
    {
        var path = SeedProfiles(folder, "Lab");
        var kept = path + ".newer-test.json";
        var recovery = Directory.CreateDirectory(Path.Combine(folder, "profile-recovery", "before-1.3.0"));
        var point = Path.Combine(recovery.FullName, "checkpoint.json");
        File.Copy(path, kept);
        File.Copy(path, point);
        var alias = Path.Combine(folder, "alias.json");
        Require(CreateHardLink(alias, point, IntPtr.Zero), "Couldn't create a checkpoint alias.");
        var prefs = Path.Combine(folder, "settings.json");
        File.WriteAllText(prefs, """{"Future":true}""");
        var window = Window(folder);
        string details;
        try
        {
            details = Notices(window).Single(n => n.Title == "Preferences include newer details").Details;
            using var locked = File.Open(point, FileMode.Open, FileAccess.Read, FileShare.Delete);
            foreach (var file in new[] { kept, point, alias, @"\\?\" + point, "templates.json.bak", "savedviews.json.bak", "settings.json.newer-future.json" })
                Require(window.IsWorkspaceFile(Path.Combine(folder, file)), "Export guard missed " + file);
            Require(window.IsWorkspaceFile(@"\\?\" + Path.Combine(recovery.FullName, "new.json")), "New extended-path recovery export allowed.");
            var unrelated = Path.Combine(folder, "export.json");
            Require(!window.IsWorkspaceFile(unrelated), "Ordinary export blocked.");
            var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
            var acl = recovery.GetAccessControl();
            acl.AddAccessRule(deny);
            recovery.SetAccessControl(acl);
            try { Require(!window.IsWorkspaceFile(unrelated), "A locked recovery subfolder blocked an unrelated new export."); }
            finally { acl.RemoveAccessRule(deny); recovery.SetAccessControl(acl); }
            File.WriteAllText(unrelated, "[]");
            Require(!window.IsWorkspaceFile(unrelated), "Existing unrelated export blocked.");
        }
        finally { CloseWindow(window); }
        var saved = Directory.GetFiles(folder, "settings.json.newer-*.json").Single();
        Require(details.Contains(saved) && File.ReadAllText(saved) == """{"Future":true}""",
            "The startup notice didn't identify the exact preferences file retained on close.");
        File.WriteAllText(prefs, """{"Extra":true}""");
        var collided = new AppSettingsStore(prefs);
        var settings = collided.Load();
        var reserved = collided.PendingNewerDataPath!;
        File.WriteAllText(reserved, "unrelated data");
        Require(Try(() => collided.Save(settings)) is SettingsSaveBlockedException && File.ReadAllText(reserved) == "unrelated data" &&
            File.ReadAllText(prefs) == """{"Extra":true}""", "An intervening writer lost the advertised preference path.");
        File.Delete(reserved);
        collided.Save(settings);
        Require(File.ReadAllText(reserved) == """{"Extra":true}""", "Retry did not retain the exact original.");
        File.WriteAllText(prefs, """{"BearerSecretToken":true}""");
        Mutate(path, json => json[0]!["PasswordHash"] = Canary);
        window = Window(folder);
        try
        {
            Require(Notices(window).Count >= 2 && Notices(window).All(n => !n.Details.Contains("PasswordHash") &&
                !n.Details.Contains("BearerSecretToken") && !n.Details.Contains(Canary)), "Unsafe name in a startup notice.");
        }
        finally { CloseWindow(window); }
    });

    private static string SeedProfiles(string folder, params string[] names)
    {
        var path = Path.Combine(folder, "connections.json");
        var seed = new ProfileStore(path);
        seed.Load();
        seed.Save(names.Select(Profile).ToArray());
        seed.Save(seed.Load());
        return path;
    }

    private static void Mutate(string path, Action<JsonNode> change)
    {
        var root = JsonNode.Parse(File.ReadAllText(path))!;
        change(root);
        File.WriteAllText(path, root.ToJsonString());
    }

    private static string WriteImport(string folder, string json)
    {
        var path = Path.Combine(folder, $"import-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        return path;
    }

    private static List<(string Title, string Message, string Details)> Notices(MainWindow window) =>
        ((System.Collections.IEnumerable)typeof(MainWindow).GetField("_startupNotices", Private)!.GetValue(window)!).Cast<object>()
            .Select(notice => (Text(notice, "Title"), Text(notice, "Message"), Text(notice, "Details"))).ToList();

    private static string Text(object notice, string property) => (string?)notice.GetType().GetProperty(property)!.GetValue(notice) ?? "";

    private static string ArchiveText(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return string.Concat(zip.Entries.Select(entry =>
        {
            using var reader = new StreamReader(entry.Open());
            return reader.ReadToEnd();
        }));
    }

    private static string[] NewerCopies(string folder) => Directory.GetFiles(folder, "connections.json.newer-*.json");

    private static string[] RecoveryFiles(string folder)
    {
        var directory = Path.Combine(folder, "profile-recovery");
        return Directory.Exists(directory) ? Directory.GetFiles(directory, "*.json", SearchOption.AllDirectories) : [];
    }

    private static bool SamePath(string? left, string right) =>
        left is not null && string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    private static string?[] Fingerprints(params string[] paths) =>
        paths.Select(path => File.Exists(path) ? Hash(File.ReadAllBytes(path)) : null).ToArray();

    private static MainWindow Window(string folder) => new(new ProfileStore(Path.Combine(folder, "connections.json")),
        new AppSettingsStore(Path.Combine(folder, "settings.json"))) { ShowActivated = false, ShowInTaskbar = false };

    private static void CloseWindow(MainWindow window) => WithDialogClosed(window, window.Close);

    /// <summary>Runs the action, closing a message it opens, and returns the titles of the messages closed.</summary>
    private static List<string> WithDialogClosed(Window owner, Action action)
    {
        var titles = new List<string>();
        _ = new System.Windows.Interop.WindowInteropHelper(owner).EnsureHandle();
        var close = owner.Dispatcher.InvokeAsync(() =>
        {
            foreach (var dialog in Application.Current.Windows.OfType<ChoiceDialog>().ToArray())
            {
                titles.Add(dialog.Title);
                dialog.Close();
            }
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        try { action(); }
        finally { close.Abort(); }
        return titles;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string fileName, string existingFileName, IntPtr securityAttributes);

    private static ConnectionProfile Profile(string name) => new() { Name = name, Host = "fictional.example.test", Group = "Lab" };

    private static Exception? Try(Action action)
    {
        try { action(); return null; }
        catch (Exception exception) { return exception; }
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static void WithFolder(Action<string> action)
    {
        var directory = Directory.CreateTempSubdirectory("rdcm-forward-compatibility-");
        try { action(directory.FullName); }
        finally { directory.Delete(recursive: true); }
    }
}
