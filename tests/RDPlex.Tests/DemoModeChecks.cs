using System.IO;
using System.Reflection;
using System.Windows.Threading;
using RDCM;

/// <summary>
/// S23 (F11, TD-11): isolated demo mode. Only synthetic data in temporary folders: the user's own data folder is compared
/// as a path and never opened; a temporary stand-in for it is checked byte for byte. No Remote Desktop host is contacted,
/// no pipe is opened and no jump list is published.
/// </summary>
internal static class DemoModeChecks
{
    public static void RunAll(Action<string, Action> run)
    {
        run("S23 --demo parsing: only '--demo' on its own starts the demo, --demo with anything else (including --connect) is refused, and other arguments behave as before",
            Parsing);
        run("S23 demo data: eight fictional connections under the reserved .example domain, three favourites, sample username only",
            FictionalData);
        run("S23 demo isolation: reject overlapping and network temporary roots before creation, and return synthetic recovery results for names and IP literals",
            Isolation);
        run("S23 demo folder: a new folder under %TEMP% outside RDPlex's data folder, its own single-instance name, seeded through the normal stores without credentials and removed on dispose",
            Workspace);
    }

    private static void Parsing()
    {
        Check(DemoMode.Parse(null) == DemoRequestKind.None && DemoMode.Parse([]) == DemoRequestKind.None &&
              DemoMode.Parse(["--verbose"]) == DemoRequestKind.None && DemoMode.Parse(["demo"]) == DemoRequestKind.None &&
              DemoMode.Parse(["-demo"]) == DemoRequestKind.None, "no --demo leaves startup unchanged");
        Check(DemoMode.Parse(["--demo"]) == DemoRequestKind.Demo && DemoMode.Parse(["--DEMO"]) == DemoRequestKind.Demo, "--demo alone");
        var id = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e").ToString("D");
        string[][] refused =
        [
            ["--demo", "--demo"], ["--demo", "extra"], ["extra", "--demo"], ["--demo", "--connect", id], ["--connect", id, "--demo"],
            ["--demo", ""]
        ];
        foreach (var args in refused)
            Check(DemoMode.Parse(args) == DemoRequestKind.Invalid, $"refused form with {args.Length} arguments");
        // --connect parsing is unchanged by --demo alone, and the refusal never quotes the arguments.
        Check(ConnectHandoff.Parse(["--demo"]) == StartupRequest.None, "--connect ignores --demo");
        Check(!DemoMode.InvalidMessage.Contains(id, StringComparison.OrdinalIgnoreCase), "message quotes nothing");
        Check(DemoMode.IsDemoWindowTitle(DemoMode.WindowTitle) && DemoMode.IsDemoWindowTitle("RDCM - Demo (fictional connections)") &&
              !DemoMode.IsDemoWindowTitle("RDPlex") && !DemoMode.IsDemoWindowTitle("RDCM") && !DemoMode.IsDemoWindowTitle(null),
            "demo window title is recognised exactly");
    }

    private static void FictionalData()
    {
        var profiles = DemoMode.Profiles();
        Check(profiles.Count == 8 && profiles.Select(profile => profile.Id).Distinct().Count() == 8, "eight distinct connections");
        Check(profiles.All(profile => profile.Host.EndsWith(".rdplex.example", StringComparison.Ordinal) &&
                                      Uri.CheckHostName(profile.Host) == UriHostNameType.Dns && profile.Port == 3389),
            "every host is under the reserved .example top-level domain");
        Check(profiles.All(profile => profile.Username == @"EXAMPLE\demo.admin" && profile.Notes.Contains("Fictional", StringComparison.Ordinal)),
            "sample username and fictional notes");
        Check(profiles.Select(profile => profile.Group).Distinct().Order().SequenceEqual(["Development", "Production", "Staging"]), "groups");
        Check(DemoMode.FavoriteIds.Count == 3 && DemoMode.FavoriteIds.All(id => profiles.Any(profile => profile.Id == id)), "favourites exist");
        // A new list each time, so the demo window can't change the built-in data.
        profiles[0].Name = "Changed";
        Check(DemoMode.Profiles()[0].Name == "Developer Workstation", "fresh list per call");
    }

    private static void Isolation()
    {
        const string own = @"C:\Synthetic\RDCM";
        DemoMode.ValidateTemporaryRoot(@"C:\Synthetic\Temp", own);
        DemoMode.ValidateTemporaryRoot(@"C:\Synthetic\RDCM-other", own);
        foreach (var root in new[] { own, @"C:\Synthetic\rdcm\Temp", @"C:\Synthetic\Temp\..\RDCM", @"\\fictional.invalid\share", "relative" })
        {
            var rejected = false;
            try { DemoMode.ValidateTemporaryRoot(root, own); }
            catch (IOException) { rejected = true; }
            Check(rejected, "unsafe temporary root rejected by path comparison alone");
        }

        var probe = DemoReachabilityProbe.Instance;
        foreach (var host in new[] { "dev-01.rdplex.example", "edited.example.invalid", "192.0.2.10", "[2001:db8::1]", "" })
        {
            var result = probe.CheckAsync(host, 3389, ConnectionRecovery.CheckTimeout, CancellationToken.None);
            Check(result.IsCompletedSuccessfully && result.Result == new ReachabilityResult(NameCheck.NotFound, PortCheck.NotChecked),
                "demo recovery completes in memory and never reports an open port");
        }
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Check(probe.CheckAsync("dev-01.rdplex.example", 3389, ConnectionRecovery.CheckTimeout, cancelled.Token).IsCanceled,
            "demo recovery respects cancellation");
    }

