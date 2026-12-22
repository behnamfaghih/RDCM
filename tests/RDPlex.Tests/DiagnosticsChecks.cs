using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using RDCM;

/// <summary>
/// S20: E3 fatal error handling, E2 opt-in diagnostic log and E4 startup timing. Every value is synthetic; no check reads
/// the user's data folder, contacts a host or opens Explorer.
/// </summary>
internal static class DiagnosticsChecks
{
    /// <summary>E4: window construction, loading 5,000 profiles from disk and the first list paint, median of three.</summary>
    public const double StartupBudgetMs = 2000;

    private const string SyntheticName = "Payroll Ledger";
    private const string SyntheticHost = "payroll-01.contoso.example";
    private const string SyntheticUser = @"CONTOSO\avery.synthetic";

    public static void Redaction()
    {
        var profile = new ConnectionProfile { Name = SyntheticName, Host = SyntheticHost, Port = 3390, Username = SyntheticUser, Group = "Finance" };
        var quick = SessionIdentity.ForQuickConnect(new QuickConnectEndpoint("10.20.30.40", 3389, "ops@contoso.example"));
        var redactor = DiagnosticRedactor.ForWorkspace([profile], [quick]);
        var profileFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var text = $"Opening {SyntheticName} at {SyntheticHost}:3390 as {SyntheticUser}; also avery.synthetic, ops@contoso.example, " +
                   $"10.20.30.40 and {Path.Combine(profileFolder, "Documents", "export.json")} on {Environment.MachineName}. Payroll Ledgers stay.";
        var redacted = redactor.Redact(text);
        // The control sentence deliberately contains the connection name as part of a longer word, so the secrets scan
        // runs on the output with exactly that one trailing sentence removed; its survival is checked separately below.
        const string LongerWordControl = " Payroll Ledgers stay.";
        Check(redacted.EndsWith(LongerWordControl, StringComparison.Ordinal), $"the longer-word control sentence survives at the end: {redacted}");
        var scanned = redacted[..^LongerWordControl.Length];
        foreach (var secret in new[] { SyntheticName, SyntheticHost, "avery.synthetic", "CONTOSO", "ops@contoso.example", "10.20.30.40", profileFolder })
            Check(!scanned.Contains(secret, StringComparison.OrdinalIgnoreCase), $"redaction removes '{secret}': {redacted}");
        Check(redacted.Contains("<connection>") && redacted.Contains("<host>") && redacted.Contains("<user>") &&
              redacted.Contains("<user folder>") && redacted.Contains("<computer>"), $"redaction names what it removed: {redacted}");
        Check(redacted.Contains("Payroll Ledgers stay."), $"a longer word is not a match: {redacted}");

        // B13: a connection's RD Gateway is a host name too, with or without its port, from a profile or an open session.
        var behind = new ConnectionProfile { Name = "Behind gateway", Host = "inner.example.test",
            Gateway = new ProfileGateway { Host = "gw.example.test", Port = 8443 } };
        var opened = behind.Copy();
        opened.Gateway = new ProfileGateway { Host = "gw2.example.test" };
        var session = SessionIdentity.Capture(opened);
        foreach (var gatewayRedactor in new[] { DiagnosticRedactor.ForWorkspace([behind], [session]), DiagnosticRedactor.Empty.Including([behind], [session]) })
        {
            var gatewayText = gatewayRedactor.Redact("Through gw.example.test:8443, then gw.example.test and gw2.example.test.");
            Check(gatewayText == "Through <host>, then <host> and <host>.", $"redaction removes gateway names: {gatewayText}");
        }

        // Placeholders are never rescanned, and a value shorter than two characters is never a pattern.
        var tricky = new DiagnosticRedactor([("host", "<connection>"), ("x", "<user>"), ("server", "<host>"), ("server.contoso", "<host>")]);
        var trickyResult = tricky.Redact("host on server.contoso then x");
        Check(trickyResult == "<connection> on <host> then x", $"one pass, longest first, no rescans: {trickyResult}");

        // Exceptions keep type, HRESULT and RDCM's frames; the message and source paths are dropped.
        Exception thrown;
        try { ThrowSynthetic(); throw new UnreachableException(); }
        catch (InvalidOperationException exception) { thrown = exception; }
        var described = DiagnosticLog.DescribeException(thrown, redactor);
        Check(described.Contains("System.InvalidOperationException (0x80131509)") && described.Contains("System.IO.IOException") &&
              described.Contains(nameof(ThrowSynthetic)), $"the exception keeps its types and frames: {described}");
        Check(!described.Contains("secret-detail") && !described.Contains(SyntheticHost) && !described.Contains(".cs:"),
            $"the exception message and source locations are omitted: {described}");
    }

