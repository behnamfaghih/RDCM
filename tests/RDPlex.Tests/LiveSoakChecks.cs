using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using RDCM;

/// <summary>
/// Soak test on the hosted lab only (<c>--soak &lt;folder&gt; &lt;minutes&gt; &lt;tabs per round&gt;</c>,
/// .github/workflows/rdcm-soak.yml), never part of the ordinary suite. On a disposable runner prepared as its own Remote Desktop
/// host (.github/scripts/Initialize-RdcmLiveLab.ps1), it opens a tab to that host, waits for Connected and closes the tab, the
/// given number of times a round, and repeats rounds until the time is up. After each round it lets the closed controls go,
/// collects garbage and samples the process's private bytes, GDI and USER objects, kernel handles and threads. Growth after the
/// warm-up rounds beyond each resource's allowance fails the run. Windows supplies the sign-in; the harness never sees a password.
/// </summary>
internal static class LiveSoakChecks
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(30);
    // As the live lab does: Connected is raised before sign-in finishes and the desktop is drawn.
    private static readonly TimeSpan SettleAfterConnect = TimeSpan.FromSeconds(3);
    private const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;
    private const int MaxFailuresInARow = 5;
    private const int MaxFailureScreenshots = 5;

    /// <summary>Rounds that open the first tabs, load the Remote Desktop control and fill caches; never judged.</summary>
    internal const int WarmUpRounds = 2;

    /// <summary>
    /// Rounds after the warm-up needed before growth can be judged: the first two and the last two never overlap and are at
    /// least three rounds apart.
    /// </summary>
    internal const int MeasuredRoundsNeeded = 5;

    internal sealed record Sample(int Round, double Seconds, int Tabs, long PrivateBytes, long ManagedBytes, int GdiObjects,
        int UserObjects, int Handles, int Threads, int TabsKept);

    /// <param name="PerClosedTab">Added to <paramref name="Allowed"/> for each tab closed between the two compared rounds.</param>
    internal sealed record Allowance(string Resource, Func<Sample, long> Read, long Allowed, string Unit, double PerClosedTab = 0);

    /// <summary>
    /// How much each resource may rise between the start and the end of the measured rounds. Small next to what one leaked
    /// object per tab adds over a run (at least three rounds of tabs between the compared rounds), large next to the noise of
    /// a healthy run. "Closed tabs kept" counts closed tabs whose session is still in memory: RDPlex's own objects.
    /// Handles also allow 3 for each closed tab: the Remote Desktop control keeps about 3 (a named event and two semaphores)
    /// for every connection it made, even after a clean disconnect and after RDPlex released it (2.5.0 known issues). The
    /// hosted soaks measured 59 a round of 20 tabs; one more leaked handle a closed tab still fails from three rounds of
    /// tabs between the compared rounds (19 a round over a base of 50).
    /// </summary>
    internal static readonly Allowance[] Allowances =
    [
        new("private bytes", sample => sample.PrivateBytes, 96L * 1024 * 1024, "bytes"),
        new("GDI objects", sample => sample.GdiObjects, 40, "objects"),
        new("USER objects", sample => sample.UserObjects, 40, "objects"),
        new("handles", sample => sample.Handles, 50, "handles", PerClosedTab: 3),
        new("threads", sample => sample.Threads, 8, "threads"),
        new("closed tabs kept", sample => sample.TabsKept, 2, "tabs"),
    ];

    public static void RunAll(Action<string, Action> run)
    {
        run("soak: growth after the warm-up fails each sampled resource, while noise, a warm-up rise and too few rounds are handled",
            GrowthRule);
    }

    /// <summary>
    /// The soak run of 21 December 2026 found every closed tab kept, with its session, view and native control: the window
    /// kept the disposed host as a keyboard input sink, and the native control kept its event sink, which led back to the
    /// session. A tab that fails at once is enough to show both.
    /// </summary>
    internal static void ClosedTabsReleased()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-tab-release-");
        MainWindow? window = null;
        try
        {
            var store = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
            store.Save([new ConnectionProfile { Name = "Fictional refusal", Host = "127.0.0.1", Port = 1, Group = "Checks" }]);
            window = new MainWindow(store, new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")))
            {
                Width = 900, Height = 600, ShowActivated = false, ShowInTaskbar = false
            };
            window.Show();
            LiveLabChecks.Pump(TimeSpan.FromMilliseconds(500));
            var open = typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!;
            var close = typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!;
            var earlier = new List<WeakReference>();
            for (var index = 0; index < 3; index++)
            {
                var references = OpenUntilEnded(window, open);
                close.Invoke(window, [window.Tabs.Single(), false]);
                Require(LiveLabChecks.PumpUntil(() => window.Tabs.Count == 0, CloseTimeout), "the tab closes");
                // The window may still refer to the tab closed last (its focus memory, for one); never to earlier ones.
                if (index < 2) earlier.AddRange(references);
            }
            var kept = KeptAfterCollecting(earlier);
            Require(kept.Count == 0, $"closed tabs still in memory: {string.Join(", ", kept)}");
        }
        finally
        {
            window?.Close();
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// The soak runs of 21 December 2026 found that a control released with keyboard focus in it kept its session's memory
    /// (about 100 MB a closed tab), even after it had disconnected, and kept nothing once focus had left it. A session ended
    /// before it starts never connects, so no computer is contacted.
    /// </summary>
    internal static void ClosedTabFocusLeavesControl()
    {
        var session = new EmbeddedRdpControl(SessionIdentity.Capture(
            new ConnectionProfile { Name = "Fictional focus", Host = "127.0.0.1", Port = 1, Group = "Checks" }));
        session.DisconnectSession();
        var host = new SessionHost { Child = session };
        var window = new Window { Width = 640, Height = 480, Content = host, ShowInTaskbar = false };
        try
        {
            window.Show();
            window.Activate();
            LiveLabChecks.Pump(TimeSpan.FromMilliseconds(500));
            session.EnsureHandle();
            Require(LiveLabChecks.PumpUntil(() => session.FocusRemoteDesktop() && IsWithin(session.Handle, GetFocus()), TimeSpan.FromSeconds(10)),
                "the remote desktop takes keyboard focus");
            var root = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            var native = session.Controls.OfType<System.Windows.Forms.AxHost>().Single();
            var nativeHandle = native.Handle;
            var generation = session.ControlGeneration;
            var generationWhenFocusLeft = 0;
            var focusWhenLeft = IntPtr.Zero;
            // The first time focus leaves the control counts: RDCM's window can hand it back before the control is released.
            native.LostFocus += (_, _) =>
            {
                if (focusWhenLeft == IntPtr.Zero)
                {
                    (generationWhenFocusLeft, focusWhenLeft) = (session.ControlGeneration, GetFocus());
                }
            };
            Require(session.Snapshot.State == RdpSessionState.Disconnected, $"the session never connects ({session.Snapshot.State})");
            session.Dispose();
            Require(generation > 0 && generationWhenFocusLeft == generation,
                $"keyboard focus leaves the control before it is released (generation {generationWhenFocusLeft} of {generation})");
            Require(IsWithin(root, focusWhenLeft) && !IsWithin(nativeHandle, focusWhenLeft),
                $"keyboard focus goes to RDPlex's window (0x{focusWhenLeft:X})");
        }
        finally
        {
            host.Dispose();
            window.Close();
        }
    }

    private static bool IsWithin(IntPtr parent, IntPtr window) => window != IntPtr.Zero && (window == parent || IsChild(parent, window));

    [DllImport("user32.dll")]
    private static extern IntPtr GetFocus();

    [DllImport("user32.dll")]
    private static extern bool IsChild(IntPtr parent, IntPtr window);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] OpenUntilEnded(MainWindow window, MethodInfo open)
    {
        open.Invoke(window, [window.Profiles.Single()]);
        var tab = window.Tabs.Single();
        Require(LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Failed or RdpSessionState.Disconnected,
            TimeSpan.FromSeconds(30)), $"a refused connection ends (state {tab.Session.Snapshot.State})");
        return [new(tab), new(tab.Session), new(tab.View), new(tab.Host)];
    }

    /// <summary>Lets closed controls go (they release on later messages and finalizers), then lists what is still alive.</summary>
    private static List<string> KeptAfterCollecting(IReadOnlyList<WeakReference> closed)
    {
        for (var attempt = 0; attempt < 10 && closed.Any(reference => reference.IsAlive); attempt++)
        {
            LiveLabChecks.Pump(TimeSpan.FromMilliseconds(300));
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        return closed.Where(reference => reference.IsAlive).Select(reference => reference.Target?.GetType().Name ?? "?").ToList();
    }

    private static void GrowthRule()
    {
        static Sample At(int round, long privateBytes = 200_000_000, int gdi = 300, int user = 200, int handles = 1500, int threads = 40,
            int kept = 0) =>
            new(round, round * 160.0, round * 20, privateBytes, 50_000_000, gdi, user, handles, threads, kept);

        var healthy = new List<Sample>
        {
            At(0, privateBytes: 120_000_000, gdi: 90, user: 70, handles: 900, threads: 25), At(1, gdi: 280), At(2, gdi: 300),
            At(3, gdi: 310, handles: 1530), At(4, gdi: 295, threads: 43, kept: 2), At(5, gdi: 305, privateBytes: 230_000_000),
            At(6, gdi: 300, kept: 1), At(7, gdi: 298)
        };
        Require(Growth(healthy).Count == 0, $"a rise during the warm-up and noise afterwards pass: {string.Join("; ", Growth(healthy))}");

        // The shortest run judged: two warm-up rounds, then exactly MeasuredRoundsNeeded rounds.
        var rounds = Enumerable.Range(0, WarmUpRounds + MeasuredRoundsNeeded + 1).ToList();
        (string Resource, List<Sample> Samples)[] leaks =
        [
            ("private bytes", rounds.Select(round => At(round, privateBytes: 200_000_000 + 40_000_000L * round)).ToList()),
            ("GDI objects", rounds.Select(round => At(round, gdi: 300 + 20 * round)).ToList()),
            ("USER objects", rounds.Select(round => At(round, user: 200 + 20 * round)).ToList()),
            ("handles", rounds.Select(round => At(round, handles: 1500 + 150 * round)).ToList()),
            ("threads", rounds.Select(round => At(round, threads: 40 + 3 * round)).ToList()),
            ("closed tabs kept", rounds.Select(round => At(round, kept: 20 * round)).ToList()),
        ];
        foreach (var (resource, samples) in leaks)
        {
            var problems = Growth(samples);
            Require(problems.Count == 1 && problems[0].StartsWith(resource + " grew", StringComparison.Ordinal),
                $"steady {resource} growth fails on {resource} alone: {string.Join("; ", problems)}");
        }

        // The hosted soaks of 21 December 2026 (runs 50731071773 and 50736577382) closed 20 tabs a round and gained 59 handles
        // a round (2.95 a closed tab) inside the Remote Desktop control, while everything else stayed flat, over 11 rounds in
        // 15 minutes. That passes however many rounds fit in the run; one more handle a closed tab doesn't, from the shortest
        // run that can be judged.
        foreach (var roundCount in new[] { rounds.Count, 12, 13, 15 })
        {
            var residual = Enumerable.Range(0, roundCount).Select(round => At(round, handles: 1077 + 59 * round)).ToList();
            Require(Growth(residual).Count == 0, $"the control's 59 handles a round pass over {roundCount} rounds: {string.Join("; ", Growth(residual))}");
            var more = Growth(Enumerable.Range(0, roundCount).Select(round => At(round, handles: 1077 + 79 * round)).ToList());
            Require(more.Count == 1 && more[0].StartsWith("handles grew", StringComparison.Ordinal),
                $"one more handle a closed tab fails over {roundCount} rounds: {string.Join("; ", more)}");
        }

        var tooFew = Growth(rounds.Take(rounds.Count - 1).Select(round => At(round)).ToList());
        Require(tooFew.Count == 1 && tooFew[0].Contains("rounds after the warm-up", StringComparison.Ordinal),
            $"one round fewer than needed isn't enough to judge: {string.Join("; ", tooFew)}");
    }

    /// <summary>
    /// Compares the lowest value of the first two rounds after the warm-up with the lowest of the last two. The lowest value
    /// ignores a round that was sampled before something was released; a leak raises the floor.
    /// </summary>
    internal static List<string> Growth(IReadOnlyList<Sample> samples)
    {
        var measured = samples.Where(sample => sample.Round > WarmUpRounds).OrderBy(sample => sample.Round).ToList();
        if (measured.Count < MeasuredRoundsNeeded)
        {
            return [$"only {measured.Count} rounds after the warm-up; {MeasuredRoundsNeeded} are needed to judge growth"];
        }
        var first = measured.Take(2).ToList();
        var last = measured.TakeLast(2).ToList();
        var problems = new List<string>();
        foreach (var allowance in Allowances)
        {
            var start = first.MinBy(allowance.Read)!;
            var end = last.MinBy(allowance.Read)!;
            var growth = allowance.Read(end) - allowance.Read(start);
            var allowed = allowance.Allowed + (long)Math.Round(allowance.PerClosedTab * Math.Max(0, end.Tabs - start.Tabs));
            if (growth > allowed)
            {
                problems.Add($"{allowance.Resource} grew by {Amount(growth, allowance)} from round {start.Round} to round " +
                             $"{end.Round} (allowed {Amount(allowed, allowance)})");
            }
        }
        return problems;
    }

    private static string Amount(long value, Allowance allowance) => allowance.Unit == "bytes"
        ? string.Create(CultureInfo.InvariantCulture, $"{value / (1024.0 * 1024.0):0.0} MB")
        : $"{value} {allowance.Unit}";

    internal static int Run(string outputDirectory, int minutes, int tabsPerRound)
    {
        // Hundreds of connections: only on a disposable GitHub-hosted runner, never against a computer named on this PC.
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
        {
            Console.WriteLine("FAIL soak: runs only on a GitHub-hosted runner prepared by .github/scripts/Initialize-RdcmLiveLab.ps1.");
            return 2;
        }
        var host = Environment.GetEnvironmentVariable("RDCM_LAB_HOST")?.Trim();
        var user = Environment.GetEnvironmentVariable("RDCM_LAB_USER")?.Trim() ?? "";
        if (string.IsNullOrEmpty(host))
        {
            Console.WriteLine("FAIL soak: RDCM_LAB_HOST isn't set (run .github/scripts/Initialize-RdcmLiveLab.ps1 first).");
            return 2;
        }
        Directory.CreateDirectory(outputDirectory);
        using var trace = new TextWriterTraceListener(Path.Combine(outputDirectory, "rdcm-trace.log"));
        Trace.Listeners.Add(trace);
        Trace.AutoFlush = true;
        var samples = new List<Sample>();
        var failures = new List<string>();
        var clock = Stopwatch.StartNew();
        // A modal dialog from the control blocks this thread inside its own loop; the watchdog reports it and ends the run.
        LiveLabChecks.StartWatchdog(outputDirectory);
        try
        {
            SidebarLayoutChecks.RunOnDispatcher(() =>
                Soak(outputDirectory, host, user, TimeSpan.FromMinutes(minutes), tabsPerRound, clock, samples, failures));
        }
        catch (Exception exception)
        {
            var cause = exception is TargetInvocationException { InnerException: { } inner } ? inner : exception;
            failures.Add($"harness {cause.GetType().Name}: {cause.Message}");
        }
        finally
        {
            Trace.Listeners.Remove(trace);
            LiveLabChecks.Enter("writing the summary", TimeSpan.FromSeconds(60));
        }

        var growth = Growth(samples);
        var tabs = samples.Count == 0 ? 0 : samples[^1].Tabs;
        var longEnough = clock.Elapsed >= TimeSpan.FromMinutes(minutes);
        var passed = failures.Count == 0 && growth.Count == 0 && longEnough;
        File.WriteAllText(Path.Combine(outputDirectory, "summary.json"), JsonSerializer.Serialize(new
        {
            passed, minutes, tabsPerRound, tabs, seconds = Math.Round(clock.Elapsed.TotalSeconds), warmUpRounds = WarmUpRounds,
            allowances = Allowances.Select(allowance => new { allowance.Resource, allowance.Allowed, allowance.Unit, allowance.PerClosedTab }),
            growth, failures, samples
        }, new JsonSerializerOptions { WriteIndented = true }));

        Console.WriteLine("round  minutes  tabs  private MB  managed MB  GDI  USER  handles  threads  kept");
        foreach (var sample in samples)
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{sample.Round,5}  {sample.Seconds / 60,7:0.0}  {sample.Tabs,4}  {sample.PrivateBytes / 1048576.0,10:0.0}  " +
                $"{sample.ManagedBytes / 1048576.0,10:0.0}  {sample.GdiObjects,3}  {sample.UserObjects,4}  {sample.Handles,7}  {sample.Threads,7}  {sample.TabsKept,4}"));
        }
        foreach (var failure in failures) Console.WriteLine($"FAIL soak: {failure}");
        foreach (var problem in growth) Console.WriteLine($"FAIL soak: {problem}");
        if (!longEnough) Console.WriteLine($"FAIL soak: ended after {clock.Elapsed.TotalMinutes:0.0} of {minutes} minutes.");
        Console.WriteLine(passed
            ? $"Passed soak: {tabs} tabs opened and closed in {samples.Count - 1} rounds over {clock.Elapsed.TotalMinutes:0.0} minutes, no growth beyond the allowances"
            : "FAILED soak");
        return passed ? 0 : 1;
    }

    private static void Soak(string outputDirectory, string host, string user, TimeSpan duration, int tabsPerRound, Stopwatch clock,
        List<Sample> samples, List<string> failures)
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-soak-");
        MainWindow? window = null;
        try
        {
            var profile = new ConnectionProfile { Name = "Soak lab", Host = host, Port = 3389, Username = user, Group = "Lab" };
            var store = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
            store.Save([profile]);
            window = new MainWindow(store, new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")))
            {
                Width = 1280,
                Height = 800,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            window.Show();
            window.Activate();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
            var open = typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!;
            var close = typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!;
            using var process = Process.GetCurrentProcess();
            // Written as each sample is taken, so a run the watchdog ends still leaves its samples.
            var csv = Path.Combine(outputDirectory, "soak.csv");
            File.WriteAllText(csv, CsvHeader);
            var closed = new List<WeakReference>();
            if (!Record(Measure(process, 0, clock, 0, closed), samples, csv, failures)) return;
            var opened = 0;
            var inARow = 0;
            for (var round = 1; clock.Elapsed < duration || round <= WarmUpRounds + MeasuredRoundsNeeded; round++)
            {
                for (var index = 1; index <= tabsPerRound; index++)
                {
                    var problem = OpenAndClose(window, open, close, round, index, closed,
                        failures.Count < MaxFailureScreenshots ? outputDirectory : null);
                    opened++;
                    if (problem is null)
                    {
                        inARow = 0;
                        continue;
                    }
                    failures.Add($"round {round}, tab {index}: {problem}");
                    if (++inARow >= MaxFailuresInARow)
                    {
                        failures.Add($"stopped after {MaxFailuresInARow} failed tabs in a row");
                        return;
                    }
                }
                if (!Record(Measure(process, round, clock, opened, closed), samples, csv, failures)) return;
            }
        }
        finally
        {
            LiveLabChecks.Enter("closing RDPlex", TimeSpan.FromSeconds(60));
            window?.Close();
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Opens the profile's tab, waits for Connected and a few seconds more for the desktop, and closes the tab without asking,
    /// as a user's close button does. A failure is photographed (into <paramref name="screenshots"/>) before the close.
    /// </summary>
    private static string? OpenAndClose(MainWindow window, MethodInfo open, MethodInfo close, int round, int index,
        List<WeakReference> closed, string? screenshots)
    {
        LiveLabChecks.Enter($"round {round}, tab {index}: opening", TimeSpan.FromSeconds(30));
        open.Invoke(window, [window.Profiles.Single()]);
        var tab = window.Tabs.Single();
        closed.Add(new WeakReference(tab.Session));
        LiveLabChecks.Enter($"round {round}, tab {index}: waiting for Connected", ConnectTimeout + SettleAfterConnect);
        var reached = LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Connected
            or RdpSessionState.Failed or RdpSessionState.Disconnected, ConnectTimeout);
        if (reached && tab.Session.Snapshot.State == RdpSessionState.Connected)
        {
            LiveLabChecks.Pump(SettleAfterConnect);
        }
        var snapshot = tab.Session.Snapshot;
        var problem = snapshot.State == RdpSessionState.Connected ? null
            : reached ? $"ended {snapshot.State} ({snapshot.EndReason}): {LiveLabChecks.Describe(snapshot)}"
            : $"timed out in {snapshot.State}: {LiveLabChecks.Describe(snapshot)}";
        if (problem is not null && screenshots is not null)
        {
            LiveLabChecks.Screenshot(window, screenshots, $"round{round}-tab{index}-failed.png");
        }
        LiveLabChecks.Enter($"round {round}, tab {index}: closing", CloseTimeout);
        close.Invoke(window, [tab, false]);
        if (!LiveLabChecks.PumpUntil(() => window.Tabs.Count == 0, CloseTimeout))
        {
            problem ??= "the tab didn't close";
        }
        LiveLabChecks.Pump(TimeSpan.FromMilliseconds(500));
        return problem;
    }

    /// <summary>Keeps a sample and appends it to the CSV; a GUI count of 0 means Windows didn't answer, so the run stops.</summary>
    private static bool Record(Sample sample, List<Sample> samples, string csv, List<string> failures)
    {
        samples.Add(sample);
        File.AppendAllText(csv, CsvLine(sample));
        if (sample.GdiObjects > 0 && sample.UserObjects > 0) return true;
        failures.Add($"round {sample.Round}: GetGuiResources returned 0, so GDI and USER objects can't be measured");
        return false;
    }

    private static Sample Measure(Process process, int round, Stopwatch clock, int tabs, List<WeakReference> closed)
    {
        LiveLabChecks.Enter($"round {round}: measuring", TimeSpan.FromSeconds(60));
        // Closed controls release their windows on later messages, and one that had just connected waits first; then only
        // what is still referenced should remain.
        LiveLabChecks.PumpUntil(() => SettlingControls.Count == 0, TimeSpan.FromSeconds(15));
        LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
        process.Refresh();
        var self = GetCurrentProcess();
        return new Sample(round, Math.Round(clock.Elapsed.TotalSeconds, 1), tabs, process.PrivateMemorySize64, GC.GetTotalMemory(false),
            (int)GetGuiResources(self, GdiObjects), (int)GetGuiResources(self, UserObjects), process.HandleCount, process.Threads.Count,
            closed.Count(reference => reference.IsAlive));
    }

    private const string CsvHeader = "round,seconds,tabs,private_bytes,managed_bytes,gdi_objects,user_objects,handles,threads,tabs_kept\n";

    private static string CsvLine(Sample sample) => string.Create(CultureInfo.InvariantCulture,
        $"{sample.Round},{sample.Seconds},{sample.Tabs},{sample.PrivateBytes},{sample.ManagedBytes},{sample.GdiObjects},{sample.UserObjects},{sample.Handles},{sample.Threads},{sample.TabsKept}\n");

    private static void Require(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException($"soak check failed: {what}");
    }

    private const uint GdiObjects = 0;
    private const uint UserObjects = 1;

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr process, uint flags);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();
}
