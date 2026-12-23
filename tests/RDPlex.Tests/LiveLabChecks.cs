using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using RDCM;

/// <summary>
/// L1 live RDP lab, opt-in (<c>--live-lab &lt;output folder&gt; &lt;cycles&gt;</c>), never part of the ordinary suite.
/// Connects RDCM's real session path (main window, OpenTab, the Remote Desktop ActiveX control) to the lab host named
/// by RDCM_LAB_HOST, waits for Connected, disconnects from RDCM and waits for the session to end cleanly, the given
/// number of times in a row. The lab host is a disposable GitHub-hosted runner's own Remote Desktop listener
/// (.github/scripts/Initialize-RdcmLiveLab.ps1); Windows supplies the sign-in from Credential Manager, so the harness
/// never reads or sets a password. Writes summary.json, RDCM's trace log and one screenshot of RDCM's window per state.
/// </summary>
internal static class LiveLabChecks
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan DisconnectTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan SettleAfterConnect = TimeSpan.FromSeconds(5);
    private const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;

    /// <summary>What the harness is doing now and until when; the watchdog reports it if that phase overruns.</summary>
    private static volatile Phase _phase = new("starting", DateTime.UtcNow + TimeSpan.FromMinutes(2));

    private sealed record Phase(string Text, DateTime DeadlineUtc);

    internal static void Enter(string text, TimeSpan budget) =>
        _phase = new(text, DateTime.UtcNow + budget + _phaseGrace);

    /// <summary>Added to every phase's budget. Only the watchdog's own check shortens it.</summary>
    private static TimeSpan _phaseGrace = TimeSpan.FromSeconds(30);

    /// <summary>How long Environment.Exit may take before the watchdog ends the process outright.</summary>
    private static TimeSpan _exitFallback = TimeSpan.FromSeconds(420);

    /// <summary>Undo steps for runner changes a scenario made (a stopped service, a redirected folder, a child process).
    /// The watchdog runs them before it ends a stalled run, because Environment.Exit skips every finally block.</summary>
    private static readonly List<Action> StallCleanups = [];

    internal static void OnStall(Action cleanup)
    {
        lock (StallCleanups) StallCleanups.Add(cleanup);
    }

    internal static void RemoveOnStall(Action cleanup)
    {
        lock (StallCleanups) StallCleanups.Remove(cleanup);
    }

    private static void RunStallCleanups()
    {
        Action[] cleanups;
        lock (StallCleanups) cleanups = [.. StallCleanups];
        foreach (var cleanup in cleanups)
        {
            try { cleanup(); }
            catch (Exception exception) { Console.WriteLine($"Live lab: a cleanup after the stall failed: {exception.GetType().Name}"); }
        }
    }

    public static int Run(string outputDirectory, int cycles)
    {
        var host = Environment.GetEnvironmentVariable("RDCM_LAB_HOST");
        var user = Environment.GetEnvironmentVariable("RDCM_LAB_USER") ?? "";
        if (string.IsNullOrWhiteSpace(host))
        {
            Console.WriteLine("FAIL live lab: RDCM_LAB_HOST isn't set (run .github/scripts/Initialize-RdcmLiveLab.ps1 first).");
            return 2;
        }
        Directory.CreateDirectory(outputDirectory);
        using var trace = new TextWriterTraceListener(Path.Combine(outputDirectory, "rdcm-trace.log"));
        Trace.Listeners.Add(trace);
        Trace.AutoFlush = true;
        var results = new List<CycleResult>();
        // A modal dialog from the Remote Desktop control (certificate or sign-in) blocks this thread inside its own
        // message loop, where the harness's timeouts can't run; the watchdog reports what is on screen and ends the run.
        StartWatchdog(outputDirectory);
        try
        {
            SidebarLayoutChecks.RunOnDispatcher(() => RunCycles(outputDirectory, host.Trim(), user.Trim(), cycles, results));
        }
        catch (Exception exception)
        {
            var cause = exception is TargetInvocationException { InnerException: { } inner } ? inner : exception;
            results.Add(new CycleResult(results.Count + 1, false, null, "harness", $"{cause.GetType().Name}: {cause.Message}", null, false, []));
        }
        finally
        {
            Trace.Listeners.Remove(trace);
            Enter("writing the summary", TimeSpan.FromSeconds(60));
        }

        var passed = results.Count == cycles && results.All(result => result.Passed);
        var summary = new { passed, cycles, labHost = host, results };
        File.WriteAllText(Path.Combine(outputDirectory, "summary.json"),
            JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));
        foreach (var result in results)
        {
            Console.WriteLine($"{(result.Passed ? "PASS" : "FAIL")} live lab cycle {result.Cycle}: " +
                              $"connected after {result.SecondsToConnect?.ToString("0.0") ?? "-"} s; {result.Outcome}" +
                              (result.Detail is null ? "" : $" ({result.Detail})"));
        }
        Console.WriteLine(passed ? $"Passed {cycles} live lab cycles" : $"FAILED live lab ({results.Count(r => r.Passed)} of {cycles} cycles passed)");
        return passed ? 0 : 1;
    }

    private static void RunCycles(string outputDirectory, string host, string user, int cycles, List<CycleResult> results)
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-live-lab-");
        try
        {
            var profile = new ConnectionProfile { Name = "Live lab", Host = host, Port = 3389, Username = user, Group = "Lab" };
            var store = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
            store.Save([profile]);
            var window = new MainWindow(store, new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")))
            {
                Width = 1280,
                Height = 800,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            window.Show();
            window.Activate();
            Pump(TimeSpan.FromSeconds(1));
            try
            {
                var open = typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!;
                var close = typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!;
                for (var cycle = 1; cycle <= cycles; cycle++)
                {
                    results.Add(RunCycle(outputDirectory, window, open, close, cycle));
                    if (!results[^1].Passed)
                    {
                        break;
                    }
                }
            }
            finally
            {
                Enter("closing RDPlex", TimeSpan.FromSeconds(60));
                window.Close();
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static CycleResult RunCycle(string outputDirectory, MainWindow window, MethodInfo open, MethodInfo close, int cycle)
    {
        var states = new List<string>();
        Enter($"cycle {cycle}: opening the tab", TimeSpan.FromSeconds(30));
        open.Invoke(window, [window.Profiles.Single()]);
        var tab = window.Tabs.Single();
        tab.Session.SessionChanged += snapshot => states.Add($"{snapshot.State}:{snapshot.EndReason}");
        var clock = Stopwatch.StartNew();
        Enter($"cycle {cycle}: waiting for Connected", ConnectTimeout);

        var reached = PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Connected or RdpSessionState.Failed
                                      or RdpSessionState.Disconnected, ConnectTimeout);
        var snapshot = tab.Session.Snapshot;
        if (!reached || snapshot.State != RdpSessionState.Connected)
        {
            var shot = Screenshot(window, outputDirectory, $"cycle{cycle}-not-connected.png");
            var outcome = reached ? $"ended {snapshot.State} ({snapshot.EndReason})" : $"timed out in {snapshot.State}";
            var detail = Describe(snapshot);
            close.Invoke(window, [tab, false]);
            return new CycleResult(cycle, false, null, outcome, detail, shot, snapshot.NativeDialogOpen, states);
        }

        var secondsToConnect = clock.Elapsed.TotalSeconds;
        Pump(SettleAfterConnect);
        var connectedShot = Screenshot(window, outputDirectory, $"cycle{cycle}-connected.png");
        // A session that dropped during the settle time would end without RDCM's disconnect; that isn't a clean cycle.
        var stillConnected = tab.Session.Snapshot.State == RdpSessionState.Connected;

        Enter($"cycle {cycle}: disconnecting", DisconnectTimeout + SettleAfterConnect);
        tab.Session.DisconnectSession();
        var ended = PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Disconnected or RdpSessionState.Failed,
            DisconnectTimeout);
        snapshot = tab.Session.Snapshot;
        var clean = stillConnected && ended &&
                    snapshot is { State: RdpSessionState.Disconnected, EndReason: RdpEndReason.UserDisconnected };
        Screenshot(window, outputDirectory, $"cycle{cycle}-disconnected.png");
        close.Invoke(window, [tab, false]);
        Pump(TimeSpan.FromSeconds(1));
        var outcome2 = clean ? $"disconnected cleanly ({snapshot.EndReason})" :
            ended ? $"ended {snapshot.State} ({snapshot.EndReason})" : $"disconnect timed out in {snapshot.State}";
        return new CycleResult(cycle, clean && window.Tabs.Count == 0, secondsToConnect, outcome2,
            clean ? null : Describe(snapshot), connectedShot, snapshot.NativeDialogOpen, states);
    }

    internal static string Describe(RdpSessionSnapshot snapshot) =>
        $"message '{snapshot.Message}'" + (snapshot.Detail is null ? "" : $", detail '{snapshot.Detail}'") +
        (snapshot.Failure is null ? "" : $", failure {snapshot.Failure}") +
        (snapshot.NativeDialogOpen ? ", the control's own dialog is open" : "");

    internal static bool PumpUntil(Func<bool> done, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed > timeout)
            {
                return false;
            }
            PumpOnce();
            Thread.Sleep(50);
        }
        return true;
    }

    internal static void Pump(TimeSpan duration) => PumpUntil(() => false, duration);

    private static void PumpOnce()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    internal static void StartWatchdog(string outputDirectory)
    {
        var thread = new Thread(() =>
        {
            Phase phase;
            while (DateTime.UtcNow < (phase = _phase).DeadlineUtc || !ReferenceEquals(phase, _phase))
            {
                Thread.Sleep(1000);
            }
            // Started first: the screenshots, the report, the console and the cleanups below can each wait on the stopped
            // thread too. If the process is still here after the fallback time, it ends at once, without the console.
            new Thread(() =>
            {
                Thread.Sleep(_exitFallback);
                try { File.AppendAllText(Path.Combine(outputDirectory, "stalled.txt"), $" The exit didn't finish within {_exitFallback.TotalSeconds:0} s of the stall, so the process ended at once."); }
                catch (IOException) { }
                CheckWatchdog.Terminate(3, flushConsole: false);
            }) { IsBackground = true, Name = "Live lab exit fallback" }.Start();
            var windows = new List<string>();
            var index = 0;
            foreach (var handle in VisibleProcessWindows())
            {
                var shot = Screenshot(handle, outputDirectory, $"stalled-window{++index}.png");
                // Not GetWindowText: for this process's own window it waits for that window's thread, which may be the one
                // that stopped (21 December 2026). This gives up after half a second.
                windows.Add($"'{CheckWatchdog.Title(handle)}' class {WindowClass(handle)} screenshot {shot ?? "-"}");
            }
            var report = $"Stalled past its deadline while {phase.Text}. Visible windows of this process: " +
                         (windows.Count == 0 ? "none" : string.Join("; ", windows)) +
                         $". Sign-in windows of other processes: {OtherProcessPrompts()}";
            File.WriteAllText(Path.Combine(outputDirectory, "stalled.txt"), report);
            Console.WriteLine($"FAIL live lab: {report}");
            Console.Out.Flush();
            WriteNativeStacks(outputDirectory);
            RunStallCleanups();
            // Environment.Exit runs the exit handlers on this thread, and one of them may wait for the stopped thread too;
            // the fallback started above ends the process if so.
            Environment.Exit(3);
        }) { IsBackground = true, Name = "Live lab watchdog" };
        thread.Start();
    }

    /// <summary>
    /// Hosted lab only: what every thread waits for, native frames included, from the debugger the runner image has. It only
    /// looks (-pv) and Windows' public symbols name the frames; no memory is written to the evidence.
    /// </summary>
    private static void WriteNativeStacks(string outputDirectory)
    {
        var debugger = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Windows Kits\10\Debuggers\x64\cdb.exe");
        if (!LabRemoteWindow.Available || !File.Exists(debugger))
        {
            Console.WriteLine($"NOTE no native stacks: hosted lab {LabRemoteWindow.Available}, debugger {File.Exists(debugger)}");
            return;
        }
        var start = new ProcessStartInfo(debugger) { UseShellExecute = false, CreateNoWindow = true };
        var symbols = Path.Combine(Path.GetTempPath(), "rdcm-lab-symbols");
        foreach (var argument in new[] { "-pv", "-p", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), "-y", $"srv*{symbols}*https://msdl.microsoft.com/download/symbols",
                     "-logo", Path.Combine(outputDirectory, "stalled-stacks.txt"), "-c", "~*kc 60; q" })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        if (!process.WaitForExit(TimeSpan.FromMinutes(4))) process.Kill();
    }

    /// <summary>
    /// The watchdog's own check, in a child process (<c>--lab-watchdog-stall &lt;folder&gt;</c>): a window's thread stops
    /// processing messages, as the test-server run of 21 December 2026 did, and an exit handler never returns. The watchdog
    /// must still report, run the stall cleanups and end the process with exit code 3.
    /// </summary>
    internal static int StallSelfTest(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        _phaseGrace = TimeSpan.Zero;
        _exitFallback = TimeSpan.FromSeconds(5);
        ScreenshotsAllowed = false;
        OnStall(() => File.WriteAllText(Path.Combine(outputDirectory, "stall-cleanup.txt"), "ran"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Thread.Sleep(Timeout.Infinite);
        var thread = new Thread(() =>
        {
            var window = new Window
            {
                Title = "Synthetic stalled lab window", Width = 240, Height = 120, Left = 0, Top = 0,
                ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual
            };
            window.Show();
            PumpOnce();
            StartWatchdog(outputDirectory);
            Enter("a synthetic stall", TimeSpan.FromSeconds(1));
            // The window's thread stops processing messages for good.
            Thread.Sleep(Timeout.Infinite);
        }) { IsBackground = true, Name = "Synthetic stalled UI thread" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return 0;
    }

    internal static List<IntPtr> VisibleProcessWindows()
    {
        var found = new List<IntPtr>();
        var processId = (uint)Environment.ProcessId;
        EnumWindows((handle, _) =>
        {
            if (IsWindowVisible(handle) && GetWindowThreadProcessId(handle, out var owner) != 0 && owner == processId)
            {
                found.Add(handle);
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>
    /// Windows' own sign-in and Remote Desktop windows shown by other processes (the credential prompt runs in
    /// CredentialUIBroker.exe), by the matched keyword and process name only. Titles are never printed: another Remote
    /// Desktop window's title can name a host the redaction doesn't know. Nothing is captured from the screen.
    /// </summary>
    internal static string OtherProcessPrompts()
    {
        var found = new List<string>();
        var processId = (uint)Environment.ProcessId;
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle) || GetWindowThreadProcessId(handle, out var owner) == 0 || owner == processId)
            {
                return true;
            }
            string name;
            try
            {
                using var process = Process.GetProcessById((int)owner);
                name = process.ProcessName;
            }
            catch (Exception)
            {
                // Diagnostics only, and it may run on the watchdog thread: a window that vanishes is skipped.
                return true;
            }
            var title = WindowText(handle);
            var match = name.Equals("CredentialUIBroker", StringComparison.OrdinalIgnoreCase) ? "credential prompt"
                : title.Contains("Windows Security", StringComparison.OrdinalIgnoreCase) ? "Windows Security"
                : title.Contains("Remote Desktop", StringComparison.OrdinalIgnoreCase) ? "Remote Desktop window"
                : null;
            if (match is not null)
            {
                found.Add($"{match} ({name})");
            }
            return true;
        }, IntPtr.Zero);
        return found.Count == 0 ? "none" : string.Join("; ", found);
    }

    /// <summary>For other processes' windows only: Windows then returns the stored caption without asking their threads.</summary>
    private static string WindowText(IntPtr handle)
    {
        var text = new System.Text.StringBuilder(256);
        GetWindowText(handle, text, text.Capacity);
        return text.ToString();
    }

    internal static string WindowClass(IntPtr handle)
    {
        var text = new System.Text.StringBuilder(256);
        GetClassName(handle, text, text.Capacity);
        return text.ToString();
    }

    /// <summary>Off for the owner's test servers (LiveTestServerChecks), where a tab shows the remote desktop.</summary>
    internal static volatile bool ScreenshotsAllowed = true;

    /// <summary>RDCM's own window only, from the screen (the session area is a native child window).</summary>
    internal static string? Screenshot(Window window, string outputDirectory, string name) =>
        Screenshot(new WindowInteropHelper(window).Handle, outputDirectory, name);

    /// <summary>One top-level window by handle (a dialog of this process, or the first RDCM.exe in S19), from the screen.</summary>
    internal static string? ScreenshotOf(IntPtr handle, string outputDirectory, string name) => Screenshot(handle, outputDirectory, name);

    /// <summary>One window of this process only, from the screen.</summary>
    private static string? Screenshot(IntPtr handle, string outputDirectory, string name)
    {
        if (!ScreenshotsAllowed) return null;
        try
        {
            // The visible frame only (GetWindowRect adds invisible resize borders that show the desktop behind).
            if (DwmGetWindowAttribute(handle, ExtendedFrameBounds, out var rect, Marshal.SizeOf<Rect>()) != 0 ||
                rect.Right <= rect.Left || rect.Bottom <= rect.Top)
            {
                return null;
            }
            using var bitmap = new System.Drawing.Bitmap(rect.Right - rect.Left, rect.Bottom - rect.Top);
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(rect.Left, rect.Top, 0, 0, bitmap.Size);
            }
            var path = Path.Combine(outputDirectory, name);
            bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            return name;
        }
        catch (Exception exception) when (exception is ExternalException or ArgumentException or IOException)
        {
            Console.WriteLine($"Live lab: screenshot {name} failed: {exception.Message}");
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    private const int ExtendedFrameBounds = 9; // DWMWA_EXTENDED_FRAME_BOUNDS

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Rect rect, int size);

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, System.Text.StringBuilder text, int capacity);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, System.Text.StringBuilder text, int capacity);

    private sealed record CycleResult(int Cycle, bool Passed, double? SecondsToConnect, string Outcome, string? Detail,
        string? Screenshot, bool NativeDialogOpen, IReadOnlyList<string> States);
}