    private static void ThrowSynthetic()
    {
        try { throw new IOException($"secret-detail {SyntheticHost}"); }
        catch (IOException inner) { throw new InvalidOperationException($"secret-detail {SyntheticUser}", inner); }
    }

    public static void LogFile()
    {
        // Off by default, and a default preferences file keeps exactly the 1.5.3 shape.
        Check(!new AppSettings().DiagnosticLogEnabled, "the diagnostic log is off by default");
        Check(!JsonSerializer.Serialize(new AppSettings()).Contains("DiagnosticLog"), "a default preferences file doesn't mention the log");
        Check(JsonSerializer.Serialize(new AppSettings { DiagnosticLogEnabled = true }).Contains("\"DiagnosticLogEnabled\":true"),
            "turning it on adds one optional member");
        var folder = Directory.CreateTempSubdirectory("rdcm-s20-log-");
        try
        {
            var defaultCap = new DiagnosticLog(Path.Combine(folder.FullName, "Default")).MaxFileBytes;
            Check(defaultCap > 0 && defaultCap <= 1024 * 1024, $"the default file cap is at most 1 MiB: {defaultCap}");

            var legacyPath = Path.Combine(folder.FullName, "settings.json");
            File.WriteAllText(legacyPath, """{"Appearance":"Dark","SidebarWidth":300,"CompactConnectionList":true}""");
            var legacy = new AppSettingsStore(legacyPath);
            Check(!legacy.Load().DiagnosticLogEnabled && legacy.UnrecognisedField is null,
                "1.5.3 preferences load with the log off and nothing unrecognised");

            var log = new DiagnosticLog(Path.Combine(folder.FullName, "Logs"), maxFileBytes: 4096);
            Check(!Directory.Exists(log.Folder), "nothing is created before the first entry");
            for (var index = 0; index < 400; index++) log.Write("Information", $"Synthetic entry {index:D3}", null);
            log.Write("Error", new string('x', 20_000), null);
            log.Write("Information", "Synthetic final entry", null);
            var files = Directory.GetFiles(log.Folder);
            Check(files.Length == 2 && File.Exists(log.FilePath) && File.Exists(log.PreviousFilePath),
                $"one current and one previous file: {string.Join(", ", files.Select(Path.GetFileName))}");
            Check(new FileInfo(log.FilePath).Length <= 4096 && new FileInfo(log.PreviousFilePath).Length <= 4096,
                "each file stays within its cap, including after an oversized entry");
            Check((File.ReadAllText(log.PreviousFilePath) + File.ReadAllText(log.FilePath)).Contains("(entry shortened)"),
                "an oversized entry is shortened, not dropped");
            Check(File.ReadAllText(log.FilePath).TrimEnd().EndsWith("Synthetic final entry", StringComparison.Ordinal),
                "the newest entry is last in the current file");
            Check(!log.LastWriteFailed, "ordinary writes succeed");

            // A folder that can't be created never throws into the caller.
            var blocked = Path.Combine(folder.FullName, "blocked");
            File.WriteAllText(blocked, "synthetic file in place of a folder");
            var unwritable = new DiagnosticLog(blocked);
            unwritable.Write("Error", "Synthetic entry", new InvalidOperationException("synthetic"));
            Check(unwritable.LastWriteFailed, "a write failure is recorded, not thrown");
        }
        finally { folder.Delete(recursive: true); }
    }

