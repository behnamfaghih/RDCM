using System.IO;
using System.IO.Compression;
using System.Diagnostics.Tracing;
using System.Text.Json;
using RDCM;

internal static partial class WorkspaceBackupChecks
{
    public static void RunAll(Action<string, Action> run)
    {
        run("workspace backup: exact portable contract recovers through all four stock loaders", RoundTrip);
        run("workspace backup: cancellation after verification and a racing destination preserve existing bytes", Publication);
        run("workspace backup: a stale cached profile or preferences revision fails capture", ExternalChanges);
        run("workspace backup: capture reflects edits to all four stores before opening and holds a deep snapshot", CoherentCapture);
        run("workspace backup: fault and cancellation matrix preserves all stores and cleans staging", Faults);
        run("workspace backup: prepared bundle and final path cannot be replaced through an open write", FileOwnership);
        run("workspace backup: missing primaries, dangling Favourites and invalid records fail closed", InvalidWorkspace);
        run("workspace backup: untrusted ZIP, manifest and payload adversarial matrix", AdversarialArchives);
        run("workspace backup: Notes, profile and aggregate byte limits fail before publication", Limits);
        run("workspace backup: local-only path and zero managed network events", LocalOnly);
        run("workspace check A18: six findings, review actions, privacy and 5000 profiles under one second", CheckWorkspaceInventory);
        run("workspace check A18: cancellation before and during the final view", CheckWorkspaceCancellation);
    }

