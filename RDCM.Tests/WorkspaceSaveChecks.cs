using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using RDCM;

internal static class WorkspaceSaveChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void RunAll(Action<string, Action> run)
    {
        run("workspace saves D1: locked startup and ordinary close preserve settings", LockedSettingsClose);
        run("workspace saves D1: a stale settings save preserves the newer bytes", StaleSettings);
        run("workspace saves D1/D4: failed corrupt preservation keeps the original and reports the failure", CorruptSettingsClose);
        run("workspace saves D2: repeated stale ordinary profile saves preserve the primary and backup", StaleProfiles);
        run("workspace saves D3: repeated stale template manager saves preserve the primary and backup", StaleTemplates);
        run("workspace saves D4: a failed Favourite save reports its in-memory state", FavouriteFailure);
        run("workspace saves: settings initialize, preserve corrupt bytes, and reject unsupported data", SettingsLifecycle);
        run("workspace saves: settings replacement failure is retryable without a false success", SettingsRetry);
        run("workspace saves: ordinary profile edits and deletions reject external changes", ProfileConflicts);
        run("workspace saves: ordinary template edits and deletions reject external changes", TemplateConflicts);
        run("workspace saves: locked sources and backup rotation preserve all bytes and can be retried", ReplacementFailures);
        run("workspace saves: cooperating writers serialize check and replacement", CompetingWriters);
        run("workspace saves: validation rejects an external rename made during staging", ExternalRename);
        run("workspace saves: access, staging and flush failures preserve affected and unrelated files", StagingFailures);
        run("workspace saves: process interruption before replacement preserves the primary and backup", InterruptedSave);
    }

    private static void LockedSettingsClose() => WithFolder(folder =>
    {
        var path = Path.Combine(folder, "settings.json");
        new AppSettingsStore(path).Save(new() { Appearance = "Dark", CompactConnectionList = true });
        var before = Fingerprints(path);
        MainWindow window;
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            window = Window(folder);
        CloseWindow(window);
        Require(Fingerprints(path).SequenceEqual(before), "An ordinary close overwrote unread settings.");
    });

    private static void StaleSettings() => WithFolder(folder =>
    {
        var path = Path.Combine(folder, "settings.json");
        var original = new AppSettingsStore(path);
        original.Save(new() { Appearance = "Dark" });
        var stale = original.Load();
        var other = new AppSettingsStore(path);
        other.Load();
        other.Save(new() { Appearance = "Light", SidebarCollapsed = true });
        var before = Fingerprints(path);
        stale.SidebarWidth = 350;
        var rejection = Try(() => original.Save(stale));
        Require(Fingerprints(path).SequenceEqual(before), "A stale preference save overwrote newer settings.");
        Require(rejection is not null, "The stale preference save reported success.");
    });

    private static void CorruptSettingsClose() => WithFolder(folder =>
    {
        var path = Path.Combine(folder, "settings.json");
        File.WriteAllText(path, "{ malformed");
        Directory.CreateDirectory(path + ".invalid");
        var before = Fingerprints(path);
        var window = Window(folder);
        var notices = (System.Collections.IEnumerable)typeof(MainWindow).GetField("_startupNotices", Private)!.GetValue(window)!;
        var notice = notices.Cast<object>().Single();
        var details = (string?)notice.GetType().GetProperty("Details")!.GetValue(notice);
        CloseWindow(window);
        Require(Fingerprints(path).SequenceEqual(before) && details?.Contains("couldn't preserve", StringComparison.Ordinal) == true,
            "The warning claimed preservation or an ordinary close overwrote the unpreserved original.");
    });

    private static void StaleProfiles() => WithFolder(folder =>
    {
        var path = Path.Combine(folder, "connections.json");
        var original = new ProfileStore(path);
        original.Save([Profile("Original")]);
        var stale = original.Load();
        var other = new ProfileStore(path);
        var current = other.Load();
        other.Save([..current, Profile("External")]);
        var backup = path + ".bak";
        var import = Path.Combine(folder, "import.json");
        ProfileStore.Export(import, [Profile("Reviewed")]);
        var recovery = other.Apply(other.PreviewImport(other.Load(), import));
        var watched = new[] { path, backup, recovery.FilePath };
        var before = Fingerprints(watched);
        var rejections = Enumerable.Range(1, 2).Select(i =>
        {
            stale[0].Notes = $"Local edit {i}";
            return Try(() => original.Save(stale));
        }).ToArray();
        Require(Fingerprints(watched).SequenceEqual(before), "Repeated stale saves changed the primary, backup, or recovery point.");
        Require(rejections.All(error => error is ProfileSourceChangedException), "Ordinary saves did not report a source conflict.");
    });

    private static void StaleTemplates() => WithFolder(folder =>
    {
        var path = Path.Combine(folder, "templates.json");
        var original = new TemplateStore(path);
        var template = Template("Original");
        original.Save([template]);
        var manager = new TemplateManagerDialog(original, original.Load());
        var other = new TemplateStore(path);
        other.Load();
        other.Save([template, Template("External")]);
        var before = Fingerprints(path, path + ".bak");
        try
        {
            foreach (var port in new[] { 3390, 3391 })
                WithDialogClosed(manager, () => typeof(TemplateManagerDialog).GetMethod("Save", Private)!
                    .Invoke(manager, [new[] { template with { Port = port } }, template.Id]));
            manager.Show();
            Exception? failure = null;
            var exercised = false;
            var check = manager.Dispatcher.InvokeAsync(() =>
            {
                var editor = Application.Current.Windows.OfType<TemplateEditorDialog>().Single();
                try
                {
                    var input = (TextBox)editor.FindName("TemplatePortBox");
                    input.Text = "3392";
                    var save = (Button)editor.FindName("TemplateSaveButton");
                    save.Focus();
                    WithDialogClosed(editor, () => save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                    Require(editor.IsVisible && input.Text == "3392" && editor.Result is null,
                        "The failed save closed the editor or discarded the draft.");
                    exercised = true;
                }
                catch (Exception error) { failure = error; }
                finally { if (editor.IsVisible) editor.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            ((Button)manager.FindName("EditTemplateButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check.Abort();
            if (failure is not null) throw failure;
            Require(exercised, "The template editor did not open for the draft check.");
        }
        finally { manager.Close(); }
        Require(Fingerprints(path, path + ".bak").SequenceEqual(before), "Repeated stale manager saves discarded the external template and rotated the backup.");
    });

    private static void FavouriteFailure() => WithFolder(folder =>
    {
        var path = Path.Combine(folder, "settings.json");
        var profile = Profile("Synthetic");
        new ProfileStore(Path.Combine(folder, "connections.json")).Save([profile]);
        new AppSettingsStore(path).Save(new());
        var before = Fingerprints(path);
        var window = Window(folder);
        string status;
        try
        {
            window.Show();
            var search = (TextBox)window.FindName("SearchBox");
            search.Focus();
            var focus = FocusManager.GetFocusedElement(window);
            var statusElement = (TextBlock)window.FindName("StatusText");
            var peer = UIElementAutomationPeer.CreatePeerForElement(statusElement)!;
            Require(peer.GetLiveSetting() == AutomationLiveSetting.Polite, "Preference status lacks polite announcements.");

            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                typeof(MainWindow).GetMethod("ToggleFavorite", Private)!.Invoke(window, [window.Profiles.Single()]);
            status = statusElement.Text;
            Require(window.FavoriteIds.Contains(profile.Id) && Fingerprints(path).SequenceEqual(before)
                && status.Contains("session", StringComparison.OrdinalIgnoreCase) && status.Contains("couldn't save", StringComparison.Ordinal)
                && peer.GetName() == status && ReferenceEquals(focus, FocusManager.GetFocusedElement(window)),
                $"The failed save presented '{status}' while the change was only in memory.");
            typeof(MainWindow).GetMethod("SavePreferences", Private)!.Invoke(window, new object?[] { "Favourite saved" });
            Require(new AppSettingsStore(path).Load().FavoriteProfileIds.SequenceEqual([profile.Id])
                && peer.GetName() == "Favourite saved", "Retry did not persist and announce the pending Favourite.");
            typeof(MainWindow).GetMethod("ToggleFavorite", Private)!.Invoke(window, [window.Profiles.Single()]);
            Require(new AppSettingsStore(path).Load().FavoriteProfileIds.Count == 0
                && peer.GetName().StartsWith("Removed ", StringComparison.Ordinal), "Successful action did not persist and announce its outcome.");
        }
        finally { CloseWindow(window); }
    });

    private static void SettingsLifecycle() => WithFolder(folder =>
    {
        var path = Path.Combine(folder, "settings.json");
        var store = new AppSettingsStore(path);
        var settings = store.Load();
        Require(!File.Exists(path), "First-run load touched the file.");
        settings.Appearance = "Dark";
        store.Save(settings);
        Require(new AppSettingsStore(path).Load().Appearance == "Dark", "First-run save did not persist.");

        File.WriteAllText(path, "{ synthetic malformed preferences");
        var damaged = Fingerprints(path).Single();
        Require(Try(() => store.Load()) is System.Text.Json.JsonException, "Malformed settings were accepted.");
        Require(store.PreservedInvalidPath == store.InvalidCopyPath
            && Fingerprints(store.InvalidCopyPath).Single() == damaged, "Malformed settings were not copied and verified.");
        store.Save(new() { Appearance = "Light" });
        Require(new AppSettingsStore(path).Load().Appearance == "Light"
            && Fingerprints(store.InvalidCopyPath).Single() == damaged, "Recovery did not preserve the corrupt original.");

        File.WriteAllText(path, "{\"Version\":2,\"Appearance\":\"Dark\"}");
        var unsupported = Fingerprints(path, store.InvalidCopyPath);
        Require(Try(() => store.Load()) is NotSupportedException &&
            Try(() => store.Save(new())) is SettingsSaveBlockedException &&
            Fingerprints(path, store.InvalidCopyPath).SequenceEqual(unsupported), "Unsupported settings were changed.");
    });

    private static void SettingsRetry() => WithFolder(folder =>
    {
        var path = Path.Combine(folder, "settings.json");
        var a = new AppSettingsStore(path);
        a.Save(new() { Appearance = "Dark" });
        var before = Fingerprints(path, a.InvalidCopyPath);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Require(Try(() => a.Save(new() { Appearance = "Light" })) is IOException or UnauthorizedAccessException,
                "A replacement succeeded despite a delete-sharing lock.");
        Require(Fingerprints(path, a.InvalidCopyPath).SequenceEqual(before), "Failed replacement changed preferences.");
        a.Save(new() { Appearance = "Light" });
        Require(new AppSettingsStore(path).Load().Appearance == "Light", "Retry did not persist.");

        var missing = new AppSettingsStore(Path.Combine(folder, "late-settings.json"));
        missing.Load();
        new AppSettingsStore(missing.FilePath).Save(new() { Appearance = "Dark" });
        var late = Fingerprints(missing.FilePath);
        for (var attempt = 0; attempt < 2; attempt++)
            Require(Try(() => missing.Save(new())) is SettingsSaveBlockedException &&
                Fingerprints(missing.FilePath).SequenceEqual(late), "First-run save overwrote a file that appeared after load.");
    });

    private static void ProfileConflicts() => WithFolder(folder =>
    {
        foreach (var delete in new[] { false, true })
        {
            var path = Path.Combine(folder, $"profiles-{delete}.json");
            var first = new ProfileStore(path);
            var second = new ProfileStore(path);
            first.Save([Profile("Original")]);
            var a = first.Load();
            var b = second.Load();
            b[0].Notes = "External edit";
            second.Save(delete ? [] : b);
            var before = Fingerprints(path, first.BackupPath);
            a[0].Notes = "Mutated stale inventory";
            for (var attempt = 0; attempt < 2; attempt++)
                Require(Try(() => first.Save(a)) is ProfileSourceChangedException &&
                    Fingerprints(path, first.BackupPath).SequenceEqual(before), "Profile write did not preserve external bytes.");
        }
    });

    private static void TemplateConflicts() => WithFolder(folder =>
    {
        foreach (var delete in new[] { false, true })
        {
            var path = Path.Combine(folder, $"templates-{delete}.json");
            var first = new TemplateStore(path);
            var second = new TemplateStore(path);
            first.Save([Template("Original")]);
            var a = first.Load().Single();
            var b = second.Load().Single();
            second.Save(delete ? [] : [b with { Port = 3391 }]);
            var before = Fingerprints(path, path + ".bak");
            for (var attempt = 0; attempt < 2; attempt++)
                Require(Try(() => first.Save([a with { Port = 3392 }])) is TemplateSourceChangedException &&
                    Fingerprints(path, path + ".bak").SequenceEqual(before), "Template write did not preserve external bytes.");
        }
    });

    private static void ReplacementFailures() => WithFolder(folder =>
    {
        var p = new ProfileStore(Path.Combine(folder, "connections.json"));
        var t = new TemplateStore(Path.Combine(folder, "templates.json"));
        p.Save([Profile("First profile")]); p.Save([Profile("Current profile")]);
        t.Save([Template("First template")]); t.Save([Template("Current template")]);
        foreach (var (path, save) in new (string, Action)[]
        {
            (p.FilePath, () => p.Save([Profile("New profile")])),
            (t.WorkspaceFilePath, () => t.Save([Template("New template")]))
        })
        {
            var watched = new[] { p.FilePath, p.BackupPath, t.WorkspaceFilePath, t.WorkspaceFilePath + ".bak" };
            var before = Fingerprints(watched);
            foreach (var blocked in new[] { path, path + ".bak" })
            {
                using (File.Open(blocked, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Require(Try(save) is IOException or UnauthorizedAccessException, "A locked file was replaced.");
                Require(Fingerprints(watched).SequenceEqual(before), "A failed write changed a store or rotation backup.");
            }
            var previous = Fingerprints(path).Single();
            save();
            Require(Fingerprints(path + ".bak").Single() == previous, "The retry did not rotate the previous primary.");
        }
    });

    private static void CompetingWriters() => WithFolder(folder =>
    {
        var path = Path.Combine(folder, "settings.json");
        var seed = new AppSettingsStore(path);
        seed.Save(new());
        var a = new AppSettingsStore(path);
        var b = new AppSettingsStore(path);
        a.Load();
        b.Load();
        using var barrier = new Barrier(2);
        Task<Exception?> Start(AppSettingsStore store, string appearance) => Task.Run(() =>
        {
            Require(barrier.SignalAndWait(TimeSpan.FromSeconds(5)), "Writer barrier timed out.");
            return Try(() => store.Save(new() { Appearance = appearance }));
        });
        var one = Start(a, "Light");
        var two = Start(b, "Dark");
        Require(Task.WaitAll([one, two], TimeSpan.FromSeconds(10)), "Writer tasks timed out.");
        Require((one.Result is null && two.Result is SettingsSaveBlockedException && seed.Load().Appearance == "Light") ||
            (two.Result is null && one.Result is SettingsSaveBlockedException && seed.Load().Appearance == "Dark"),
            "Cooperating writes did not produce one winner and a rejection.");
    });

    private static void ExternalRename() => WithFolder(folder =>
    {
        var file = Path.Combine(folder, "current");
        var backup = file + ".bak";
        var external = file + ".external";
        File.WriteAllText(file, "original");
        File.WriteAllText(backup, "earlier");
        File.WriteAllText(external, "external version");
        var intended = Fingerprints(external, backup);
        var failure = Try(() => WorkspaceFileWrite.Commit(file, WorkspaceFileWrite.ReadRevision(file),
            () => new ProfileSourceChangedException(), () => [1, 2], backup, beforeStaging: () =>
            {
                Require(Try(() => File.WriteAllText(file, "in-place edit")) is IOException,
                    "The verified source allowed an in-place write during staging.");
                File.Replace(external, file, file + ".moved");
            }));
        Require(failure is ProfileSourceChangedException && Fingerprints(file, backup).SequenceEqual(intended),
            "The identity check missed the external atomic replacement.");
    });

    private static void StagingFailures() => WithFolder(folder =>
    {
        var file = Path.Combine(folder, "primary");
        var backup = file + ".bak";
        var unrelated = Path.Combine(folder, "unrelated");
        File.WriteAllText(file, "valid");
        File.WriteAllText(backup, "previous");
        File.WriteAllText(unrelated, "untouched");
        var before = Fingerprints(file, backup, unrelated);
        Exception? Fail(Func<byte[]> serialize, Action<FileStream>? flush = null) => Try(() => WorkspaceFileWrite.Commit(
            file, WorkspaceFileWrite.ReadRevision(file), () => new ProfileSourceChangedException(), serialize, backup,
            beforeFlush: flush));
        Require(Fail(() => throw new UnauthorizedAccessException("Injected staging access failure")) is UnauthorizedAccessException,
            "Access failure did not reject the write.");
        Require(Fail(() => [1, 2], _ => throw new IOException("Injected flush failure")) is IOException,
            "Flush failure did not reject the write.");
        Require(Fingerprints(file, backup, unrelated).SequenceEqual(before) && !Directory.GetFiles(folder, "*.tmp").Any(),
            "Failure changed committed data or left staging files.");
    });

    internal static void InterruptChild(string file, string ready)
    {
        WorkspaceFileWrite.Locked(file, () => WorkspaceFileWrite.Commit(file, WorkspaceFileWrite.ReadRevision(file),
            () => new ProfileSourceChangedException(), () => "synthetic replacement"u8.ToArray(), file + ".bak",
            beforeFlush: stream =>
            {
                stream.Flush(flushToDisk: true);
                File.WriteAllText(ready, "staged");
                Thread.Sleep(TimeSpan.FromSeconds(15));
                throw new IOException("The interruption test did not terminate its child.");
            }));
    }

    private static void InterruptedSave() => WithFolder(folder =>
    {
        var file = Path.Combine(folder, "primary");
        var backup = file + ".bak";
        File.WriteAllText(file, "current");
        File.WriteAllText(backup, "backup");
        var before = Fingerprints(file, backup);
        var ready = Path.Combine(folder, "staged");
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(WorkspaceSaveChecks).Assembly.Location);
        foreach (var arg in new[] { "--workspace-save-interrupt", file, ready }) start.ArgumentList.Add(arg);
        using var child = Process.Start(start)!;
        try
        {
            Require(SpinWait.SpinUntil(() => File.Exists(ready) || child.HasExited, TimeSpan.FromSeconds(10))
                && File.Exists(ready) && !child.HasExited, "The child did not reach the flushed staging point.");
            child.Kill();
            Require(child.WaitForExit(5000), "The interrupted writer did not exit.");
            Require(Fingerprints(file, backup).SequenceEqual(before) && Directory.GetFiles(folder, "*.tmp").Length == 1,
                "Interrupted staging unexpectedly changed the committed files.");
            WorkspaceFileWrite.Locked(file, () => WorkspaceFileWrite.Commit(file, WorkspaceFileWrite.ReadRevision(file),
                () => new ProfileSourceChangedException(), () => "retry"u8.ToArray(), backup));
            Require(File.ReadAllText(file) == "retry" && Fingerprints(backup).Single() == before[0],
                "A later writer could not verify and save after the interruption.");
        }
        finally
        {
            if (!child.HasExited) { child.Kill(); child.WaitForExit(5000); }
        }
    });

    private static MainWindow Window(string folder) => new(new ProfileStore(Path.Combine(folder, "connections.json")),
        new AppSettingsStore(Path.Combine(folder, "settings.json"))) { ShowActivated = false, ShowInTaskbar = false };

    private static void CloseWindow(MainWindow window) => WithDialogClosed(window, window.Close);

    private static void WithDialogClosed(Window owner, Action action)
    {
        _ = new System.Windows.Interop.WindowInteropHelper(owner).EnsureHandle();
        var close = owner.Dispatcher.InvokeAsync(() =>
        {
            foreach (var dialog in Application.Current.Windows.OfType<ChoiceDialog>().ToArray())
                dialog.Close();
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        try { action(); }
        finally { close.Abort(); }
    }

    private static ConnectionProfile Profile(string name) => new() { Name = name, Host = "fictional.example.test", Group = "Lab" };
    private static ConnectionTemplate Template(string name) => new(Guid.NewGuid(), name, 3389, "Lab");

    private static string?[] Fingerprints(params string[] paths) =>
        paths.Select(path => File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : null).ToArray();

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
        var dir = Directory.CreateTempSubdirectory("rdcm-workspace-write-");
        try { action(dir.FullName); }
        finally { dir.Delete(recursive: true); }
    }
}