    /// <summary>
    /// E3: an error that Windows Forms catches (in the window procedure or callback of a Windows Forms window RDCM hosts)
    /// gets E3's message and exit, not Windows Forms' own error dialog with the exception text. A placeholder stands in
    /// for that dialog: Windows Forms keeps one handler per thread, so the placeholder runs only if E3's isn't attached.
    /// </summary>
    public static void FatalHandlerWindowsForms()
    {
        var shown = new List<string>();
        var exits = new List<int>();
        var reachedWindowsForms = 0;
        System.Threading.ThreadExceptionEventHandler dialog = (_, _) => reachedWindowsForms++;
        System.Windows.Forms.Application.ThreadException += dialog;
        var subscription = new FatalErrorHandler((_, _, details) => shown.Add(details), exits.Add).Attach(Dispatcher.CurrentDispatcher);
        try
        {
            System.Windows.Forms.Application.OnThreadException(new InvalidOperationException($"synthetic failure at {SyntheticHost}"));
            Check(reachedWindowsForms == 0 && shown.Count == 1 && exits.SequenceEqual([FatalErrorHandler.ExitCode]) &&
                  shown[0].Contains("System.InvalidOperationException") && !shown[0].Contains(SyntheticHost),
                $"a Windows Forms error gets E3's message and one exit: {reachedWindowsForms} reached Windows Forms' own handling, " +
                $"{shown.Count} message(s), exits [{string.Join(", ", exits)}]");
        }
        finally
        {
            subscription.Dispose();
            System.Windows.Forms.Application.ThreadException -= dialog;
        }
    }