    private static void RoundTrip() => WithFolder(folder =>
    {
        var fixture = new WorkspaceFixture(folder);
        var snapshot = fixture.Capture();
        fixture.Profile.Name = "After capture";
        fixture.Settings.Appearance = "Dark";

        foreach (var includeNotes in new[] { false, true })
        {
            var file = Path.Combine(folder, $"portable-{includeNotes}.rdcmbackup");
            WorkspaceBackupArchive.Export(file, snapshot, includeNotes, CancellationToken.None);
            var manifest = WorkspaceBackupArchive.Verify(file, CancellationToken.None);
            Require(manifest.NotesIncluded == includeNotes && manifest.CreatedUtc.Offset == TimeSpan.Zero);
            using var zip = ZipFile.OpenRead(file);
            Require(zip.Entries.Select(entry => entry.FullName).SequenceEqual(new[]
                { "manifest.json", "profiles.json", "templates.json", "savedviews.json", "preferences.json" }));
            Require(zip.Entries.All(entry => entry.CompressedLength == entry.Length));
            foreach (var payload in manifest.Payloads)
            {
                using var data = zip.GetEntry(payload.Name)!.Open();
                Require(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)) == payload.Sha256);
            }
            using (var stream = zip.GetEntry("profiles.json")!.Open())
            using (var json = JsonDocument.Parse(stream))
            {
                Require(!json.RootElement[0].TryGetProperty("Address", out _));
                Require(json.RootElement[0].TryGetProperty("Notes", out _) == includeNotes);
            }
            var clean = Directory.CreateDirectory(Path.Combine(folder, $"clean-{includeNotes}")).FullName;
            foreach (var (entry, name) in new[] { ("profiles.json", "connections.json"),
                         ("templates.json", "templates.json"), ("savedviews.json", "savedviews.json"),
                         ("preferences.json", "settings.json") })
                zip.GetEntry(entry)!.ExtractToFile(Path.Combine(clean, name));
            var recovered = new ProfileStore(Path.Combine(clean, "connections.json")).Load().Single();
            Require(recovered.Name == "Fictional workstation" && recovered.Id == fixture.Profile.Id);
            Require(recovered.Notes == (includeNotes ? "Fictional note" : ""));
            Require(recovered.LocalResources?.Clipboard == RedirectionPreference.Block);
            Require(new TemplateStore(Path.Combine(clean, "templates.json")).Load().Single() == fixture.Template);
            Require(new SavedViewStore(Path.Combine(clean, "savedviews.json")).Load().Single() == fixture.View);
            var settings = new AppSettingsStore(Path.Combine(clean, "settings.json")).Load();
            Require(settings.Appearance == "Light" && settings.CompactConnectionList && settings.SidebarCollapsed);
            Require(settings.FavoriteProfileIds.SequenceEqual([fixture.Profile.Id]) && settings.CollapsedGroups.SequenceEqual(["Lab"]));
            Require(settings.RecentConnections.Count == 0 && settings.SidebarWidth == AppSettings.DefaultSidebarWidth && settings.MainWindow is null);
        }
    });

    private static void Publication() => WithFolder(folder =>
    {
        var fixture = new WorkspaceFixture(folder);
        var snapshot = fixture.Capture();
        var destination = Path.Combine(folder, "backup.rdcmbackup");
        using var cancellation = new CancellationTokenSource();
        Expect<OperationCanceledException>(() => WorkspaceBackupArchive.Export(destination, snapshot, false,
            cancellation.Token, checkpoint: (step, _) => { if (step == BackupStep.Publish) cancellation.Cancel(); }));
        Require(!File.Exists(destination) && !Directory.EnumerateFiles(folder, "*.tmp").Any());
        Expect<WorkspaceBackupException>(() => WorkspaceBackupArchive.Export(destination, snapshot, false,
            CancellationToken.None, checkpoint: (step, _) =>
            {
                if (step == BackupStep.Publish) File.WriteAllText(destination, "Keep this file");
            }));
        Require(File.ReadAllText(destination) == "Keep this file" && !Directory.EnumerateFiles(folder, "*.tmp").Any());
    });

    private static void ExternalChanges() => WithFolder(folder =>
    {
        var fixture = new WorkspaceFixture(folder);
        File.AppendAllText(fixture.SettingsStore.FilePath, " ");
        Expect<WorkspaceBackupException>(() => fixture.Capture());
        fixture.SettingsStore.Load();
        File.AppendAllText(fixture.ProfileStore.FilePath, " ");
        Expect<WorkspaceBackupException>(() => fixture.Capture());
        fixture.ProfileStore.Load();
        File.AppendAllText(fixture.Views.WorkspaceFilePath, " ");
        Expect<WorkspaceBackupException>(() => fixture.Capture());
    });

    private static void CoherentCapture() => WithFolder(folder =>
    {
        var fixture = new WorkspaceFixture(folder);
        fixture.Profile.Name = "Before capture";
        fixture.ProfileStore.Save([fixture.Profile]);
        fixture.Template = fixture.Template with { Port = 3391 };
        fixture.Templates.Save([fixture.Template]);
        fixture.View = fixture.View with { Name = "Before capture" };
        fixture.Views.Save([fixture.View]);
        fixture.Settings.Appearance = "Dark";
        fixture.SettingsStore.Save(fixture.Settings);
        var snapshot = fixture.Capture();
        fixture.Profile.Name = "After capture";
        fixture.Profile.Tags = ["After"];
        fixture.ProfileStore.Save([fixture.Profile]);
        fixture.Settings.CollapsedGroups.Clear();
        fixture.Settings.FavoriteProfileIds.Clear();
        fixture.SettingsStore.Save(fixture.Settings);
        Require(snapshot.Profiles.Single().Name == "Before capture" && snapshot.Profiles[0].Tags.SequenceEqual(["Lab", "SQL"]));
        Require(snapshot.Templates.Templates.Single().Port == 3391 && snapshot.SavedViews.Views.Single().Name == "Before capture");
        Require(snapshot.Preferences.Appearance == "Dark" && snapshot.Preferences.CollapsedGroups.Length == 1 &&
                snapshot.Preferences.FavoriteProfileIds.Length == 1);
    });

    private static void InvalidWorkspace() => WithFolder(folder =>
    {
        var fixture = new WorkspaceFixture(folder);
        var path = Path.Combine(folder, "invalid.rdcmbackup");
        fixture.Settings.FavoriteProfileIds.Add(Guid.NewGuid());
        Expect<WorkspaceBackupException>(() => WorkspaceBackupArchive.Export(path, fixture.Capture(), false, CancellationToken.None));
        fixture.Settings.FavoriteProfileIds.RemoveAt(1);
        fixture.Profile.Port = 0;
        Expect<WorkspaceBackupException>(() => WorkspaceBackupArchive.Export(path, fixture.Capture(), false, CancellationToken.None));
        Require(!File.Exists(path));

        fixture.ProfileStore.Save([fixture.Profile]);
        Require(File.Exists(fixture.ProfileStore.BackupPath));
        File.Delete(fixture.ProfileStore.FilePath);
        fixture.ProfileStore.Load();
        Expect<WorkspaceBackupException>(() => fixture.Capture());
        var fresh = Path.Combine(folder, "unused-workspace");
        var profiles = new ProfileStore(Path.Combine(fresh, "connections.json"));
        var settings = new AppSettingsStore(Path.Combine(fresh, "settings.json"));
        var views = new SavedViewStore(Path.Combine(fresh, "savedviews.json"));
        var templates = new TemplateStore(Path.Combine(fresh, "templates.json"));
        var freshSettings = settings.Load();
        var empty = WorkspaceBackupCapture.Take(profiles, settings, templates, views, profiles.Load(), views.Load(),
            freshSettings.Appearance, false, false, [], [], [], true, false, false, CancellationToken.None);
        Require(empty.Profiles.IsEmpty && !Directory.Exists(fresh));
        Expect<WorkspaceBackupException>(() => WorkspaceBackupCapture.Take(profiles, settings, templates, views,
            profiles.Load(), views.Load(), freshSettings.Appearance, false, false, [], [], [], true, false, false, CancellationToken.None,
            beforeSourceChecks: () =>
            {
                Directory.CreateDirectory(fresh);
                Directory.Delete(fresh);
            }));
    });

    private static void Faults() => WithFolder(folder =>
    {
        var fixture = new WorkspaceFixture(folder);
        var snapshot = fixture.Capture();
        var before = Directory.GetFiles(folder).ToDictionary(path => path, File.ReadAllBytes);
        var target = Path.Combine(folder, "never-published.rdcmbackup");
        var faultPoints = Enum.GetValues<BackupStep>().Except([BackupStep.Completed, BackupStep.Cleanup, BackupStep.Validate]);
        foreach (var fault in faultPoints)
        {
            Expect<WorkspaceBackupException>(() => WorkspaceBackupArchive.Export(target, snapshot, false,
                CancellationToken.None, checkpoint: (step, temporary) =>
                {
                    if (step != fault) return;
                    if (temporary is not null) Require(Path.GetDirectoryName(temporary) == folder);
                    throw new IOException("Synthetic stage failure");
                }));
            VerifyNoWrites();
        }
        foreach (var cancelAt in new[] { BackupStep.Validate, BackupStep.SerializeProfiles, BackupStep.WriteViews,
                     BackupStep.Reopen, BackupStep.VerifyChecksums, BackupStep.Publish, BackupStep.Rename })
        {
            using var cancel = new CancellationTokenSource();
            Expect<OperationCanceledException>(() => WorkspaceBackupArchive.Export(target, snapshot, false,
                cancel.Token, checkpoint: (step, _) => { if (step == cancelAt) cancel.Cancel(); }));
            VerifyNoWrites();
        }
        Expect<WorkspaceBackupException>(() => WorkspaceBackupArchive.Export(target, snapshot, false,
            CancellationToken.None, checkpoint: (step, _) =>
            {
                if (step is BackupStep.Flush or BackupStep.Cleanup) throw new IOException("Synthetic cleanup failure");
            }));
        VerifyNoWrites();

        void VerifyNoWrites()
        {
            Require(Directory.GetFiles(folder).ToHashSet().SetEquals(before.Keys));
            foreach (var (path, original) in before) Require(File.ReadAllBytes(path).SequenceEqual(original));
        }
    });

    private static void FileOwnership() => WithFolder(folder =>
    {
        var fixture = new WorkspaceFixture(folder);
        var exportFolder = Directory.CreateDirectory(Path.Combine(folder, "export")).FullName;
        var target = Path.Combine(exportFolder, "backup.rdcmbackup");
        WorkspaceBackupArchive.Export(target, fixture.Capture(), false, CancellationToken.None,
            checkpoint: (step, temp) =>
            {
                if (step != BackupStep.Publish) return;
                Require(File.Exists(temp));
                Expect<IOException>(() => File.WriteAllText(temp!, "Replace verified bundle"));
                Expect<IOException>(() => File.Move(temp!, Path.Combine(folder, "moved.tmp")));
                Expect<IOException>(() => Directory.Move(exportFolder, Path.Combine(folder, "moved")));
            });
        WorkspaceBackupArchive.Verify(target, CancellationToken.None);
        Expect<WorkspaceBackupException>(() => WorkspaceBackupArchive.Export(target, fixture.Capture(), false,
            CancellationToken.None));
        WorkspaceBackupArchive.Verify(target, CancellationToken.None);
    });

    private static void LocalOnly() => WithFolder(folder =>
    {
        var fixture = new WorkspaceFixture(folder);
        using var network = new BackupNetworkEvents();
        var snapshot = fixture.Capture();
        var target = Path.Combine(folder, "backup.rdcmbackup");
        WorkspaceBackupArchive.Export(target, snapshot, false, CancellationToken.None);
        WorkspaceBackupArchive.Verify(target, CancellationToken.None);
        foreach (var invalid in new[] { @"\\fictional.invalid\share\backup.rdcmbackup",
                     Path.Combine(folder, "NUL.rdcmbackup"), Path.Combine(folder, "backup.rdcmbackup:stream") })
        {
            try { WorkspaceBackupArchive.Export(invalid, snapshot, false, CancellationToken.None); }
            catch (WorkspaceBackupException exception) when (exception.Problem == BackupProblem.LocalPath) { continue; }
            throw new InvalidOperationException("The workspace backup path accepted a non-local or special filename.");
        }
        Require(network.Events == 0, "The backup emitted managed DNS, socket, HTTP or TLS events.");
    });

    private sealed class BackupNetworkEvents : EventListener
    {
        private int _events;
        public int Events => Volatile.Read(ref _events);

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name is "System.Net.NameResolution" or "System.Net.Sockets" or "System.Net.Http" or "System.Net.Security")
                EnableEvents(eventSource, EventLevel.Verbose);
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData) =>
            Interlocked.Increment(ref _events);
    }

    private static void WithFolder(Action<string> check)
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-workspace-backup-");
        try { check(folder.FullName); }
        finally { folder.Delete(recursive: true); }
    }

    private static void Require(bool condition, string message = "Workspace backup assertion failed.")
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Expect<T>(Action check) where T : Exception
    {
        try { check(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private sealed class WorkspaceFixture
    {
        public ConnectionProfile Profile { get; }
        public AppSettings Settings { get; }
        public ConnectionTemplate Template { get; set; } = new(Guid.NewGuid(), "Lab template", 3390, "Lab");
        public SavedView View { get; set; } = new(Guid.NewGuid(), "Zero results", "tag:Missing", ConnectionListMode.All);
        public ProfileStore ProfileStore { get; }
        public AppSettingsStore SettingsStore { get; }
        public TemplateStore Templates { get; }
        public SavedViewStore Views { get; }

        public WorkspaceFixture(string folder, ConnectionProfile? profile = null)
        {
            Profile = profile ?? new()
            {
                Name = "Fictional workstation", Host = "workstation.example.test", Group = "Lab", Port = 3390,
                Username = "LAB\\Fictional", Tags = ["SQL", "Lab"], Notes = "Fictional note",
                LocalResources = new() { Clipboard = RedirectionPreference.Block }
            };
            ProfileStore = new(Path.Combine(folder, "connections.json"));
            SettingsStore = new(Path.Combine(folder, "settings.json"));
            Templates = new(Path.Combine(folder, "templates.json"));
            Views = new(Path.Combine(folder, "savedviews.json"));
            Settings = new()
            {
                Appearance = "Light", CompactConnectionList = true, SidebarCollapsed = true,
                FavoriteProfileIds = [Profile.Id], CollapsedGroups = ["Lab"], SidebarWidth = 426,
                RecentConnections = [new() { ProfileId = Profile.Id, LastConnected = DateTimeOffset.UnixEpoch }]
            };
            ProfileStore.Save([Profile]);
            Templates.Save([Template]);
            Views.Save([View]);
            SettingsStore.Save(Settings);
        }

        public WorkspaceBackupSnapshot Capture() => WorkspaceBackupCapture.Take(ProfileStore, SettingsStore,
            Templates, Views, [Profile], [View], Settings.Appearance, Settings.CompactConnectionList,
            Settings.SidebarCollapsed, Settings.CollapsedGroups, Settings.FavoriteProfileIds, Settings.PinnedViews ?? [],
            Settings.ConfirmProductionConnections, Settings.ReopenSessionsAtStartup, Settings.ArrowKeysLeaveSession, CancellationToken.None);
    }
}