    private static void Workspace()
    {
        var ownDataFolder = Path.GetDirectoryName(new ProfileStore().FilePath)!;
        string directory;
        using (var first = DemoWorkspace.Create())
        using (var second = DemoWorkspace.Create())
        {
            directory = first.DirectoryPath;
            Check(Directory.Exists(directory) && Path.GetFileName(directory).StartsWith(DemoMode.FolderPrefix, StringComparison.Ordinal) &&
                  string.Equals(Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(directory)!),
                      Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())), StringComparison.OrdinalIgnoreCase),
                "a new RDCM-Demo- folder directly under %TEMP%");
            Check(!DemoMode.IsWithinFolder(directory, ownDataFolder) && !DemoMode.IsWithinFolder(ownDataFolder, directory),
                "the demo folder and RDPlex's own data folder don't overlap");
            Check(first.DirectoryPath != second.DirectoryPath && first.InstanceName != second.InstanceName &&
                  first.InstanceName != SingleInstanceGuard.NameFor(ownDataFolder), "each demo has its own single-instance name");
            var files = Directory.GetFiles(directory, "*", SearchOption.AllDirectories);
            Check(files.All(file => DemoMode.IsWithinFolder(file, directory)), "seeding wrote only inside the demo folder");
            Check(files.All(file => !File.ReadAllText(file).Contains("Password", StringComparison.OrdinalIgnoreCase)),
                "no credential member in the seeded files");
            var loaded = new ProfileStore(first.ProfilesPath).Load();
            Check(loaded.Select(profile => (profile.Id, profile.Host)).SequenceEqual(DemoMode.Profiles().Select(profile => (profile.Id, profile.Host))),
                "seeded connections load through the normal store");
            Check(new AppSettingsStore(first.SettingsPath).Load().FavoriteProfileIds.SequenceEqual(DemoMode.FavoriteIds), "seeded favourites");
        }
        Check(!Directory.Exists(directory), "the demo folder is removed on dispose");
    }

    private static void Preview(MainWindow window, SessionIdentity identity)
    {
        var observed = false;
        Exception? failure = null;
        window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var preview = window.OwnedWindows.Cast<System.Windows.Window>().SingleOrDefault();
            try
            {
                if (preview?.Content is not SessionView view)
                    throw new InvalidOperationException("The offline preview did not open.");
                Check(view.HostContainer.Child is null && view.StatePanel.IsVisible &&
                      view.StatusTextBlock.Text == "Demo · Simulated failure", "the demo never attaches an RDP surface");
                view.PanelPrimaryButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Check(!view.StatePanel.IsVisible && view.HostContainer.Child is System.Windows.Controls.StackPanel &&
                      view.StatusTextBlock.Text == "Demo · Simulated connection", "Try again shows only a simulated recovery");
                observed = true;
            }
            catch (Exception exception) { failure = exception; }
            finally { preview?.Close(); }
        });
        typeof(MainWindow).GetMethod("OpenTab", BindingFlags.NonPublic | BindingFlags.Instance,
            [typeof(SessionIdentity), typeof(ProfileDisplay)])!.Invoke(window, [identity, null]);
        if (failure is not null) throw new InvalidOperationException("Demo preview failed.", failure);
        Check(observed && window.Tabs.Count == 0, "no native tab was created");
    }

    /// <summary>
    /// A full demo window run against a byte-checked stand-in for %LOCALAPPDATA%\RDCM: every store and log path the window
    /// holds is inside the demo folder, the title says Demo, no jump list is published, and closing it changes nothing
    /// outside the demo folder, which is then removed.
    /// </summary>
    public static void Desktop()
    {
        var standIn = Directory.CreateTempSubdirectory("rdcm-s23-own-");
        try
        {
            File.WriteAllText(Path.Combine(standIn.FullName, "connections.json"),
                """[{"Id":"11111111-2222-3333-4444-555555555555","Name":"Own","Host":"own.rdcm-test.invalid","Port":3389,"Username":"","Group":"General"}]""");
            File.WriteAllText(Path.Combine(standIn.FullName, "settings.json"), """{"SidebarWidth":300}""");
            File.WriteAllText(Path.Combine(standIn.FullName, "templates.json"), "[]");
            File.WriteAllText(Path.Combine(standIn.FullName, "savedviews.json"), "[]");
            var ordinaryLogs = Directory.CreateDirectory(Path.Combine(standIn.FullName, "Logs"));
            File.WriteAllText(Path.Combine(ordinaryLogs.FullName, DiagnosticLog.FileName), "ordinary log");
            var before = Snapshot(standIn.FullName);
            Check(AppLog.ActiveDiagnosticLog is null, "no ambient file sink before demo startup");

            string directory;
            using (var demo = DemoWorkspace.Create(standIn.FullName))
            {
                directory = demo.DirectoryPath;
                Check(!DemoMode.IsWithinFolder(directory, standIn.FullName), "the demo folder is separate from the stand-in");
                var window = demo.OpenWindow();
                window.ShowActivated = false;
                window.ShowInTaskbar = false;
                try
                {
                    window.Show();
                    window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);
                    Check(window.Title == DemoMode.WindowTitle && window.JumpListPublisher is null, "Demo title and no jump list");
                    Check(window.IsDemo && ReferenceEquals(window.ReachabilityProbe, DemoReachabilityProbe.Instance),
                        "the demo window uses the synthetic recovery probe");
                    var tabsBefore = window.Tabs.Count;
                    var selectionBefore = window.ConnectionsList.SelectedItem;
                    Check(window.HandleConnectRequest(Guid.Empty) == ConnectOutcome.Busy &&
                          window.Tabs.Count == tabsBefore && ReferenceEquals(window.ConnectionsList.SelectedItem, selectionBefore),
                        "demo hand-offs are rejected before profile resolution or tab creation");
                    Check(window.Profiles.Count == 8 && window.Profiles.All(profile => profile.Host.EndsWith(".example", StringComparison.Ordinal)),
                        "the window shows the fictional connections");
                    Preview(window, SessionIdentity.Capture(window.Profiles[0]));
                    Preview(window, SessionIdentity.ForQuickConnect(new QuickConnectEndpoint("test.invalid", 3389, "")));
                    var originalCount = window.Profiles.Count;
                    window.ImportFiles([Path.Combine(standIn.FullName, "connections.json")]);
                    Check(window.Profiles.Count == originalCount && window.OwnedWindows.Count == 0, "demo import is refused");
                    window.ShowWorkspaceBackup(_ => throw new InvalidOperationException("Demo backup dialog opened."));
                    window.OpenFolder = _ => throw new InvalidOperationException("Explorer opened.");
                    Check(window.OpenDiagnosticsFolder() is not null && DemoMode.IsWithinFolder(window.DiagnosticsFolder, directory),
                        "the log stays in the demo folder and cannot launch Explorer");
                    Check(AppLog.ActiveDiagnosticLog is null, "demo diagnostics default to off");
                    window.SetDiagnosticLog(true);
                    var sink = AppLog.ActiveDiagnosticLog ?? throw new InvalidOperationException("No demo log.");
                    Check(DemoMode.IsWithinFolder(sink.FilePath, directory) && sink.Folder == window.DiagnosticsFolder,
                        "the active application error sink belongs to the demo");
                    AppLog.Error("Synthetic isolation marker", new InvalidOperationException());
                    Check(File.ReadAllText(sink.FilePath).Contains("Synthetic isolation marker", StringComparison.Ordinal),
                        "the demo log received the application error");
                    foreach (var path in WindowPaths(window))
                        Check(DemoMode.IsWithinFolder(path, directory), "every data path the window holds is in the demo folder");
                }
                finally
                {
                    window.Close();
                }
                Check(AppLog.ActiveDiagnosticLog is null, "demo close detaches the file sink");
                Check(File.Exists(demo.SettingsPath), "preferences were saved to the demo folder on close");
            }
            Check(!Directory.Exists(directory), "the demo folder is removed after the run");
            var after = Snapshot(standIn.FullName);
            Check(before.Count == after.Count && before.All(entry => after.TryGetValue(entry.Key, out var bytes) && bytes.AsSpan().SequenceEqual(entry.Value)),
                "the stand-in data folder is byte-identical after a demo run");
        }
        finally
        {
            standIn.Delete(recursive: true);
        }
    }

    private static IEnumerable<string> WindowPaths(MainWindow window)
    {
        object Field(string name) =>
            typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(window)
            ?? throw new InvalidOperationException($"MainWindow.{name} is missing.");
        var store = (ProfileStore)Field("_store");
        yield return store.FilePath;
        yield return store.BackupPath;
        yield return ((AppSettingsStore)Field("_settingsStore")).FilePath;
        yield return ((TemplateStore)Field("_templateStore")).WorkspaceFilePath;
        yield return ((SavedViewStore)Field("_savedViewStore")).WorkspaceFilePath;
        yield return ((DiagnosticLog)Field("_diagnosticLog")).FilePath;
    }

    private static Dictionary<string, byte[]> Snapshot(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(file => Path.GetRelativePath(folder, file), File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);

    private static void Check(bool condition, string scenario)
    {
        if (!condition) throw new InvalidOperationException($"S23 check failed: {scenario}");
    }
}