    public static void FatalHandler()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-s20-fatal-");
        var log = new DiagnosticLog(Path.Combine(folder.FullName, "Logs"))
        {
            Redactor = DiagnosticRedactor.ForWorkspace(
                [new ConnectionProfile { Name = SyntheticName, Host = SyntheticHost, Username = SyntheticUser }], [])
        };
        var shown = new List<(string Title, string Message, string Details)>();
        var exits = new List<int>();
        var handler = new FatalErrorHandler((title, message, details) => shown.Add((title, message, details)), exits.Add);
        var dispatcher = Dispatcher.CurrentDispatcher;
        AppLog.Attach(log);
        var subscription = handler.Attach(dispatcher);
        try
        {
            dispatcher.BeginInvoke(new Action(() => throw new InvalidOperationException($"synthetic failure at {SyntheticHost} for {SyntheticUser}")));
            dispatcher.BeginInvoke(new Action(() => throw new IOException("synthetic second failure while closing")));
            dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });

            Check(shown.Count == 1 && exits.SequenceEqual([FatalErrorHandler.ExitCode]),
                $"one message and one clean exit for the first unhandled error: {shown.Count} message(s), exits [{string.Join(", ", exits)}]");
            var (title, message, details) = shown[0];
            Check(title == FatalErrorHandler.Title && message == FatalErrorHandler.Message &&
                  details.Contains("System.InvalidOperationException") && details.Contains(log.FilePath),
                $"the message explains, names the error type and points to the log: {title} | {details}");
            var everything = $"{title}{message}{details}";
            Check(!everything.Contains(SyntheticHost) && !everything.Contains("synthetic failure"), "the message never repeats the exception text");

            var written = File.ReadAllText(log.FilePath);
            Check(written.Contains("Unexpected error (user interface). RDPlex is closing.") && written.Contains("System.InvalidOperationException") &&
                  written.Contains("Another unexpected error") && written.Contains("System.IO.IOException"),
                $"both errors are logged with their types: {written}");
            Check(!written.Contains(SyntheticHost) && !written.Contains("avery.synthetic") && !written.Contains("synthetic failure") &&
                  !written.Contains("synthetic second failure"), $"the fatal log entries are redacted: {written}");

            // Without the opt-in, the message says how to record details next time instead of naming a file.
            AppLog.Detach(log);
            Check(AppLog.ActiveDiagnosticLog is null, "detaching turns the file sink off");
            var off = FatalErrorHandler.Details(new InvalidOperationException("synthetic"), AppLog.ActiveDiagnosticLog?.FilePath);
            Check(off.Contains("Settings") && !off.Contains(folder.FullName), $"with the log off the message points to Settings: {off}");
        }
        finally
        {
            subscription.Dispose();
            AppLog.Detach(log);
            folder.Delete(recursive: true);
        }
    }

    public static void SettingsAndWindow()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-s20-settings-");
        var settingsPath = Path.Combine(folder.FullName, "settings.json");
        var logs = Path.Combine(folder.FullName, "Logs");
        MainWindow? owner = null;
        try
        {
            var store = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
            store.Save([new ConnectionProfile { Name = SyntheticName, Host = SyntheticHost, Username = SyntheticUser, Group = "Synthetic" }]);
            new AppSettingsStore(settingsPath).Save(new AppSettings { Appearance = "Light" });
            owner = Open(store, settingsPath);
            AppLog.Error($"Synthetic check entry for {SyntheticHost}.", new InvalidOperationException("synthetic"));
            Check(AppLog.ActiveDiagnosticLog is null && !Directory.Exists(logs), "with the default preferences nothing is written");
            Check(!File.ReadAllText(settingsPath).Contains("DiagnosticLog"), "the default preferences file keeps the 1.5.3 shape");

            var opened = new List<string>();
            owner.OpenFolder = opened.Add;
            var window = owner;
            Modal(owner, () => ClickSettings(window), dialog =>
            {
                var pages = (ListBox)dialog.FindName("PageList");
                pages.SelectedIndex = 2;
                Idle(dialog);
                var box = (CheckBox)dialog.FindName("DiagnosticLogBox");
                var open = (Button)dialog.FindName("OpenDiagnosticsButton");
                Check((string)((PageItem)pages.SelectedItem).Content == "Help and diagnostics" && box.IsVisible && open.IsVisible, "the log and its folder are on the Help and diagnostics page");
                Check(box.IsChecked == false && new CheckBoxAutomationPeer(box).GetName() == "Keep a diagnostic log" &&
                      AutomationProperties.GetHelpText(box).Length > 0 && box.IsTabStop && box.Focusable,
                    "the opt-in is unchecked, named, explained and keyboard reachable");
                Check(new ButtonAutomationPeer(open).GetName() == "Open folder: Diagnostics folder" && open.IsTabStop,
                    "Open folder is named after what it opens, and keyboard reachable");

                box.IsChecked = true;
                Idle(dialog);
                Check(AppLog.ActiveDiagnosticLog?.Folder == logs, "checking the box turns the log on at once");
                Check(new AppSettingsStore(settingsPath).Load().DiagnosticLogEnabled, "the choice is saved immediately");
                AppLog.Warning($"Synthetic warning naming {SyntheticName} at {SyntheticHost} as {SyntheticUser}.");

                ((IInvokeProvider)new ButtonAutomationPeer(open).GetPattern(PatternInterface.Invoke)!).Invoke();
                Idle(dialog);
                Check(opened.SequenceEqual([logs]) && Directory.Exists(logs), $"the button opens the log folder: {string.Join(", ", opened)}");
            });
            var logFile = Path.Combine(logs, "rdcm-diagnostics.log");
            var written = File.ReadAllText(logFile);
            Check(written.Contains("Synthetic warning naming <connection> at <host> as <user>."), $"window entries are redacted: {written}");
            Check(!written.Contains(SyntheticHost) && !written.Contains(SyntheticName) && !written.Contains("avery.synthetic"),
                "no synthetic identity reaches the file");

            owner.Close();
            owner = null;
            Check(AppLog.ActiveDiagnosticLog is null, "closing the window releases the log");
            Check(new AppSettingsStore(settingsPath).Load().DiagnosticLogEnabled, "the opt-in survives exit");

            owner = Open(store, settingsPath);
            Check(AppLog.ActiveDiagnosticLog?.Folder == logs, "a saved opt-in turns the log on at startup");
            window = owner;
            Modal(owner, () => ClickSettings(window), dialog =>
            {
                var box = (CheckBox)dialog.FindName("DiagnosticLogBox");
                Check(box.IsChecked == true, "Settings shows the saved opt-in");
                box.IsChecked = false;
                Idle(dialog);
            });
            var length = new FileInfo(logFile).Length;
            AppLog.Error("Synthetic entry after turning the log off.");
            Check(AppLog.ActiveDiagnosticLog is null && new FileInfo(logFile).Length == length, "turning it off stops writing");
            Check(!new AppSettingsStore(settingsPath).Load().DiagnosticLogEnabled, "turning it off is saved");
        }
        finally
        {
            owner?.Close();
            ThemeManager.Apply("System");
            folder.Delete(recursive: true);
        }
    }

    public static void FatalDispatchTimeout()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-s20-fatal-timeout-");
        var log = new DiagnosticLog(Path.Combine(folder.FullName, "Logs"));
        var shown = new List<string>();
        var handler = new FatalErrorHandler((_, _, details) => { lock (shown) shown.Add(details); }, _ => throw new InvalidOperationException("background errors never exit"));
        // A UI thread that owns a dispatcher but doesn't pump it until released: the closing message can't be delivered in
        // time. Once released it pumps its queue, so an operation that wasn't aborted would run then.
        using var ready = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Dispatcher? blocked = null;
        var uiThread = new Thread(() =>
        {
            blocked = Dispatcher.CurrentDispatcher;
            ready.Set();
            release.Wait();
            Dispatcher.Run();
        }) { IsBackground = true };
        uiThread.SetApartmentState(ApartmentState.STA);
        uiThread.Start();
        ready.Wait();
        AppLog.Attach(log);
        try
        {
            var clock = Stopwatch.StartNew();
            handler.HandleOtherThread(blocked!, new InvalidOperationException($"synthetic background failure at {SyntheticHost}"), TimeSpan.FromMilliseconds(200));
            clock.Stop();
            Check(clock.ElapsedMilliseconds < 5000, $"a blocked UI thread doesn't hold the fatal path beyond its wait: {clock.ElapsedMilliseconds} ms");
            Check(handler.HasHandled, "the background error is handled");
            var written = File.ReadAllText(log.FilePath);
            Check(written.Contains("System.InvalidOperationException"), $"the original fatal error keeps its type: {written}");
            var original = written.IndexOf("Unexpected error (background thread). RDPlex is closing.", StringComparison.Ordinal);
            var timeout = written.IndexOf("didn't show the closing message", StringComparison.Ordinal);
            Check(original >= 0 && timeout >= 0 && original < timeout,
                $"the original error is logged without UI access, before the timeout entry: original at {original}, timeout at {timeout}: {written}");
            Check(!written.Contains(SyntheticHost) && !written.Contains("synthetic background failure"), $"the entries stay redacted: {written}");

            // The UI thread recovers and pumps its queue. A later callback at a lower priority than the closing message runs
            // only after every queued Send operation, so once it has run the abandoned message has had every chance to appear.
            release.Set();
            var processed = false;
            blocked!.Invoke(() => processed = true, DispatcherPriority.Background, CancellationToken.None, TimeSpan.FromSeconds(5));
            Check(processed, "the recovered UI thread processes its queue");
            lock (shown) Check(shown.Count == 0, $"the timed-out message is never shown, even after the queue is processed: {shown.Count}");
        }
        finally
        {
            release.Set();
            // Non-blocking, so a failed check can't wait on a thread that isn't pumping yet.
            blocked?.BeginInvokeShutdown(DispatcherPriority.Send);
            uiThread.Join(5000);
            AppLog.Detach(log);
            folder.Delete(recursive: true);
        }
    }

    public static void FatalLogWriteFailure()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-s20-fatal-write-");
        // A file in place of the Logs folder, so every write fails.
        var blockedPath = Path.Combine(folder.FullName, "Logs");
        File.WriteAllText(blockedPath, "synthetic file in place of a folder");
        var log = new DiagnosticLog(blockedPath);
        var shown = new List<string>();
        var exits = new List<int>();
        var handler = new FatalErrorHandler((_, _, details) => shown.Add(details), exits.Add);
        AppLog.Attach(log);
        try
        {
            Check(handler.Handle(new InvalidOperationException("synthetic"), "check"), "the first error is handled");
            Check(log.LastWriteFailed, "the log write failed");
            Check(shown.Count == 1 && exits.SequenceEqual([FatalErrorHandler.ExitCode]), "one message and one exit");
            Check(!shown[0].Contains("were added") && !shown[0].Contains(log.FilePath) && shown[0].Contains("couldn't"),
                $"the message doesn't claim details were saved: {shown[0]}");
            var saved = FatalErrorHandler.Details(new InvalidOperationException("synthetic"), log.FilePath, logWriteFailed: false);
            Check(saved.Contains("Details were added") && saved.Contains(log.FilePath), $"a successful write still names the file: {saved}");
        }
        finally
        {
            AppLog.Detach(log);
            folder.Delete(recursive: true);
        }
    }

    public static void IdentityChangesProtectedAtOnce()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-s20-identity-");
        var settingsPath = Path.Combine(folder.FullName, "settings.json");
        MainWindow? owner = null;
        WorkspaceTab? tab = null;
        try
        {
            var store = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
            store.Save([new ConnectionProfile { Name = SyntheticName, Host = SyntheticHost, Username = SyntheticUser, Group = "Synthetic" }]);
            new AppSettingsStore(settingsPath).Save(new AppSettings { DiagnosticLogEnabled = true });
            owner = Open(store, settingsPath);
            var log = AppLog.ActiveDiagnosticLog;
            Check(log is not null, "the saved opt-in turns the log on");

            // Every step logs straight after the change; nothing here lets the dispatcher reach Background priority.
            var added = new ConnectionProfile { Name = "Treasury Vault", Host = "treasury-07.fabrikam.example", Username = @"FABRIKAM\quinn.synthetic", Group = "Synthetic" };
            owner.Profiles.Add(added);
            AppLog.Warning("Added Treasury Vault at treasury-07.fabrikam.example as FABRIKAM\\quinn.synthetic.");

            owner.ApplyProfileValues(new ConnectionProfile
            {
                Name = "Ledger Annex", Host = "annex-02.fabrikam.example", Username = "rowan.synthetic", Group = "Synthetic"
            }, added);
            AppLog.Warning("Renamed to Ledger Annex at annex-02.fabrikam.example as rowan.synthetic.");

            tab = new WorkspaceTab(SessionIdentity.ForQuickConnect(new QuickConnectEndpoint("198.51.100.23", 3389, "sagewyn.synthetic@fabrikam.example")), null!);
            owner.Tabs.Add(tab);
            AppLog.Warning("Quick Connect to 198.51.100.23 as sagewyn.synthetic@fabrikam.example.");

            tab.UpdateIdentity(SessionIdentity.ForQuickConnect(new QuickConnectEndpoint("203.0.113.77", 3389, "tobin@fabrikam.example")));
            AppLog.Warning("Session now 203.0.113.77 as tobin@fabrikam.example.");

            var written = File.ReadAllText(log!.FilePath);
            foreach (var secret in new[] { "Treasury Vault", "treasury-07", "quinn.synthetic", "FABRIKAM", "Ledger Annex", "annex-02", "rowan.synthetic",
                                           "198.51.100.23", "sagewyn", "203.0.113.77", "tobin", "fabrikam.example" })
                Check(!written.Contains(secret, StringComparison.OrdinalIgnoreCase), $"'{secret}' is redacted in the very next entry: {written}");
            Check(written.Contains("Renamed to <connection> at <host> as <user>."), $"entries keep their wording around placeholders: {written}");
        }
        finally
        {
            if (tab is not null) owner?.Tabs.Remove(tab);
            owner?.Close();
            ThemeManager.Apply("System");
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// A bulk edit protects its new values with one redactor rebuild before anything is written, not one per edited
    /// profile, and the very next entry is still redacted.
    /// </summary>
    public static void BulkEditProtectedOnce()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-s20-bulk-");
        var settingsPath = Path.Combine(folder.FullName, "settings.json");
        MainWindow? owner = null;
        try
        {
            const int count = 300;
            var store = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
            store.Save(Enumerable.Range(0, count).Select(index => new ConnectionProfile
            {
                Name = $"Synthetic bulk {index:D3}", Host = $"bulk-{index}.example.invalid", Group = "Synthetic", Username = $"bulk{index}.synthetic"
            }).ToArray());
            new AppSettingsStore(settingsPath).Save(new AppSettings { DiagnosticLogEnabled = true });
            // The window must use this store: a reviewed plan is bound to the store that previewed it.
            owner = new MainWindow(store, new AppSettingsStore(settingsPath)) { ShowActivated = false, ShowInTaskbar = false };
            owner.Show();
            Idle(owner);
            var log = AppLog.ActiveDiagnosticLog;
            Check(log is not null, "the saved opt-in turns the log on");

            const string NewUser = @"MERIDIAN\harlow.synthetic";
            var plan = store.PreviewBulkEdit(owner.Profiles, owner.Profiles.Select(profile => profile.Id).ToArray(), new() { Username = NewUser });
            Check(plan.CanApply && plan.ChangedIds.Count() == count, "the synthetic bulk edit changes every profile");
            var before = log!.RedactorReplacements;
            typeof(MainWindow).GetMethod("ApplyBulkChange", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(owner, [plan]);
            // Logged straight after the change; nothing here lets the dispatcher run first.
            AppLog.Warning($"Bulk edit set {NewUser} on Synthetic bulk 042 at bulk-42.example.invalid.");
            var synchronous = log.RedactorReplacements - before;
            Idle(owner);
            var total = log.RedactorReplacements - before;

            Check(owner.Profiles.All(profile => profile.Username == NewUser), "every profile takes the new user name");
            Check(synchronous >= 1, $"the new values are protected before the next entry: {synchronous} rebuild(s)");
            Check(total <= 2, $"a {count}-profile bulk edit rebuilds the redactor a bounded number of times, not once per profile: {total}");
            var written = File.ReadAllText(log.FilePath);
            foreach (var secret in new[] { "MERIDIAN", "harlow.synthetic", "Synthetic bulk 042", "bulk-42.example.invalid" })
                Check(!written.Contains(secret, StringComparison.OrdinalIgnoreCase), $"'{secret}' is redacted in the very next entry: {written}");
            Check(written.Contains("Bulk edit set <user> on <connection> at <host>."), $"the entry keeps its wording around placeholders: {written}");
        }
        finally
        {
            owner?.Close();
            ThemeManager.Apply("System");
            folder.Delete(recursive: true);
        }
    }

    public static void StartupTiming()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-s20-timing-");
        try
        {
            const int count = 5000;
            var store = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
            store.Save(Enumerable.Range(0, count).Select(index => new ConnectionProfile
            {
                Name = $"Synthetic {index:D5}", Host = $"synthetic-{index}.example.invalid", Group = $"Group {index % 32:D2}",
                Username = index % 3 == 0 ? $"user{index}" : "", Tags = index % 2 == 0 ? ["Synthetic", $"Rack {index % 40:D2}"] : null
            }).ToArray());
            var settingsPath = Path.Combine(folder.FullName, "settings.json");
            var times = new double[3];
            for (var run = 0; run < times.Length; run++)
            {
                MainWindow? window = null;
                var painted = false;
                var clock = Stopwatch.StartNew();
                try
                {
                    window = new MainWindow(new ProfileStore(store.FilePath), new AppSettingsStore(settingsPath)) { ShowActivated = false, ShowInTaskbar = false };
                    window.ContentRendered += (_, _) => painted = true;
                    window.Show();
                    while (!painted && clock.ElapsedMilliseconds < 20_000) window.Dispatcher.Invoke(DispatcherPriority.Background, () => { });
                    times[run] = clock.Elapsed.TotalMilliseconds;
                    var list = (ListBox)window.FindName("ConnectionsList");
                    var rows = CountRows(list);
                    Check(painted && list.Items.Count == count && rows > 0 && rows < count,
                        $"5,000 profiles load and paint a virtualized first page: painted {painted}, {list.Items.Count} items, {rows} rows");
                }
                finally { window?.Close(); }
            }
            Array.Sort(times);
            Console.WriteLine(FormattableString.Invariant(
                $"S20 STARTUP n=5000 median={times[1]:F0} ms runs={times[0]:F0}/{times[1]:F0}/{times[2]:F0} budget={StartupBudgetMs:F0} ms"));
            Check(times[1] < StartupBudgetMs, FormattableString.Invariant(
                $"startup and first list paint with 5,000 profiles take {times[1]:F0} ms, over the {StartupBudgetMs:F0} ms budget"));
        }
        finally { folder.Delete(recursive: true); }
    }

    private static void ClickSettings(MainWindow owner)
    {
        var button = (Button)owner.FindName("SettingsButton");
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
    }

    private static int CountRows(DependencyObject root)
    {
        var count = root is ListBoxItem ? 1 : 0;
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); index++)
            count += CountRows(System.Windows.Media.VisualTreeHelper.GetChild(root, index));
        return count;
    }

    private static MainWindow Open(ProfileStore store, string settingsPath)
    {
        var window = new MainWindow(new ProfileStore(store.FilePath), new AppSettingsStore(settingsPath)) { ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        Idle(window);
        return window;
    }

    private static void Modal(MainWindow owner, Action open, Action<SettingsDialog> interact)
    {
        Exception? failure = null;
        var seen = false;
        owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var dialog = owner.OwnedWindows.OfType<SettingsDialog>().SingleOrDefault();
            try
            {
                if (dialog is null) throw new InvalidOperationException("Settings didn't open.");
                seen = true;
                Idle(dialog);
                interact(dialog);
            }
            catch (Exception exception) { failure = exception; }
            finally { if (dialog is { IsVisible: true }) dialog.Close(); }
        });
        open();
        Idle(owner);
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        Check(seen, "Settings opened");
    }

    private static void Idle(FrameworkElement window) => window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);

    private static void Check(bool okay, string scenario)
    {
        if (!okay) throw new InvalidOperationException($"S20 check failed: {scenario}");
    }
}
