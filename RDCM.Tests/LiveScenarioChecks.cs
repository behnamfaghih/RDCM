using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using RDCM;

/// <summary>
/// L2 and L3 live scenarios, opt-in (<c>--live-scenarios &lt;folder&gt; &lt;name&gt;...</c>), on the L1 lab only: a disposable
/// GitHub-hosted runner that is its own Remote Desktop host, with the sign-in in Windows Credential Manager. Refuses to run
/// anywhere else, because S9 stops and starts the runner's Remote Desktop service. Keys and clicks are synthetic
/// (SendInput) and every result says so. Writes scenarios.json and screenshots of RDCM's window. The only other route in is
/// <see cref="LiveTestServerChecks"/> (the owner's test servers, owner PC only, no screenshots), through <see cref="RunAgainst"/>.
/// </summary>
internal static class LiveScenarioChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;
    private const string RdpClientClassId = "{8B918B82-7985-4C24-89DF-C33AD2BBFBCD}";
    private static readonly TimeSpan LoginTimeout = TimeSpan.FromSeconds(150);

    public static readonly string[] Names = ["c12", "c12-bare", "s6", "s8", "s9", "s18"];

    public static int Run(string outputDirectory, IReadOnlyList<string> names)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
        {
            Console.WriteLine("FAIL live scenarios: refused outside a GitHub-hosted runner (S9 restarts Remote Desktop Services).");
            return 2;
        }
        var host = Environment.GetEnvironmentVariable("RDCM_LAB_HOST")?.Trim();
        var user = Environment.GetEnvironmentVariable("RDCM_LAB_USER")?.Trim() ?? "";
        if (string.IsNullOrEmpty(host) || names.Count == 0 || names.Any(name => !Names.Contains(name)))
        {
            Console.WriteLine($"FAIL live scenarios: RDCM_LAB_HOST must be set and names must be from {string.Join(", ", Names)}.");
            return 2;
        }
        return RunAgainst(outputDirectory, names, host, user, "the runner itself");
    }

    /// <summary>Runs the named scenarios against one host. Callers decide which hosts and scenarios are allowed there.</summary>
    internal static int RunAgainst(string outputDirectory, IReadOnlyList<string> names, string host, string user, string hostLabel)
    {
        Directory.CreateDirectory(outputDirectory);
        using var trace = new TextWriterTraceListener(Path.Combine(outputDirectory, "rdcm-trace.log"));
        Trace.Listeners.Add(trace);
        Trace.Listeners.Add(Buffer);
        Trace.AutoFlush = true;
        var results = new List<ScenarioResult>();
        LiveLabChecks.StartWatchdog(outputDirectory);
        try
        {
            SidebarLayoutChecks.RunOnDispatcher(() =>
            {
                foreach (var name in names)
                {
                    var result = new ScenarioResult(name);
                    try
                    {
                        RunScenario(name, outputDirectory, host, user, result);
                    }
                    catch (Exception exception)
                    {
                        var cause = exception is TargetInvocationException { InnerException: { } inner } ? inner : exception;
                        result.Fail($"harness exception {cause.GetType().Name}: {cause.Message}");
                    }
                    results.Add(result);
                    Console.WriteLine($"{(result.Passed ? "PASS" : "FAIL")} live scenario {name}: {result.Outcome}");
                }
            });
        }
        finally
        {
            Trace.Listeners.Remove(trace);
            Trace.Listeners.Remove(Buffer);
            LiveLabChecks.Enter("writing the scenario summary", TimeSpan.FromSeconds(60));
        }
        File.WriteAllText(Path.Combine(outputDirectory, "scenarios.json"), JsonSerializer.Serialize(
            new { input = "synthetic (SendInput)", host = hostLabel, results },
            new JsonSerializerOptions { WriteIndented = true }));
        var passed = results.All(result => result.Passed);
        Console.WriteLine(passed ? $"Passed {results.Count} live scenarios" : $"FAILED live scenarios ({results.Count(r => !r.Passed)} of {results.Count})");
        return passed ? 0 : 1;
    }

    private static void RunScenario(string name, string folder, string host, string user, ScenarioResult result)
    {
        switch (name)
        {
            case "c12": C12ThroughRdcm(folder, host, user, result); break;
            case "c12-bare": C12BareControl(host, user, result); break;
            case "s6": FullScreen(folder, host, user, result); break;
            case "s8": DisplayPreference(folder, host, user, result); break;
            case "s9": ReconnectWhenAvailable(folder, host, user, result); break;
            case "s18": ProductionConfirmation(folder, host, user, result); break;
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // L3 (b): C12 through RDCM's own tab, before and after reconnect (KeyboardHookMode as RDCM sets it: 2).
    // ------------------------------------------------------------------------------------------------------------

    private static void C12ThroughRdcm(string folder, string host, string user, ScenarioResult result)
    {
        using var lab = Lab.Open(host, user);
        var tab = lab.Connect(result);
        if (tab is null)
        {
            return;
        }
        dynamic client = Ocx(tab.Session)!;
        result.Note("HotKeyFocusReleaseLeft", ReadSetting(() => (object)client.AdvancedSettings6.HotKeyFocusReleaseLeft));
        result.Note("HotKeyFocusReleaseRight", ReadSetting(() => (object)client.AdvancedSettings6.HotKeyFocusReleaseRight));
        result.Note("KeyboardHookMode", ReadSetting(() => (object)client.SecuredSettings2.KeyboardHookMode));
        var observer = new RawObserver(Ocx(tab.Session)!);
        try
        {
            result.Note("login before", WaitForLogin(observer));
            PressFocusKeys(lab, tab, observer, "before reconnect", result);
            Lab.Screenshot(lab.Window, folder, "c12-before-reconnect.png");

            LiveLabChecks.Enter("c12: reconnecting", TimeSpan.FromSeconds(120));
            tab.Session.DisconnectSession();
            LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Disconnected or RdpSessionState.Failed, TimeSpan.FromSeconds(60));
            observer.Dispose();
            tab.ReconnectTarget!.ReconnectWithIdentity(null);
            if (!LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State == RdpSessionState.Connected, TimeSpan.FromSeconds(90)))
            {
                result.Fail($"reconnect didn't reach Connected ({tab.Session.Snapshot.State})");
                return;
            }
            observer = new RawObserver(Ocx(tab.Session)!);
            result.Note("login after", WaitForLogin(observer));
            PressFocusKeys(lab, tab, observer, "after reconnect", result);
            // A trace, not a verdict on C12: it passes when both sign-ins completed so every key press was recorded.
            // DISPID 2 can't be counted here (the observer attaches after RDCM's connect); c12-bare counts it.
            if (result.Observations["login before"].StartsWith("OnLoginComplete") && result.Observations["login after"].StartsWith("OnLoginComplete"))
                result.Pass("recorded (synthetic keys)");
            else
                result.Fail("the remote sign-in didn't complete, so the key presses weren't recorded against a signed-in session");
        }
        finally
        {
            observer.Dispose();
        }
    }

    private static void PressFocusKeys(Lab lab, WorkspaceTab tab, RawObserver observer, string when, ScenarioResult result)
    {
        foreach (var (key, vk) in new[] { ("Left", Keys.Left), ("Right", Keys.Right) })
        {
            LiveLabChecks.Enter($"c12: Ctrl+Alt+{key} {when}", TimeSpan.FromSeconds(30));
            ClickSession(lab.Window, tab);
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
            var before = (observer.FocusEntries, observer.ConnectedEntries, Typed: TypedFocusEntries(), Focus: DescribeFocus(lab.Window));
            SyntheticInput.Chord(Keys.Control, Keys.Alt, vk);
            LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
            result.Note($"Ctrl+Alt+{key} {when}",
                $"raw DISPID 23 +{observer.FocusEntries - before.FocusEntries} (directions {string.Join("/", observer.Directions)}), " +
                $"DISPID 2 total {observer.ConnectedEntries}, typed sink +{TypedFocusEntries() - before.Typed}; " +
                $"focus before {before.Focus}, after {DescribeFocus(lab.Window)}");
        }
    }

    private static int TypedFocusEntries() => TraceText().Split("released keyboard focus").Length - 1;

    /// <summary>RDCM's trace output of this run so far (also written to rdcm-trace.log).</summary>
    private static readonly BufferListener Buffer = new();

    private static string TraceText()
    {
        lock (Buffer.Text)
        {
            return Buffer.Text.ToString();
        }
    }

    private sealed class BufferListener : TraceListener
    {
        public System.Text.StringBuilder Text { get; } = new();
        public override void Write(string? message) { lock (Text) { Text.Append(message); } }
        public override void WriteLine(string? message) { lock (Text) { Text.AppendLine(message); } }
    }

    // ------------------------------------------------------------------------------------------------------------
    // L3 (b): the bare Remote Desktop control (no RDCM code) with KeyboardHookMode 0, 1 and 2.
    // ------------------------------------------------------------------------------------------------------------

    private static void C12BareControl(string host, string user, ScenarioResult result)
    {
        var incomplete = new List<int>();
        foreach (var mode in new[] { 0, 1, 2 })
        {
            LiveLabChecks.Enter($"c12-bare: mode {mode} connecting", TimeSpan.FromSeconds(60));
            using var form = new System.Windows.Forms.Form { Width = 1024, Height = 720, Text = $"Bare control, KeyboardHookMode {mode}",
                StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen };
            var control = new BareRdpControl { Dock = System.Windows.Forms.DockStyle.Fill };
            form.Controls.Add(control);
            form.Show();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
            dynamic client = control.GetOcx()!;
            client.Server = host;
            client.UserName = user;
            client.AdvancedSettings9.EnableCredSspSupport = true;
            client.AdvancedSettings9.AuthenticationLevel = 2;
            client.SecuredSettings2.KeyboardHookMode = mode;
            var left = ReadSetting(() => (object)client.AdvancedSettings6.HotKeyFocusReleaseLeft);
            var right = ReadSetting(() => (object)client.AdvancedSettings6.HotKeyFocusReleaseRight);
            using var observer = new RawObserver(control.GetOcx()!);
            client.Connect();
            if (!LiveLabChecks.PumpUntil(() => observer.ConnectedEntries > 0 || observer.DisconnectedEntries > 0, TimeSpan.FromSeconds(60)) ||
                observer.ConnectedEntries == 0)
            {
                result.Note($"mode {mode}", $"didn't connect (disconnect reasons {string.Join("/", observer.DisconnectReasons)})");
                incomplete.Add(mode);
                continue;
            }
            var login = WaitForLogin(observer);
            if (!login.StartsWith("OnLoginComplete")) incomplete.Add(mode);
            var notes = new List<string>();
            foreach (var (key, vk) in new[] { ("Left", Keys.Left), ("Right", Keys.Right) })
            {
                LiveLabChecks.Enter($"c12-bare: mode {mode} Ctrl+Alt+{key}", TimeSpan.FromSeconds(30));
                form.Activate();
                SyntheticInput.ClickCenterOf(control.Handle);
                LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
                var before = observer.FocusEntries;
                SyntheticInput.Chord(Keys.Control, Keys.Alt, vk);
                LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
                notes.Add($"Ctrl+Alt+{key}: raw DISPID 23 +{observer.FocusEntries - before}");
            }
            result.Note($"mode {mode}", $"login {login}; DISPID 2 {observer.ConnectedEntries}; HotKeyFocusReleaseLeft {left}, Right {right}; " +
                                        $"{string.Join("; ", notes)}; directions {string.Join("/", observer.Directions)}");
            LiveLabChecks.Enter($"c12-bare: mode {mode} disconnecting", TimeSpan.FromSeconds(60));
            client.Disconnect();
            LiveLabChecks.PumpUntil(() => observer.DisconnectedEntries > 0, TimeSpan.FromSeconds(30));
            form.Close();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
        }
        if (incomplete.Count == 0) result.Pass("recorded (synthetic keys)");
        else result.Fail($"KeyboardHookMode {string.Join(", ", incomplete)} didn't connect or sign in");
    }

    // ------------------------------------------------------------------------------------------------------------
    // L2 S6: full screen from RDCM, leave with Ctrl+Alt+Break, same tab without reconnecting, focus back in RDCM.
    // ------------------------------------------------------------------------------------------------------------

    private static void FullScreen(string folder, string host, string user, ScenarioResult result)
    {
        using var lab = Lab.Open(host, user);
        var tab = lab.Connect(result);
        if (tab is null)
        {
            return;
        }
        using (var observer = new RawObserver(Ocx(tab.Session)!))
        {
            result.Note("login", WaitForLogin(observer));
        }
        var states = new List<RdpSessionState>();
        tab.Session.SessionChanged += snapshot => states.Add(snapshot.State);
        var generation = tab.Session.ControlGeneration;

        LiveLabChecks.Enter("s6: entering full screen", TimeSpan.FromSeconds(30));
        // As a user would: input into the session first, so Windows lets the full-screen window take the foreground.
        ClickSession(lab.Window, tab);
        LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
        typeof(MainWindow).GetMethod("EnterFullScreen", NonPublicInstance)!.Invoke(lab.Window, [tab]);
        var entered = LiveLabChecks.PumpUntil(() => tab.Session.IsFullScreen, TimeSpan.FromSeconds(20));
        result.Note("entered", entered);
        if (!entered)
        {
            result.Fail("full screen wasn't entered");
            return;
        }
        LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
        var mainHandle = new WindowInteropHelper(lab.Window).Handle;
        result.Note("foreground after entering", GetForegroundWindow() == mainHandle ? "RDCM main window" : "another window (the full-screen session)");
        if (GetForegroundWindow() == mainHandle)
        {
            // The full-screen session covers the display: a click in the middle gives it the keyboard, as a user's would.
            SyntheticInput.ClickScreenCenter();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
            result.Note("foreground after a click", GetForegroundWindow() == mainHandle ? "RDCM main window" : "another window (the full-screen session)");
        }

        LiveLabChecks.Enter("s6: Ctrl+Alt+Break", TimeSpan.FromSeconds(30));
        SyntheticInput.Chord(Keys.Control, Keys.Alt, Keys.Cancel);
        dynamic fullScreenClient = Ocx(tab.Session)!;
        var left = LiveLabChecks.PumpUntil(() => !tab.Session.IsFullScreen &&
            ReadSetting(() => (object)fullScreenClient.FullScreen) == "False", TimeSpan.FromSeconds(20));
        LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
        var foreground = GetForegroundWindow() == new WindowInteropHelper(lab.Window).Handle;
        result.Note("control FullScreen after the keys", ReadSetting(() => (object)fullScreenClient.FullScreen));
        result.Note("left with Ctrl+Alt+Break (injected)", left);
        result.Note("states while full screen", string.Join(",", states));
        result.Note("same control generation", tab.Session.ControlGeneration == generation);
        result.Note("RDCM is the foreground window", foreground);
        result.Note("keyboard focus", DescribeFocus(lab.Window));
        Lab.Screenshot(lab.Window, folder, "s6-after-exit.png");
        var stayed = tab.Session.Snapshot.State == RdpSessionState.Connected && !states.Contains(RdpSessionState.Connecting) &&
                     tab.Session.ControlGeneration == generation;
        if (left && stayed && foreground)
        {
            result.Pass("entered and left full screen (Ctrl+Alt+Break) in the same tab without reconnecting; RDCM in the foreground (synthetic keys)");
        }
        else
        {
            result.Fail($"left {left}, stayed connected in the same control {stayed}, RDCM foreground {foreground}");
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // L2 S8: a saved profile's resolution is the new tab's remote desktop size.
    // ------------------------------------------------------------------------------------------------------------

    private static void DisplayPreference(string folder, string host, string user, ScenarioResult result)
    {
        var resolution = RemoteDisplayOptions.Resolutions.Single(item => item.Width == 1024 && item.Height == 768);
        using var lab = Lab.Open(host, user, ProfileDisplay.From(resolution, RemoteDisplayOptions.Scales[0], false));
        var tab = lab.Connect(result);
        if (tab is null)
        {
            return;
        }
        LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
        var reported = TraceText().Contains("the remote desktop reports 1024 × 768", StringComparison.Ordinal);
        dynamic client = Ocx(tab.Session)!;
        var size = ReadSetting(() => $"{(int)client.DesktopWidth} × {(int)client.DesktopHeight}");
        result.Note("control desktop size", size);
        result.Note("RDCM logged 1024 × 768 from the host", reported);
        Lab.Screenshot(lab.Window, folder, "s8-connected.png");
        if (reported && size == "1024 × 768")
        {
            result.Pass("the profile's 1024 × 768 reached the remote desktop");
        }
        else
        {
            result.Fail($"control size {size}, host report logged {reported}");
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // L2 S9: Remote Desktop Services stops; Reconnect when available waits and reconnects the same tab once it's back.
    // ------------------------------------------------------------------------------------------------------------

    private static void ReconnectWhenAvailable(string folder, string host, string user, ScenarioResult result)
    {
        using var lab = Lab.Open(host, user);
        var tab = lab.Connect(result);
        if (tab is null)
        {
            return;
        }
        var serviceStarted = false;
        try
        {
            LiveLabChecks.Enter("s9: stopping Remote Desktop Services", TimeSpan.FromSeconds(120));
            result.Note("stop", RunTool("net.exe", "stop TermService /y"));
            var ended = LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Failed or RdpSessionState.Disconnected,
                TimeSpan.FromSeconds(90));
            result.Note("session ended", $"{ended}: {tab.Session.Snapshot.State} ({tab.Session.Snapshot.EndReason})");
            if (!ended)
            {
                result.Fail("the session didn't end when Remote Desktop Services stopped");
                return;
            }
            LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
            Lab.Screenshot(lab.Window, folder, "s9-ended.png");

            // The host stopping its service ends the session as an administrator disconnect, and RDCM offers Reconnect for
            // that. Reconnect while the service is still stopped fails to connect, which is where the recovery panel applies.
            LiveLabChecks.Enter("s9: reconnecting while the service is stopped", TimeSpan.FromSeconds(120));
            tab.ReconnectTarget!.ReconnectWithIdentity(null);
            var failed = LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State == RdpSessionState.Failed, TimeSpan.FromSeconds(90));
            result.Note("reconnect while stopped", $"{tab.Session.Snapshot.State} ({tab.Session.Snapshot.Failure?.Category})");
            LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
            Lab.Screenshot(lab.Window, folder, "s9-failed.png");
            if (!failed)
            {
                result.Fail($"reconnecting to the stopped service didn't fail ({tab.Session.Snapshot.State})");
                return;
            }

            LiveLabChecks.Enter("s9: waiting with Reconnect when available", TimeSpan.FromSeconds(180));
            typeof(MainWindow).GetMethod("StartWaiting", NonPublicInstance)!.Invoke(lab.Window, [tab]);
            LiveLabChecks.Pump(TimeSpan.FromSeconds(12));
            Lab.Screenshot(lab.Window, folder, "s9-waiting.png");
            result.Note("start", RunTool("net.exe", "start TermService"));
            serviceStarted = true;
            var back = LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State == RdpSessionState.Connected, TimeSpan.FromSeconds(150));
            result.Note("tab", $"{(lab.Window.Tabs.Count == 1 && ReferenceEquals(lab.Window.Tabs[0], tab) ? "same tab" : "tab changed")}, " +
                               $"state {tab.Session.Snapshot.State}");
            Lab.Screenshot(lab.Window, folder, "s9-reconnected.png");
            if (back && lab.Window.Tabs.Count == 1)
            {
                result.Pass("the same tab reconnected after Remote Desktop Services came back");
            }
            else
            {
                result.Fail($"didn't reconnect (state {tab.Session.Snapshot.State})");
            }
    
        }
        finally
        {
            if (!serviceStarted) RunTool("net.exe", "start TermService");
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // L2 S18: a Production profile asks once before connecting (the prompt answered through RDCM's seam), then connects.
    // ------------------------------------------------------------------------------------------------------------

    private static void ProductionConfirmation(string folder, string host, string user, ScenarioResult result)
    {
        using var lab = Lab.Open(host, user, environment: ProfileEnvironment.Production);
        var asked = 0;
        lab.Window.ProductionPrompt = _ => { asked++; return asked > 1; };
        var refused = lab.OpenTab();
        result.Note("first answer No", $"asked {asked}, tabs {lab.Window.Tabs.Count}");
        if (refused is not null || lab.Window.Tabs.Count != 0)
        {
            result.Fail("a refused Production prompt still opened a tab");
            return;
        }
        var tab = lab.Connect(result);
        result.Note("second answer Yes", $"asked {asked}, state {tab?.Session.Snapshot.State}");
        Lab.Screenshot(lab.Window, folder, "s18-connected.png");
        if (tab is not null && asked == 2)
        {
            result.Pass("No kept the connection closed; Yes connected; asked once each time");
        }
        else if (tab is not null)
        {
            result.Fail($"asked {asked} times for two connection attempts");
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Shared pieces.
    // ------------------------------------------------------------------------------------------------------------

    private sealed class Lab : IDisposable
    {
        private readonly DirectoryInfo _folder;
        public MainWindow Window { get; }
        private readonly ConnectionProfile _profile;

        private Lab(DirectoryInfo folder, MainWindow window, ConnectionProfile profile)
        {
            _folder = folder;
            Window = window;
            _profile = profile;
        }

        public static Lab Open(string host, string user, ProfileDisplay? display = null, string? environment = null)
        {
            LiveLabChecks.Enter("opening RDCM", TimeSpan.FromSeconds(30));
            var folder = Directory.CreateTempSubdirectory("rdcm-live-scenario-");
            var profile = new ConnectionProfile { Name = "Live lab", Host = host, Port = 3389, Username = user, Group = "Lab",
                Display = display, Environment = environment };
            new ProfileStore(Path.Combine(folder.FullName, "connections.json")).Save([profile]);
            var window = new MainWindow(new ProfileStore(Path.Combine(folder.FullName, "connections.json")),
                new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")))
            { Width = 1280, Height = 800, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            window.Show();
            window.Activate();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
            return new Lab(folder, window, profile);
        }

        public WorkspaceTab? OpenTab()
        {
            typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!
                .Invoke(Window, [Window.Profiles.Single()]);
            return Window.Tabs.SingleOrDefault();
        }

        public WorkspaceTab? Connect(ScenarioResult result)
        {
            LiveLabChecks.Enter("connecting", TimeSpan.FromSeconds(120));
            var tab = OpenTab();
            if (tab is null)
            {
                result.Fail("no tab opened");
                return null;
            }
            if (!LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Connected or RdpSessionState.Failed
                                                   or RdpSessionState.Disconnected, TimeSpan.FromSeconds(120)) ||
                tab.Session.Snapshot.State != RdpSessionState.Connected)
            {
                result.Fail($"didn't connect: {tab.Session.Snapshot.State} ({tab.Session.Snapshot.EndReason}) {tab.Session.Snapshot.Message}");
                return null;
            }
            return tab;
        }

        public static void Screenshot(Window window, string folder, string name) => LiveLabChecks.Screenshot(window, folder, name);

        public void Dispose()
        {
            LiveLabChecks.Enter("closing RDCM", TimeSpan.FromSeconds(60));
            foreach (var tab in Window.Tabs.ToList())
            {
                tab.Session.DisconnectSession();
            }
            LiveLabChecks.PumpUntil(() => Window.Tabs.All(tab => tab.Session.Snapshot.State is not RdpSessionState.Connected
                and not RdpSessionState.Disconnecting), TimeSpan.FromSeconds(30));
            Window.Close();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
            try { _folder.Delete(recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>A second, passive listener on the control's IMsTscAxEvents (as the C12 probe did). Never handles anything.</summary>
    private sealed class RawObserver : IDisposable
    {
        private static readonly Guid EventsIid = typeof(IMsTscAxEvents).GUID;
        private readonly object _control;
        private readonly Action<object> _focus;
        private readonly Action _connected;
        private readonly Action _login;
        private readonly Action<object> _disconnected;
        private bool _disposed;

        public int FocusEntries { get; private set; }
        public int ConnectedEntries { get; private set; }
        public int LoginEntries { get; private set; }
        public int DisconnectedEntries { get; private set; }
        public List<string> Directions { get; } = [];
        public List<string> DisconnectReasons { get; } = [];

        public RawObserver(object control)
        {
            _control = control;
            _focus = direction => { FocusEntries++; Directions.Add(Convert.ToString(direction) ?? "null"); };
            _connected = () => ConnectedEntries++;
            _login = () => LoginEntries++;
            _disconnected = reason => { DisconnectedEntries++; DisconnectReasons.Add(Convert.ToString(reason) ?? "null"); };
            ComEventsHelper.Combine(control, EventsIid, 23, _focus);
            ComEventsHelper.Combine(control, EventsIid, 2, _connected);
            ComEventsHelper.Combine(control, EventsIid, 3, _login);
            ComEventsHelper.Combine(control, EventsIid, 4, _disconnected);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            foreach (var (dispId, handler) in new (int, Delegate)[] { (23, _focus), (2, _connected), (3, _login), (4, _disconnected) })
            {
                try { ComEventsHelper.Remove(_control, EventsIid, dispId, handler); }
                catch (Exception exception) when (exception is COMException or InvalidComObjectException) { }
            }
        }
    }

    private sealed class BareRdpControl() : System.Windows.Forms.AxHost(RdpClientClassId);

    private static object? Ocx(EmbeddedRdpControl session)
    {
        var slot = typeof(EmbeddedRdpControl).GetField("_slot", NonPublicInstance)!.GetValue(session)!;
        return (slot.GetType().GetProperty("Current")!.GetValue(slot) as System.Windows.Forms.AxHost)?.GetOcx();
    }

    private static string WaitForLogin(RawObserver observer)
    {
        LiveLabChecks.Enter("waiting for the remote sign-in to finish", LoginTimeout);
        var clock = Stopwatch.StartNew();
        var done = LiveLabChecks.PumpUntil(() => observer.LoginEntries > 0, LoginTimeout);
        LiveLabChecks.Pump(TimeSpan.FromSeconds(5));
        return done ? $"OnLoginComplete after {clock.Elapsed.TotalSeconds:0} s" : "no OnLoginComplete within the limit";
    }

    private static string ReadSetting(Func<object> read)
    {
        try
        {
            return Convert.ToString(read()) ?? "null";
        }
        catch (Exception exception)
        {
            return $"unreadable ({exception.GetType().Name} 0x{exception.HResult:X8})";
        }
    }

    private static void ClickSession(MainWindow window, WorkspaceTab tab)
    {
        window.Activate();
        SyntheticInput.ClickCenterOf(tab.Session.Handle);
    }

    private static string DescribeFocus(Window window)
    {
        var element = Keyboard.FocusedElement as DependencyObject;
        var name = element is null ? "" : AutomationProperties.GetName(element);
        var foreground = GetForegroundWindow() == new WindowInteropHelper(window).Handle ? "RDCM foreground" : "RDCM not foreground";
        return $"{element?.GetType().Name ?? "none"}{(string.IsNullOrEmpty(name) ? "" : $" '{name}'")} ({foreground})";
    }

    private static string RunTool(string file, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(file, arguments)
            { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit(120_000);
        return $"exit {process.ExitCode}: {output.Trim().Replace(Environment.NewLine, " ")}";
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private enum Keys : ushort { Cancel = 0x03, Control = 0x11, Alt = 0x12, Left = 0x25, Right = 0x27 }

    /// <summary>SendInput with both the virtual key and its scan code (the Remote Desktop client reads scan codes).</summary>
    private static class SyntheticInput
    {
        private const uint InputMouse = 0, InputKeyboard = 1;
        private const uint KeyUp = 0x0002, ExtendedKey = 0x0001;
        private const uint MouseLeftDown = 0x0002, MouseLeftUp = 0x0004;

        public static void Chord(params Keys[] keys)
        {
            var inputs = new List<Input>();
            inputs.AddRange(keys.Select(key => KeyInput(key, up: false)));
            inputs.AddRange(keys.Reverse().Select(key => KeyInput(key, up: true)));
            Send(inputs);
        }

        public static void ClickScreenCenter()
        {
            SetCursorPos(GetSystemMetrics(0) / 2, GetSystemMetrics(1) / 2);
            Send([MouseInput(MouseLeftDown), MouseInput(MouseLeftUp)]);
        }

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        public static void ClickCenterOf(IntPtr handle)
        {
            if (!GetWindowRect(handle, out var rect))
            {
                return;
            }
            SetCursorPos((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
            Send([MouseInput(MouseLeftDown), MouseInput(MouseLeftUp)]);
        }

        private static Input KeyInput(Keys key, bool up)
        {
            var extended = key is Keys.Left or Keys.Right or Keys.Cancel;
            return new Input
            {
                Type = InputKeyboard,
                Union = new InputUnion
                {
                    Keyboard = new KeyboardInput
                    {
                        VirtualKey = (ushort)key,
                        ScanCode = (ushort)MapVirtualKey((uint)key, 0),
                        Flags = (up ? KeyUp : 0) | (extended ? ExtendedKey : 0)
                    }
                }
            };
        }

        private static Input MouseInput(uint flags) =>
            new() { Type = InputMouse, Union = new InputUnion { Mouse = new MouseInputData { Flags = flags } } };

        private static void Send(IReadOnlyList<Input> inputs)
        {
            foreach (var input in inputs)
            {
                SendInput(1, [input], Marshal.SizeOf<Input>());
                Thread.Sleep(30);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Input { public uint Type; public InputUnion Union; }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MouseInputData Mouse;
            [FieldOffset(0)] public KeyboardInput Keyboard;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MouseInputData { public int X, Y; public uint Data, Flags, Time; public IntPtr ExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        private struct KeyboardInput { public ushort VirtualKey, ScanCode; public uint Flags, Time; public IntPtr ExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint count, Input[] inputs, int size);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint code, uint mapType);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    }

    private sealed class ScenarioResult(string name)
    {
        public string Name { get; } = name;
        public bool Passed { get; private set; }
        public string Outcome { get; private set; } = "not finished";
        public Dictionary<string, string> Observations { get; } = [];

        public void Note(string key, object? value) => Observations[key] = Convert.ToString(value) ?? "null";
        public void Pass(string outcome) => (Passed, Outcome) = (true, outcome);
        public void Fail(string outcome) => (Passed, Outcome) = (false, outcome);
    }
}
