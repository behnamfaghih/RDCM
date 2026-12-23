using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;
using RDCM;

/// <summary>
/// L2 and L3 live scenarios, opt-in (<c>--live-scenarios &lt;folder&gt; &lt;name&gt;...</c>), on the L1 lab only: a disposable
/// GitHub-hosted runner that is its own Remote Desktop host, with the sign-in in Windows Credential Manager. Refuses to run
/// anywhere else, because S9 stops and starts the runner's Remote Desktop service. Keys and clicks are synthetic
/// (SendInput) and every result says so. Writes scenarios.json and screenshots of RDCM's window. The only other route in is
/// <see cref="LiveTestServerChecks"/> (the owner's test servers, owner PC only, no screenshots), through <see cref="RunAgainst"/>.
/// </summary>
internal static partial class LiveScenarioChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;
    private const string RdpClientClassId = "{8B918B82-7985-4C24-89DF-C33AD2BBFBCD}";
    private static readonly TimeSpan LoginTimeout = TimeSpan.FromSeconds(150);

    public static readonly string[] Names = ["c12", "c12-bare", "s5", "s6", "s6-bare", "s8", "b8", "b7", "b10", "b3", "b3-bare", "b3-bare-one", "b12", "s9", "s11", "s18", "s19", "g10", "e6", "e6-off", "e6-bare", "d2", "d2-bare", "d2-prompt", "b13", "tf", "b16", "sharing", "window-end", "o1", "close-early"];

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
                        var step = result.Observations.TryGetValue("last step", out var last) ? $" at '{last}'" : "";
                        result.Note("managed frames", ManagedFrames(cause));
                        result.Fail($"harness exception {cause.GetType().Name} 0x{cause.HResult:X8}{step}: {cause.Message}");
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

    /// <summary>Where an exception entered managed code: type and method names only, innermost first.</summary>
    internal static string ManagedFrames(Exception exception) =>
        string.Join(" < ", new StackTrace(exception, false).GetFrames()
            .Select(frame => frame.GetMethod() is { } method ? $"{method.DeclaringType?.Name}.{method.Name}" : "?")
            .Take(12));

    private static void RunScenario(string name, string folder, string host, string user, ScenarioResult result)
    {
        switch (name)
        {
            case "c12": C12ThroughRdcm(folder, host, user, result); break;
            case "c12-bare": C12BareControl(host, user, result); break;
            case "s5": RedirectionWarning(folder, host, user, result); break;
            case "s6": FullScreen(folder, host, user, result); break;
            case "s6-bare": FullScreenBareControl(host, user, result); break;
            case "s8": DisplayPreference(folder, host, user, result); break;
            case "b8": WindowsKeys(host, user, result); break;
            case "tf": TabFocus(host, user, result); break;
            case "b16": SeparateWindowSpike(host, user, result); break;
            case "sharing": SharingSurvivesRestart(host, user, result); break;
            case "close-early": ClosesEarly(host, user, result); break;
            case "window-end": WindowEndsWithSession(host, user, result); break;
            case "o1": FocusKeys(host, user, result); break;
            case "b7": AdminSession(host, user, result); break;
            case "b10": ReconnectAttempts(host, user, result); break;
            case "b3": AllMonitors(host, user, result); break;
            case "b3-bare": AllMonitorsContainerFullScreen(host, user, result, multimon: true); break;
            case "b3-bare-one": AllMonitorsContainerFullScreen(host, user, result, multimon: false); break;
            case "b12": MoveConnectedTab(host, user, result); break;
            case "s9": ReconnectWhenAvailable(folder, host, user, result); break;
            case "s11": KeyboardRouting(folder, host, user, result); break;
            case "s18": ProductionConfirmation(folder, host, user, result); break;
            case "s19": ConnectFromSecondProcess(folder, host, user, result); break;
            case "g10": Showcase(folder, host, user, result); break;
            case "e6": HandOver(host, user, result, redirectionServerName: true); break;
            case "e6-off": HandOver(host, user, result, redirectionServerName: false); break;
            case "e6-bare": HandOverBareControl(host, user, result, useRedirectionServerName: true); break;
            case "d2": ReuseSavedSignIn(folder, host, user, result); break;
            case "d2-bare": ReuseSavedSignInBareControl(host, user, result); break;
            case "d2-prompt": SignInPrompt(host, user, result); break;
            case "b13": Gateway(host, user, result); break;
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
            // The lab's own observer attaches before RDPlex connects: a sign-in that completed before this observer
            // attached (0.4 s after connecting on the hosted lab) is counted there.
            result.Note("login before", WaitForLogin(observer, () => lab.LoginCount(tab) > 0));
            PressFocusKeys(lab, tab, observer, "before reconnect", result);
            Lab.Screenshot(lab.Window, folder, "c12-before-reconnect.png");

            LiveLabChecks.Enter("c12: reconnecting", TimeSpan.FromSeconds(120));
            var loginsBeforeReconnect = lab.LoginCount(tab);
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
            result.Note("login after", WaitForLogin(observer, () => lab.LoginCount(tab) > loginsBeforeReconnect));
            PressFocusKeys(lab, tab, observer, "after reconnect", result);
            // A trace, not a verdict on C12: it passes when both sign-ins completed so every key press was recorded.
            // DISPID 2 can't be counted here (the observer attaches after RDCM's connect); c12-bare counts it.
            if (result.Observations["login before"].StartsWith("OnLoginComplete") && result.Observations["login after"].StartsWith("OnLoginComplete"))
                result.Pass("recorded (synthetic keys)");
            else
                result.Fail($"the remote sign-in didn't complete, so the key presses weren't recorded against a signed-in session; raw events {lab.RawEvents(tab)}");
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
        RawObserver? current = null;
        try
        {
            foreach (var mode in new[] { 0, 1, 2 })
            {
                LiveLabChecks.Enter($"c12-bare: mode {mode} connecting", TimeSpan.FromSeconds(60));
                result.Step($"mode {mode}: creating the control");
                using var form = new System.Windows.Forms.Form { Width = 1024, Height = 720, Text = $"Bare control, KeyboardHookMode {mode}",
                    StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen };
                var control = new BareRdpControl { Dock = System.Windows.Forms.DockStyle.Fill };
                form.Controls.Add(control);
                form.Show();
                LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
                dynamic client = control.GetOcx()!;
                result.Step($"mode {mode}: setting the server and user name");
                client.Server = host;
                client.UserName = user;
                result.Step($"mode {mode}: setting CredSSP, server authentication and KeyboardHookMode");
                client.AdvancedSettings9.EnableCredSspSupport = true;
                client.AdvancedSettings9.AuthenticationLevel = 2;
                client.SecuredSettings2.KeyboardHookMode = mode;
                var left = ReadSetting(() => (object)client.AdvancedSettings6.HotKeyFocusReleaseLeft);
                var right = ReadSetting(() => (object)client.AdvancedSettings6.HotKeyFocusReleaseRight);
                result.Step($"mode {mode}: attaching the observer");
                using var observer = new RawObserver(control.GetOcx()!);
                current = observer;
                result.Step($"mode {mode}: Connect()");
                client.Connect();
                result.Step($"mode {mode}: waiting for OnConnected");
                if (!LiveLabChecks.PumpUntil(() => observer.ConnectedEntries > 0 || observer.DisconnectedEntries > 0, TimeSpan.FromSeconds(60)) ||
                    observer.ConnectedEntries == 0)
                {
                    result.Note($"mode {mode}", $"didn't connect (disconnect reasons {string.Join("/", observer.DisconnectReasons)}; " +
                                                $"raw events {string.Join(", ", observer.Events)}; " +
                                                $"other sign-in windows {LiveLabChecks.OtherProcessPrompts()})");
                    incomplete.Add(mode);
                    current = null;
                    continue;
                }
                result.Step($"mode {mode}: waiting for the remote sign-in");
                var login = WaitForLogin(observer);
                if (!login.StartsWith("OnLoginComplete")) incomplete.Add(mode);
                var notes = new List<string>();
                foreach (var (key, vk) in new[] { ("Left", Keys.Left), ("Right", Keys.Right) })
                {
                    LiveLabChecks.Enter($"c12-bare: mode {mode} Ctrl+Alt+{key}", TimeSpan.FromSeconds(30));
                    result.Step($"mode {mode}: Ctrl+Alt+{key}");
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
                result.Step($"mode {mode}: disconnecting");
                client.Disconnect();
                LiveLabChecks.PumpUntil(() => observer.DisconnectedEntries > 0, TimeSpan.FromSeconds(30));
                form.Close();
                LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
                current = null;
            }
        }
        catch (Exception) when (NoteRawEvents(result, current))
        {
        }
        if (incomplete.Count == 0) result.Pass("recorded (synthetic keys)");
        else result.Fail($"KeyboardHookMode {string.Join(", ", incomplete)} didn't connect or sign in");
    }

    /// <summary>Exception filter: records the control's raw events before the exception and lets it propagate.</summary>
    private static bool NoteRawEvents(ScenarioResult result, RawObserver? observer)
    {
        result.Note("raw events before the exception", observer is null ? "no observer attached" : string.Join(", ", observer.Events));
        result.Note("other sign-in windows", LiveLabChecks.OtherProcessPrompts());
        return false;
    }

    // ------------------------------------------------------------------------------------------------------------
    // E6: a host that hands the client over on a second connection (GNOME Remote Login's Server Redirection). Through
    // RDCM, beside a second tab that stays connecting to a silent loopback listener: RDCM must stay open and enabled and
    // the other tab unaffected. "e6": RDCM as shipped (UseRedirectionServerName on) must stay connected after the
    // hand-over. "e6-off": with that setting turned off the control raises its native error on the hand-over, and only the
    // test-server tab may fail, with E6's message and a fresh control. "e6-bare" probes the bare control (no RDCM code) with UseRedirectionServerName on, the ActiveX
    // equivalent of mstsc's "use redirection server name:i:1", which lets the client use the redirection packet's
    // credentials (RDSTLS) on the second connection.
    // ------------------------------------------------------------------------------------------------------------

    private static readonly TimeSpan HandOverWait = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan HandOverSettle = TimeSpan.FromSeconds(15);

    private static void HandOver(string host, string user, ScenarioResult result, bool redirectionServerName)
    {
        EmbeddedRdpControl.PreferRedirectionServerName = redirectionServerName;
        try
        {
            HandOverWith(host, user, result, redirectionServerName);
        }
        finally
        {
            EmbeddedRdpControl.PreferRedirectionServerName = true;
        }
    }

    private static void HandOverWith(string host, string user, ScenarioResult result, bool expectConnected)
    {
        using var listener = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork,
            System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
        listener.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        listener.Listen(8);
        using var lab = Lab.Open(host, user, name: "E6 lab");
        result.Step("opening the test server's tab");
        var tab = lab.OpenTab();
        if (tab is null)
        {
            result.Fail("no tab opened");
            return;
        }
        result.Step("opening a second tab to a silent loopback listener");
        typeof(MainWindow).GetMethod("OpenQuickConnect", NonPublicInstance)!
            .Invoke(lab.Window, [new QuickConnectEndpoint("127.0.0.1", ((System.Net.IPEndPoint)listener.LocalEndPoint!).Port, "")]);
        var other = lab.Window.Tabs.Single(item => !ReferenceEquals(item, tab));
        var firstGeneration = tab.Session.ControlGeneration;
        // Diagnostics: the last message WPF's loop was left to dispatch itself (not taken by RDCM's guard).
        var lastUnguarded = "none";
        ThreadMessageEventHandler recorder = (ref MSG msg, ref bool handled) =>
        {
            if (!handled && msg.hwnd != IntPtr.Zero) lastUnguarded = DescribeTarget(msg.hwnd, msg.message, tab.Session.Handle);
        };
        ComponentDispatcher.ThreadPreprocessMessage += recorder;
        try
        {
        LiveLabChecks.Enter("e6: waiting for the hand-over", HandOverWait + HandOverSettle + TimeSpan.FromSeconds(30));
        result.Step("waiting for the hand-over");
        LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Failed or RdpSessionState.Disconnected ||
                                      lab.ConnectedCount(tab) >= 2, HandOverWait);
        result.Step("letting the session settle");
        LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Failed or RdpSessionState.Disconnected, HandOverSettle);
        }
        catch (Exception) when (Note(result, "last message left to WPF", lastUnguarded))
        {
        }
        finally
        {
            ComponentDispatcher.ThreadPreprocessMessage -= recorder;
        }
        // A failed tab's control is replaced at background priority, after the failure is shown.
        if (tab.Session.Snapshot.State == RdpSessionState.Failed)
        {
            LiveLabChecks.PumpUntil(() => tab.Session.ControlGeneration != firstGeneration, TimeSpan.FromSeconds(10));
        }
        var snapshot = tab.Session.Snapshot;
        var windowHandle = new WindowInteropHelper(lab.Window).Handle;
        result.Note("test-server tab", $"{snapshot.State}, '{snapshot.Message}', control generation {firstGeneration} -> {tab.Session.ControlGeneration}");
        result.Note("raw events", lab.RawEvents(tab));
        result.Note("other tab", $"{other.Session.Snapshot.State}, end reason {other.Session.Snapshot.EndReason}");
        result.Note("RDPlex window", $"visible {lab.Window.IsVisible}, enabled {IsWindowEnabled(windowHandle)}, tabs {lab.Window.Tabs.Count}");
        result.Note("visible windows of this process", string.Join("; ", LiveLabChecks.VisibleProcessWindows()
            .Select(handle => $"class {LiveLabChecks.WindowClass(handle)}{(IsWindowEnabled(handle) ? "" : " (disabled)")}")));
        var stayedOpen = lab.Window.IsVisible && IsWindowEnabled(windowHandle) && lab.Window.Tabs.Count == 2 &&
                         other.Session.Snapshot.EndReason != RdpEndReason.ControlError;
        var connected = snapshot.State == RdpSessionState.Connected && lab.ConnectedCount(tab) >= 2;
        var contained = snapshot is { State: RdpSessionState.Failed, Message: RdpConnectionController.NativeWindowErrorMessage } &&
                        tab.Session.ControlGeneration != firstGeneration;
        if (stayedOpen && expectConnected && connected) result.Pass("RDPlex stayed open; the session stayed connected after the hand-over");
        else if (stayedOpen && !expectConnected && contained) result.Pass("RDPlex stayed open; only the test server's tab failed, with E6's message and a fresh control");
        else result.Fail($"RDPlex open and enabled with both tabs: {stayedOpen}; connected after the hand-over: {connected}; contained: {contained}");
    }

    private static void HandOverBareControl(string host, string user, ScenarioResult result, bool useRedirectionServerName)
    {
        RawObserver? current = null;
        try
        {
            LiveLabChecks.Enter("e6-bare: connecting", HandOverWait + HandOverSettle + TimeSpan.FromSeconds(30));
            result.Step("creating the control");
            using var form = new System.Windows.Forms.Form { Width = 1024, Height = 720, Text = "Bare control, hand-over",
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
            result.Step("setting UseRedirectionServerName");
            var redirection = (EmbeddedRdpControl.IMsRdpPreferredRedirectionInfo)control.GetOcx()!;
            redirection.SetUseRedirectionServerName(useRedirectionServerName);
            result.Note("UseRedirectionServerName read back", redirection.GetUseRedirectionServerName().ToString());
            using var observer = new RawObserver(control.GetOcx()!);
            current = observer;
            result.Step("Connect()");
            client.Connect();
            result.Step("waiting for the hand-over");
            LiveLabChecks.PumpUntil(() => observer.DisconnectedEntries > 0 || observer.ConnectedEntries >= 2, HandOverWait);
            result.Step("letting the session settle");
            LiveLabChecks.PumpUntil(() => observer.DisconnectedEntries > 0, HandOverSettle);
            result.Note("raw events", string.Join(", ", observer.Events));
            var connected = observer.ConnectedEntries >= 2 && observer.DisconnectedEntries == 0;
            result.Step("disconnecting");
            if ((int)client.Connected != 0) client.Disconnect();
            LiveLabChecks.PumpUntil(() => observer.DisconnectedEntries > 0, TimeSpan.FromSeconds(20));
            form.Close();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
            current = null;
            if (connected) result.Pass("the bare control stayed connected after the hand-over");
            else result.Fail($"the bare control didn't stay connected after the hand-over (disconnect reasons {string.Join("/", observer.DisconnectReasons)})");
        }
        catch (Exception) when (NoteRawEvents(result, current))
        {
        }
    }

    /// <summary>Exception filter: adds a note and lets the exception propagate.</summary>
    private static bool Note(ScenarioResult result, string key, string value)
    {
        result.Note(key, value);
        return false;
    }

    /// <summary>A message's target window: classes, owner, creating module and whether it is inside the tab. No titles.</summary>
    private static string DescribeTarget(IntPtr window, int message, IntPtr tabRoot)
    {
        var root = GetAncestor(window, 2);
        var owner = GetWindow(root, 4);
        var module = new StringBuilder(260);
        GetModuleFileName(GetWindowLongPtr(window, -6), module, module.Capacity);
        return $"message 0x{message:X4} to class {LiveLabChecks.WindowClass(window)}, root class {LiveLabChecks.WindowClass(root)}, " +
               $"owner class {(owner == IntPtr.Zero ? "none" : LiveLabChecks.WindowClass(owner))}, module {Path.GetFileName(module.ToString())}, " +
               $"inside the tab {window == tabRoot || IsChild(tabRoot, window)}, top-level {root == window}";
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll")]
    private static extern bool IsChild(IntPtr parent, IntPtr window);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleFileNameW", CharSet = CharSet.Unicode)]
    private static extern int GetModuleFileName(IntPtr module, StringBuilder name, int capacity);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr window);

    // ------------------------------------------------------------------------------------------------------------
    // L2 S5/E1: Windows' redirection warning (April 2026 update, CVE-2026-26151) with Windows defaults and with clipboard,
    // drives, printers and microphone blocked. Microsoft documents the dialog for connections started from an .rdp file;
    // RDCM never opens one, so the expectation is no dialog. A dialog that does appear is answered Cancel (no session may
    // follow), then Continue on a reconnect (the session must connect).
    // ------------------------------------------------------------------------------------------------------------

    private static void RedirectionWarning(string folder, string host, string user, ScenarioResult result)
    {
        using (var policy = Registry.LocalMachine.OpenSubKey(@"Software\Policies\Microsoft\Windows NT\Terminal Services\Client"))
        {
            result.Note("policy RedirectionWarningDialogVersion", policy?.GetValue("RedirectionWarningDialogVersion") ?? "not set");
        }
        var blocked = new RdpLocalResources
        {
            Clipboard = RedirectionPreference.Block, Drives = RedirectionPreference.Block,
            Printers = RedirectionPreference.Block, Microphone = RedirectionPreference.Block
        };
        var problems = new List<string>();
        var warnings = 0;
        foreach (var (label, resources) in new (string, RdpLocalResources?)[] { ("defaults", null), ("blocked", blocked) })
        {
            if (RedirectionCase(folder, host, user, label, resources, result, ref warnings) is { } problem)
            {
                problems.Add($"{label}: {problem}");
            }
        }
        if (problems.Count > 0)
        {
            result.Fail(string.Join("; ", problems));
        }
        else
        {
            result.Pass(warnings == 0
                ? "no redirection warning with defaults or with all four blocked, as designed for connections not started from an .rdp file; both connected, blocks read back off"
                : "the warning appeared: Cancel opened no session, Continue connected; blocks read back off");
        }
    }

    private static string? RedirectionCase(string folder, string host, string user, string label, RdpLocalResources? resources,
        ScenarioResult result, ref int warnings)
    {
        using var lab = Lab.Open(host, user, resources: resources);
        using var sentry = new DialogSentry(folder, $"s5-{label}");
        var dialogEvents = 0;
        LiveLabChecks.Enter($"s5 {label}: connecting", TimeSpan.FromSeconds(150));
        var tab = lab.OpenTab();
        if (tab is null)
        {
            return "no tab opened";
        }
        tab.Session.SessionChanged += snapshot => dialogEvents += snapshot.NativeDialogOpen ? 1 : 0;
        LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Connected or RdpSessionState.Failed
            or RdpSessionState.Disconnected, TimeSpan.FromSeconds(120));
        string? problem = null;
        if (sentry.Count > 0)
        {
            warnings++;
            // The first dialog was answered Cancel: no session may follow. Then Continue on a reconnect.
            LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
            result.Note($"{label}: after Cancel", $"{tab.Session.Snapshot.State} ({tab.Session.Snapshot.EndReason}); {DescribeKeyboard(lab.Window, tab.Session)}");
            if (tab.Session.Snapshot.State == RdpSessionState.Connected)
            {
                problem = "Cancel on the dialog still connected";
            }
            else
            {
                sentry.Answer = DialogSentry.Continue;
                LiveLabChecks.Enter($"s5 {label}: reconnecting to answer Continue", TimeSpan.FromSeconds(150));
                tab.ReconnectTarget!.ReconnectWithIdentity(null);
                LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Connected or RdpSessionState.Failed,
                    TimeSpan.FromSeconds(120));
                result.Note($"{label}: after Continue", tab.Session.Snapshot.State);
            }
        }
        result.Note($"{label}: dialogs", sentry.Describe());
        result.Note($"{label}: control dialog events (OnAuthenticationWarningDisplayed)", dialogEvents);
        if (tab.Session.Snapshot.State != RdpSessionState.Connected)
        {
            return problem ?? $"didn't connect: {DescribeUnconnected(tab.Session)}; raw events {lab.RawEvents(tab)}";
        }
        LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
        dynamic client = Ocx(tab.Session)!;
        var readBack = $"clipboard {ReadSetting(() => (object)client.AdvancedSettings9.RedirectClipboard)}, " +
                       $"drives {ReadSetting(() => (object)client.AdvancedSettings9.RedirectDrives)}, " +
                       $"printers {ReadSetting(() => (object)client.AdvancedSettings9.RedirectPrinters)}, " +
                       $"microphone {ReadSetting(() => (object)client.AdvancedSettings9.AudioCaptureRedirectionMode)}";
        result.Note($"{label}: control settings", readBack);
        result.Note($"{label}: extended RedirectionWarningDialogVersion",
            ReadSetting(() => RdpExtendedSettings.GetUInt32(Ocx(tab.Session)!, "RedirectionWarningDialogVersion")));
        result.Note($"{label}: keyboard once connected", DescribeKeyboard(lab.Window, tab.Session));
        Lab.Screenshot(lab.Window, folder, $"s5-{label}-connected.png");
        if (resources is not null && readBack != "clipboard False, drives False, printers False, microphone False")
        {
            problem ??= $"a requested block didn't read back off ({readBack})";
        }
        return problem;
    }

    // ------------------------------------------------------------------------------------------------------------
    // L2 S6 and R1-D4, in two rounds on one connection: RDCM's Full screen command with keyboard focus in the session
    // (the R1-D4 path: no click in RDCM's UI before entering, as for Go to… or Start in full screen), then a click on the
    // tab's Full screen button. Each time the control's full-screen window must be the foreground window; Ctrl+Alt+Break is
    // injected and recorded (with KeyboardHookMode 2 the control's full screen doesn't act on injected keys, in the bare
    // control too: s6-bare); the connection bar's Restore leaves; same tab without reconnecting, RDCM active again with
    // keyboard focus in the session, and Ctrl+Alt+Left then reaches RDCM's connection list.
    // ------------------------------------------------------------------------------------------------------------

    private static void FullScreen(string folder, string host, string user, ScenarioResult result)
    {
        using var lab = Lab.Open(host, user);
        var tab = lab.Connect(result);
        if (tab is null)
        {
            return;
        }
        using var observer = new RawObserver(Ocx(tab.Session)!);
        result.Note("login", WaitForLogin(observer));
        result.Note("Break chord", SyntheticInput.DescribeBreak());
        var states = new List<RdpSessionState>();
        tab.Session.SessionChanged += snapshot => states.Add(snapshot.State);
        var generation = tab.Session.ControlGeneration;
        var problems = new List<string>();
        var exits = new List<string>();
        foreach (var byButton in new[] { false, true })
        {
            if (FullScreenRound(lab.Window, tab, observer, folder, byButton, result, out var leftBy) is { } problem)
            {
                problems.Add(problem);
            }
            exits.Add(leftBy ?? "no user exit");
        }
        var stayed = tab.Session.Snapshot.State == RdpSessionState.Connected && !states.Contains(RdpSessionState.Connecting) &&
                     tab.Session.ControlGeneration == generation;
        result.Note("states while in and out of full screen", string.Join(",", states));
        result.Note("OnEnter/OnLeaveFullScreenMode", $"{observer.EnteredEntries}/{observer.LeftEntries}");
        result.Note("same control generation", tab.Session.ControlGeneration == generation);
        if (problems.Count == 0 && stayed)
        {
            result.Pass($"entered through RDPlex's command and its Full screen button with the full-screen window in the foreground, left by " +
                        $"{string.Join(" and ", exits.Distinct())}, same tab without reconnecting, RDPlex active with keyboard focus in the " +
                        "session, Ctrl+Alt+Left then reached RDPlex (synthetic input; injected Ctrl+Alt+Break recorded, see s6-bare)");
        }
        else
        {
            result.Fail($"{string.Join("; ", problems)}{(stayed ? "" : "; the session reconnected or ended")}");
        }
    }

    /// <summary>One S6 round; null when it met every expectation, otherwise what didn't.</summary>
    private static string? FullScreenRound(MainWindow window, WorkspaceTab tab, RawObserver observer, string folder, bool byButton,
        ScenarioResult result, out string? leftBy)
    {
        var label = byButton ? "button: " : "command: ";
        var mainHandle = new WindowInteropHelper(window).Handle;
        dynamic client = Ocx(tab.Session)!;
        bool InFullScreen() => tab.Session.IsFullScreen && ReadSetting(() => (object)client.FullScreen) == "True";
        bool Left() => !tab.Session.IsFullScreen && ReadSetting(() => (object)client.FullScreen) == "False";
        string Describe() => $"{DescribeKeyboard(window, tab.Session)}; RDPlex active {window.IsActive}";
        leftBy = null;

        LiveLabChecks.Enter($"s6 {label}entering full screen", TimeSpan.FromSeconds(50));
        ClickSession(window, tab);
        LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
        result.Note($"{label}before entering", Describe());
        if (byButton)
        {
            var button = tab.View!.FullScreenButton;
            var centre = button.PointToScreen(new System.Windows.Point(button.ActualWidth / 2, button.ActualHeight / 2));
            SyntheticInput.ClickAt((int)centre.X, (int)centre.Y);
        }
        else
        {
            typeof(MainWindow).GetMethod("EnterFullScreen", NonPublicInstance)!.Invoke(window, [tab]);
        }
        if (!LiveLabChecks.PumpUntil(InFullScreen, TimeSpan.FromSeconds(20)))
        {
            return $"{label}full screen wasn't entered";
        }
        LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
        var (foregroundAfterEntering, _, focusAfterEntering) = Win.KeyboardState();
        var fullScreenWindowForeground = foregroundAfterEntering != mainHandle &&
                                         Win.ProcessTopLevel(visibleOnly: true).Contains(foregroundAfterEntering) &&
                                         Win.Root(focusAfterEntering) == foregroundAfterEntering;
        result.Note($"{label}after entering", Describe());
        if (!byButton)
        {
            result.Note("own windows after entering", Win.Summary(mainHandle));
            if (foregroundAfterEntering != mainHandle && foregroundAfterEntering != IntPtr.Zero)
            {
                LiveLabChecks.ScreenshotOf(foregroundAfterEntering, folder, "s6-full-screen.png");
            }
        }

        LiveLabChecks.Enter($"s6 {label}injected Ctrl+Alt+Break", TimeSpan.FromSeconds(30));
        var before = Describe();
        SyntheticInput.Chord(Keys.Control, Keys.Alt, Keys.Cancel);
        leftBy = LiveLabChecks.PumpUntil(Left, TimeSpan.FromSeconds(10)) ? "injected Ctrl+Alt+Break" : null;
        result.Note($"{label}injected Ctrl+Alt+Break", $"{(leftBy is null ? "stayed full screen" : "left full screen")}; keyboard before: {before}");
        if (leftBy is null)
        {
            LiveLabChecks.Enter($"s6 {label}the connection bar's Restore", TimeSpan.FromSeconds(50));
            var (restore, names) = FindConnectionBarButton(mainHandle, "Restore");
            result.Note($"{label}connection bar buttons", names);
            if (restore is { } point)
            {
                SyntheticInput.ClickAt(point.X, point.Y);
                leftBy = LiveLabChecks.PumpUntil(Left, TimeSpan.FromSeconds(15)) ? "a click on the connection bar's Restore" : null;
            }
        }
        if (leftBy is null)
        {
            LiveLabChecks.Enter($"s6 {label}leaving through RDPlex (cleanup)", TimeSpan.FromSeconds(30));
            (typeof(EmbeddedRdpControl).GetField("_fullScreen", NonPublicInstance)!.GetValue(tab.Session) as SessionFullScreen)?.RequestExit();
            result.Note($"{label}cleanup", $"left through RDPlex's own request, not a user exit: {LiveLabChecks.PumpUntil(Left, TimeSpan.FromSeconds(15))}");
        }
        LiveLabChecks.Pump(TimeSpan.FromMilliseconds(500));
        result.Note($"{label}0.5 s after leaving", Describe());
        LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
        var foreground = GetForegroundWindow() == mainHandle;
        var active = window.IsActive;
        var keyboardInSession = SessionHasKeyboard(tab.Session);
        result.Note($"{label}left by", leftBy ?? "no user exit");
        result.Note($"{label}3.5 s after leaving", Describe());
        if (byButton)
        {
            Lab.Screenshot(window, folder, "s6-after-exit.png");
        }

        LiveLabChecks.Enter($"s6 {label}Ctrl+Alt+Left after returning", TimeSpan.FromSeconds(30));
        var releases = observer.FocusEntries;
        SyntheticInput.Chord(Keys.Control, Keys.Alt, Keys.Left);
        var released = LiveLabChecks.PumpUntil(() => !SessionHasKeyboard(tab.Session) && Keyboard.FocusedElement is System.Windows.Controls.ListBoxItem,
            TimeSpan.FromSeconds(5));
        result.Note($"{label}Ctrl+Alt+Left after returning", $"{(released ? "keyboard in RDPlex's connection list" : "keyboard didn't reach RDPlex")}; " +
                                                             $"OnFocusReleased +{observer.FocusEntries - releases}; {Describe()}");
        // From Windows 11 22H2 the keys go to the remote computer unless the setting is on (O1).
        var leaves = EmbeddedRdpControl.ArrowKeysAlwaysLeave || tab.Session.ArrowKeysLeaveSession;
        return fullScreenWindowForeground && leftBy is not null && foreground && active && keyboardInSession && released == leaves ? null
            : $"{label}full-screen window foreground {fullScreenWindowForeground}, left by {leftBy ?? "no user exit"}, RDPlex foreground " +
              $"{foreground} and active {active}, keyboard in the session {keyboardInSession}, Ctrl+Alt+Left reached RDPlex {released} (expected {leaves})";
    }

    /// <summary>
    /// The centre of the full-screen connection bar's button whose name contains <paramref name="name"/>, and every button
    /// name. The bar belongs to this UI thread, so UI Automation runs on another thread while this one pumps.
    /// </summary>
    private static (System.Drawing.Point? Centre, string Names) FindConnectionBarButton(IntPtr main, string name)
    {
        var bar = Win.ProcessTopLevel(visibleOnly: true).FirstOrDefault(window => window != main && Win.ClassOf(window) == "BBarWindowClass");
        if (bar == IntPtr.Zero)
        {
            return (null, "no connection bar window");
        }
        var search = Task.Run(() => AutomationElement.FromHandle(bar)
            .FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))
            .Cast<AutomationElement>().Select(button => (button.Current.Name, button.Current.BoundingRectangle)).ToList());
        LiveLabChecks.PumpUntil(() => search.IsCompleted, TimeSpan.FromSeconds(15));
        if (!search.IsCompletedSuccessfully)
        {
            return (null, search.IsCompleted ? $"UI Automation failed ({search.Exception?.InnerException?.GetType().Name})" : "UI Automation didn't answer");
        }
        var buttons = search.Result;
        var names = buttons.Count == 0 ? "none" : string.Join("/", buttons.Select(button => $"'{button.Name}'"));
        var match = buttons.FirstOrDefault(button => button.Name?.Contains(name, StringComparison.OrdinalIgnoreCase) == true &&
                                                     !button.BoundingRectangle.IsEmpty);
        if (match.Name is null)
        {
            return (null, names);
        }
        var rect = match.BoundingRectangle;
        return (new System.Drawing.Point((int)(rect.X + rect.Width / 2), (int)(rect.Y + rect.Height / 2)), names);
    }

    private const string BreakNoClick = "straight after entering (no click)";
    private const string BreakAfterClick = "after a click on the full-screen session";
    private const string BreakAfterHarnessFocus = "after the harness focused the control's input window (diagnostic, not a user path)";

    /// <summary>Injects Ctrl+Alt+Break after each preparation in turn until the control leaves full screen; the route that worked, or null.</summary>
    private static string? TryLeaveWithBreak(ScenarioResult result, string label, Func<bool> left, Func<string> describe,
        (string Route, Action Prepare)[] attempts)
    {
        foreach (var (route, prepare) in attempts)
        {
            LiveLabChecks.Enter($"{label}Ctrl+Alt+Break {route}", TimeSpan.FromSeconds(40));
            prepare();
            var before = describe();
            SyntheticInput.Chord(Keys.Control, Keys.Alt, Keys.Cancel);
            var done = LiveLabChecks.PumpUntil(left, TimeSpan.FromSeconds(10));
            result.Note($"{label}Ctrl+Alt+Break {route}", $"{(done ? "left full screen" : "stayed full screen")}; keyboard before: {before}");
            if (done)
            {
                return route;
            }
        }
        return null;
    }

    /// <summary>
    /// Diagnostic only: gives keyboard focus to the Remote Desktop control's input window outside RDCM's main window (the
    /// full-screen one), as Windows would after a click. Returns what it found and did.
    /// </summary>
    private static string FocusInputWindow(IntPtr mainHandle)
    {
        var input = Win.ProcessTopLevel(visibleOnly: true)
            .Where(top => top != mainHandle)
            .SelectMany(top => Win.Children(top).Prepend(top))
            .FirstOrDefault(window => Win.ClassOf(window).Contains("IHWindow", StringComparison.OrdinalIgnoreCase));
        if (input == IntPtr.Zero)
        {
            return "no input window (IHWindowClass) outside RDPlex's main window";
        }
        var root = Win.Root(input);
        var foreground = SetForegroundWindow(root);
        var target = GetWindowThreadProcessId(input, out _);
        var current = GetCurrentThreadId();
        var attached = target != current && AttachThreadInput(current, target, true);
        SetFocus(input);
        if (attached)
        {
            AttachThreadInput(current, target, false);
        }
        LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
        return $"{Win.ClassOf(input)} in {Win.ClassOf(root)}: SetForegroundWindow {foreground}, input thread {(target == current ? "is the UI thread" : "attached")}";
    }

    // ------------------------------------------------------------------------------------------------------------
    // R1-D4 control: the bare Remote Desktop control (no RDCM code) in a plain form, KeyboardHookMode 2 (RDCM's) and 0.
    // Ctrl+Alt+Break in windowed mode (the control's own hotkey), then FullScreen = true as RDCM's command sets it, with
    // the same three leave attempts and the same foreground and focus trace.
    // ------------------------------------------------------------------------------------------------------------

    private static void FullScreenBareControl(string host, string user, ScenarioResult result)
    {
        result.Note("Break chord", SyntheticInput.DescribeBreak());
        var incomplete = new List<int>();
        foreach (var mode in new[] { 2, 0 })
        {
            var label = $"mode {mode}: ";
            LiveLabChecks.Enter($"s6-bare: mode {mode} connecting", TimeSpan.FromSeconds(60));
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
            using var observer = new RawObserver(control.GetOcx()!);
            client.Connect();
            if (!LiveLabChecks.PumpUntil(() => observer.ConnectedEntries > 0 || observer.DisconnectedEntries > 0, TimeSpan.FromSeconds(60)) ||
                observer.ConnectedEntries == 0)
            {
                result.Note($"{label}connect", $"didn't connect (disconnect reasons {string.Join("/", observer.DisconnectReasons)})");
                incomplete.Add(mode);
                continue;
            }
            var login = WaitForLogin(observer);
            result.Note($"{label}login", login);
            if (!login.StartsWith("OnLoginComplete")) incomplete.Add(mode);
            var formHandle = form.Handle;
            var controlHandle = control.Handle;
            bool Left() => ReadSetting(() => (object)client.FullScreen) == "False";
            string Describe() => DescribeKeyboard(formHandle, controlHandle);
            void LeaveIfStill()
            {
                if (!Left())
                {
                    client.FullScreen = false;
                    LiveLabChecks.PumpUntil(Left, TimeSpan.FromSeconds(10));
                }
            }
            (string, Action)[] Attempts() =>
            [
                (BreakNoClick, () => { }),
                (BreakAfterClick, () => { SyntheticInput.ClickScreenCenter(); LiveLabChecks.Pump(TimeSpan.FromSeconds(2)); }),
                (BreakAfterHarnessFocus, () => result.Note($"{label}harness focus", FocusInputWindow(formHandle)))
            ];

            // The control's own hotkey in windowed mode (HotKeyFullScreen, Ctrl+Alt+Break by default).
            LiveLabChecks.Enter($"s6-bare: mode {mode} windowed Ctrl+Alt+Break", TimeSpan.FromSeconds(40));
            form.Activate();
            SyntheticInput.ClickCenterOf(controlHandle);
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
            var keyboardBefore = Describe();
            var enteredBefore = observer.EnteredEntries;
            SyntheticInput.Chord(Keys.Control, Keys.Alt, Keys.Cancel);
            var byHotkey = LiveLabChecks.PumpUntil(() => observer.EnteredEntries > enteredBefore, TimeSpan.FromSeconds(8));
            result.Note($"{label}windowed Ctrl+Alt+Break", $"{(byHotkey ? "entered full screen" : "stayed windowed")}; keyboard before: {keyboardBefore}");
            if (byHotkey)
            {
                LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
                result.Note($"{label}after the hotkey entered", Describe());
                result.Note($"{label}hotkey: left with", TryLeaveWithBreak(result, $"{label}hotkey: ", Left, Describe, Attempts()) ?? "nothing");
                LeaveIfStill();
            }

            // FullScreen = true, as RDCM's Full screen command sets it.
            LiveLabChecks.Enter($"s6-bare: mode {mode} FullScreen = true", TimeSpan.FromSeconds(40));
            form.Activate();
            SyntheticInput.ClickCenterOf(controlHandle);
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
            enteredBefore = observer.EnteredEntries;
            client.FullScreen = true;
            var entered = LiveLabChecks.PumpUntil(() => observer.EnteredEntries > enteredBefore || ReadSetting(() => (object)client.FullScreen) == "True",
                TimeSpan.FromSeconds(15));
            LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
            result.Note($"{label}after FullScreen = true", $"entered {entered}; {Describe()}");
            result.Note($"{label}own windows after FullScreen = true", Win.Summary(formHandle));
            if (entered)
            {
                result.Note($"{label}property: left with", TryLeaveWithBreak(result, $"{label}property: ", Left, Describe, Attempts()) ?? "nothing");
                LeaveIfStill();
                LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
                result.Note($"{label}after leaving", $"{Describe()}; OnEnter/OnLeaveFullScreenMode {observer.EnteredEntries}/{observer.LeftEntries}");
            }

            LiveLabChecks.Enter($"s6-bare: mode {mode} disconnecting", TimeSpan.FromSeconds(60));
            client.Disconnect();
            LiveLabChecks.PumpUntil(() => observer.DisconnectedEntries > 0, TimeSpan.FromSeconds(30));
            form.Close();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
        }
        if (incomplete.Count == 0) result.Pass("recorded (synthetic keys)");
        else result.Fail($"KeyboardHookMode {string.Join(", ", incomplete)} didn't connect or sign in");
    }

    // ------------------------------------------------------------------------------------------------------------
    // L2 S11: keys typed into a connected session belong to the remote computer; RDCM's shortcuts never fire from the
    // session surface (UI-UX-DESIGN constraint 4, TD-09's airspace rules). The same shortcuts act once the keyboard is
    // back in RDCM's own window.
    // ------------------------------------------------------------------------------------------------------------

    private static void KeyboardRouting(string folder, string host, string user, ScenarioResult result)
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
        var window = lab.Window;
        var sidebar = (FrameworkElement)window.FindName("ProfileSidebar");
        var search = (UIElement)window.FindName("SearchBox");
        var paletteField = typeof(MainWindow).GetField("_palette", NonPublicInstance)!;
        Window? Palette() => paletteField.GetValue(window) as Window;
        string State() => $"sidebar {sidebar.Visibility}, Go to… {(Palette() is null ? "closed" : "open")}, search box focused {search.IsKeyboardFocused}";

        LiveLabChecks.Enter("s11: keyboard into the session", TimeSpan.FromSeconds(30));
        ClickSession(window, tab);
        LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
        var inSession = SessionHasKeyboard(tab.Session);
        result.Note("keyboard in the session", $"{inSession}; {DescribeKeyboard(window, tab.Session)}");
        var baseline = State();
        var leaked = new List<string>();
        foreach (var (name, keys) in new (string, Keys[])[]
                 {
                     ("Ctrl+B", [Keys.Control, Keys.B]), ("Ctrl+Shift+P", [Keys.Control, Keys.Shift, Keys.P]), ("Ctrl+F", [Keys.Control, Keys.F])
                 })
        {
            LiveLabChecks.Enter($"s11: {name} in the session", TimeSpan.FromSeconds(30));
            SyntheticInput.Chord(keys);
            LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
            var after = State();
            result.Note($"{name} typed in the session", after == baseline ? "RDPlex didn't act" : $"RDPlex acted: {after}");
            if (after == baseline)
            {
                continue;
            }
            leaked.Add(name);
            Palette()?.Close();
            typeof(MainWindow).GetMethod("SetSidebarCollapsed", NonPublicInstance)!.Invoke(window, [false]);
            ClickSession(window, tab);
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
        }
        result.Note("keyboard still in the session", SessionHasKeyboard(tab.Session));

        LiveLabChecks.Enter("s11: keyboard back to RDPlex", TimeSpan.FromSeconds(30));
        SyntheticInput.Chord(Keys.Control, Keys.Alt, Keys.Left);
        var route = "Ctrl+Alt+Left (focus release)";
        var released = LiveLabChecks.PumpUntil(() => !SessionHasKeyboard(tab.Session) && Keyboard.FocusedElement is not null, TimeSpan.FromSeconds(4));
        if (!released && tab.View is { } view)
        {
            route = "a click on Release keyboard";
            var centre = view.AppControlsButton.PointToScreen(new System.Windows.Point(view.AppControlsButton.ActualWidth / 2, view.AppControlsButton.ActualHeight / 2));
            SyntheticInput.ClickAt((int)centre.X, (int)centre.Y);
            released = LiveLabChecks.PumpUntil(() => !SessionHasKeyboard(tab.Session) && Keyboard.FocusedElement is not null, TimeSpan.FromSeconds(4));
        }
        result.Note("keyboard back in RDPlex", $"{released} through {route}; {DescribeKeyboard(window, tab.Session)}");

        LiveLabChecks.Enter("s11: shortcuts in RDPlex", TimeSpan.FromSeconds(40));
        SyntheticInput.Chord(Keys.Control, Keys.F);
        var searchFocused = LiveLabChecks.PumpUntil(() => search.IsKeyboardFocused, TimeSpan.FromSeconds(3));
        result.Note("Ctrl+F in RDPlex", searchFocused ? "search box focused" : $"no effect ({State()})");
        SyntheticInput.Chord(Keys.Control, Keys.Shift, Keys.P);
        var paletteOpened = LiveLabChecks.PumpUntil(() => Palette() is not null, TimeSpan.FromSeconds(3));
        result.Note("Ctrl+Shift+P in RDPlex", paletteOpened ? "Go to… opened" : $"no effect ({State()})");
        if (paletteOpened)
        {
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
            Lab.Screenshot(window, folder, "s11-go-to.png");
            SyntheticInput.Chord(Keys.Escape);
            var closed = LiveLabChecks.PumpUntil(() => Palette() is null, TimeSpan.FromSeconds(3));
            if (!closed) Palette()?.Close();
            result.Note("Esc in Go to…", closed ? "closed" : "still open, closed by the harness");
        }
        var connected = tab.Session.Snapshot.State == RdpSessionState.Connected;
        if (inSession && leaked.Count == 0 && released && searchFocused && paletteOpened && connected)
        {
            result.Pass("Ctrl+B, Ctrl+Shift+P and Ctrl+F typed in the session left RDPlex alone; back in RDPlex, Ctrl+F and Ctrl+Shift+P acted (synthetic keys)");
        }
        else
        {
            result.Fail($"keyboard in the session {inSession}, RDPlex acted on {(leaked.Count == 0 ? "none" : string.Join(", ", leaked))}, " +
                        $"released {released}, Ctrl+F {searchFocused}, Ctrl+Shift+P {paletteOpened}, still connected {connected}");
        }
    }

    private static bool SessionHasKeyboard(EmbeddedRdpControl session) => Win.IsInside(session.Handle, Win.KeyboardState().Focus);

    // ------------------------------------------------------------------------------------------------------------
    // L2 S19: RDCM.exe --connect <id> from a second process opens a live tab in the RDCM.exe that is already running, and
    // an unknown identifier opens nothing. RDCM has no data-folder override, so for this scenario only the runner's own
    // Local AppData known folder points at a new temporary folder (User Shell Folders, restored afterwards); a new process
    // must resolve it there before RDCM.exe starts. The first RDCM.exe is read through UI Automation.
    // ------------------------------------------------------------------------------------------------------------

    private static void ConnectFromSecondProcess(string folder, string host, string user, ScenarioResult result)
    {
        // The redirect changes the signed-in user's Local AppData folder for every program started meanwhile: acceptable only
        // on a disposable runner, never on a person's PC (the test-server route included).
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
        {
            result.Fail("BLOCKED: s19 isolates RDPlex's data folder by redirecting this user's Local AppData folder, so it runs only on a " +
                        "disposable GitHub-hosted runner");
            return;
        }
        var exe = Path.Combine(AppContext.BaseDirectory, "RDPlex.exe");
        if (!File.Exists(exe))
        {
            result.Fail("RDPlex.exe isn't next to the checks");
            return;
        }
        var ownData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RDCM");
        var ownBefore = Fingerprint(ownData);
        var root = Directory.CreateTempSubdirectory("rdcm-s19-");
        var localAppData = Directory.CreateDirectory(Path.Combine(root.FullName, "LocalAppData")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(localAppData, "RDCM")).FullName;
        var profile = new ConnectionProfile { Name = "Lab desktop", Host = host, Port = 3389, Username = user, Group = "Lab" };
        new ProfileStore(Path.Combine(data, "connections.json"), preserveUpgradeCheckpoint: false).Save([profile]);
        new AppSettingsStore(Path.Combine(data, "settings.json")).Save(new AppSettings { DiagnosticLogEnabled = true });
        Process? first = null;
        void StopFirst()
        {
            try
            {
                if (first is { HasExited: false }) first.Kill(entireProcessTree: true);
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        LiveLabChecks.OnStall(StopFirst);
        var redirect = new LocalAppDataRedirect(localAppData);
        try
        {
            var probe = ResolveLocalAppDataInNewProcess();
            var isolated = string.Equals(probe.TrimEnd('\\'), localAppData.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            result.Note("data folder", isolated
                ? "a new process resolves Local AppData to a new temporary folder (User Shell Folders, this runner only)"
                : $"not isolated, a new process resolved '{probe}'");
            if (!isolated)
            {
                result.Fail("RDPlex's data folder couldn't be isolated, so RDPlex.exe wasn't started");
                return;
            }

            LiveLabChecks.Enter("s19: starting RDPlex.exe", TimeSpan.FromSeconds(90));
            first = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory })!;
            var mainHandle = WaitForMainWindow(first, TimeSpan.FromSeconds(45));
            var app = mainHandle == IntPtr.Zero ? null : AutomationElement.FromHandle(mainHandle);
            var listed = app is not null &&
                         LiveLabChecks.PumpUntil(() => Named(app, ControlType.ListItem).Contains(profile.Name), TimeSpan.FromSeconds(30));
            result.Note("first RDPlex.exe", listed
                ? $"running; its list shows '{profile.Name}', which exists only in the temporary data folder"
                : "its window or the seeded connection didn't appear");
            if (!listed || app is null)
            {
                result.Fail("the first RDPlex.exe didn't show the temporary data folder's connection");
                return;
            }

            LiveLabChecks.Enter("s19: --connect from a second RDPlex.exe", TimeSpan.FromSeconds(180));
            var second = RunProcess(exe, "--connect", profile.Id.ToString("D"));
            result.Note("second RDPlex.exe --connect <id>", $"exit {second.Exit}");
            string? connectedTab = null;
            LiveLabChecks.PumpUntil(() => (connectedTab = Named(app, ControlType.TabItem)
                .FirstOrDefault(name => name.StartsWith($"{profile.Name} session tab", StringComparison.Ordinal) &&
                                        name.Contains(", Connected", StringComparison.Ordinal))) is not null, TimeSpan.FromSeconds(120));
            var tabs = SessionTabs(app);
            result.Note("tabs in the first RDPlex.exe", tabs.Count == 0 ? "none" : string.Join(" | ", tabs));
            var established = EstablishedRemoteDesktopConnections(first.Id);
            result.Note("established Remote Desktop connections of the first RDPlex.exe", established);
            result.Note("RDPlex.exe processes", Process.GetProcessesByName("RDPlex").Length);
            LiveLabChecks.ScreenshotOf(mainHandle, folder, "s19-connected.png");

            LiveLabChecks.Enter("s19: --connect with an unknown identifier", TimeSpan.FromSeconds(90));
            var unknown = RunProcess(exe, "--connect", Guid.NewGuid().ToString("D"));
            var refused = LiveLabChecks.PumpUntil(() => StatusText(app).Contains("no longer exists", StringComparison.Ordinal), TimeSpan.FromSeconds(10));
            var tabsAfter = SessionTabs(app);
            result.Note("unknown identifier", $"exit {unknown.Exit}; status '{StatusText(app)}'; session tabs {tabsAfter.Count}");

            var ownUnchanged = Fingerprint(ownData) == ownBefore;
            result.Note("the runner's own Local AppData\\RDCM during s19", ownUnchanged ? $"unchanged ({(ownBefore == "absent" ? "absent" : "present")})" : "changed");
            if (connectedTab is not null && second.Exit == 0 && established > 0 && tabs.Count == 1 && refused && tabsAfter.Count == 1 && ownUnchanged)
            {
                result.Pass("--connect from a second RDPlex.exe opened a connected tab in the running RDPlex.exe; an unknown identifier opened nothing");
            }
            else
            {
                result.Fail($"connected tab {connectedTab is not null}, second exit {second.Exit}, established {established}, tabs {tabs.Count}, " +
                            $"unknown refused {refused} (tabs after {tabsAfter.Count}), own data unchanged {ownUnchanged}");
            }
        }
        finally
        {
            StopFirst();
            first?.WaitForExit(10_000);
            LiveLabChecks.RemoveOnStall(StopFirst);
            redirect.Dispose();
            var restored = ResolveLocalAppDataInNewProcess();
            result.Note("Local AppData restored", !restored.StartsWith(root.FullName, StringComparison.OrdinalIgnoreCase) && restored.Length > 0);
            var log = Path.Combine(data, "Logs", DiagnosticLog.FileName);
            if (File.Exists(log))
            {
                File.Copy(log, Path.Combine(folder, "s19-rdcm-diagnostics.log"), overwrite: true);
            }
            try { root.Delete(recursive: true); } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string ResolveLocalAppDataInNewProcess() =>
        RunProcess("pwsh.exe", "-NoProfile", "-NonInteractive", "-Command", "[Environment]::GetFolderPath('LocalApplicationData')").Output.Trim();

    private static IntPtr WaitForMainWindow(Process process, TimeSpan timeout)
    {
        var handle = IntPtr.Zero;
        LiveLabChecks.PumpUntil(() =>
        {
            process.Refresh();
            handle = process.HasExited ? IntPtr.Zero : process.MainWindowHandle;
            return handle != IntPtr.Zero || process.HasExited;
        }, timeout);
        return handle;
    }

    private static List<string> Named(AutomationElement root, ControlType type)
    {
        try
        {
            return root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, type))
                .Cast<AutomationElement>().Select(element => element.Current.Name).ToList();
        }
        catch (Exception exception) when (exception is ElementNotAvailableException or COMException or InvalidOperationException)
        {
            return [];
        }
    }

    private static List<string> SessionTabs(AutomationElement root) =>
        Named(root, ControlType.TabItem).Where(name => name.Contains(" session tab", StringComparison.Ordinal)).ToList();

    private static string StatusText(AutomationElement root)
    {
        try
        {
            return root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "StatusText"))?
                .Current.Name ?? "";
        }
        catch (Exception exception) when (exception is ElementNotAvailableException or COMException or InvalidOperationException)
        {
            return "";
        }
    }

    /// <summary>TCP (IPv4 or IPv6) connections of <paramref name="processId"/> to a remote port 3389 in the ESTABLISHED state (netstat).</summary>
    private static int EstablishedRemoteDesktopConnections(int processId) =>
        RunProcess("netstat.exe", "-ano").Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Count(parts => parts is [_, _, var remote, "ESTABLISHED", var owner] && remote.EndsWith(":3389", StringComparison.Ordinal) &&
                            owner == processId.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Every file under <paramref name="folder"/> with its size and last write time, or "absent".</summary>
    private static string Fingerprint(string folder) => !Directory.Exists(folder) ? "absent" :
        string.Join("|", Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(file =>
        {
            var info = new FileInfo(file);
            return $"{Path.GetRelativePath(folder, file)}:{info.Length}:{info.LastWriteTimeUtc.Ticks}";
        }));

    /// <summary>Points the current user's Local AppData known folder at another folder until disposed (runner only).</summary>
    private sealed class LocalAppDataRedirect : IDisposable
    {
        private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";
        private const string ValueName = "Local AppData";
        private readonly object? _original;
        private readonly RegistryValueKind _kind;
        private readonly Action _restore;
        private bool _restored;

        public LocalAppDataRedirect(string folder)
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true) ??
                            throw new InvalidOperationException("The User Shell Folders key is missing.");
            _original = key.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            _kind = _original is null ? RegistryValueKind.ExpandString : key.GetValueKind(ValueName);
            _restore = Restore;
            LiveLabChecks.OnStall(_restore);
            key.SetValue(ValueName, folder, RegistryValueKind.ExpandString);
        }

        private void Restore()
        {
            if (_restored)
            {
                return;
            }
            _restored = true;
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
            if (_original is null) key?.DeleteValue(ValueName, throwOnMissingValue: false);
            else key?.SetValue(ValueName, _original, _kind);
        }

        public void Dispose()
        {
            Restore();
            LiveLabChecks.RemoveOnStall(_restore);
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // L8 G10: screenshots and video frames of a connected session in RDCM's window, with the fictional demo connections
    // and the runner's own throwaway session: find the connection, connect, failure (Remote Desktop Services stopped),
    // recovery (Check connection, Reconnect when available, the same tab reconnects). Frames go to frames/ for the video.
    // ------------------------------------------------------------------------------------------------------------

    private static void Showcase(string folder, string host, string user, ScenarioResult result)
    {
        var settings = new AppSettings { Appearance = "Dark", FavoriteProfileIds = [.. DemoMode.FavoriteIds] };
        using var lab = Lab.Open(host, user, name: "Lab Desktop", others: DemoMode.Profiles(), settings: settings);
        var window = lab.Window;
        var shots = new List<string>();
        void Shot(string name)
        {
            // Active, as a person using it would see it (net.exe and the stop and start can take the activation away).
            window.Activate();
            LiveLabChecks.Pump(TimeSpan.FromMilliseconds(600));
            Lab.Screenshot(window, folder, $"{name}.png");
            if (ToJpeg(folder, $"{name}.png")) shots.Add($"{name}.jpg");
        }
        var serviceStopped = false;
        void StartService()
        {
            if (serviceStopped) result.Note("service restart", RunTool("net.exe", "start TermService"));
            serviceStopped = false;
        }
        LiveLabChecks.OnStall(StartService);
        var connected = false;
        var failed = false;
        var back = false;
        try
        {
            using var recorder = new FrameRecorder(window, Path.Combine(folder, "frames"), TimeSpan.FromMilliseconds(500));
            LiveLabChecks.Enter("g10: finding the connection", TimeSpan.FromSeconds(60));
            LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
            Shot("g10-overview-dark");
            var search = (FrameworkElement)window.FindName("SearchBox");
            var centre = search.PointToScreen(new System.Windows.Point(search.ActualWidth / 2, search.ActualHeight / 2));
            SyntheticInput.ClickAt((int)centre.X, (int)centre.Y);
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
            foreach (var letter in "lab")
            {
                SyntheticInput.Chord((Keys)char.ToUpperInvariant(letter));
                LiveLabChecks.Pump(TimeSpan.FromMilliseconds(350));
            }
            LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
            Shot("g10-find-dark");
            var list = (System.Windows.Controls.ListBox)window.FindName("ConnectionsList");
            list.SelectedItem = window.Profiles.Single(profile => profile.Id == lab.ProfileId);
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1));

            LiveLabChecks.Enter("g10: connecting", TimeSpan.FromSeconds(200));
            SyntheticInput.Chord(Keys.Control, Keys.Return);
            var byKeys = LiveLabChecks.PumpUntil(() => window.Tabs.Count == 1, TimeSpan.FromSeconds(4));
            result.Note("connect", byKeys ? "Ctrl+Enter in the search box" : "OpenTab (harness), Ctrl+Enter opened nothing");
            var tab = window.Tabs.SingleOrDefault() ?? lab.OpenTab();
            if (tab is null)
            {
                result.Fail("no tab opened");
                return;
            }
            LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Connected or RdpSessionState.Failed
                or RdpSessionState.Disconnected, TimeSpan.FromSeconds(120));
            connected = tab.Session.Snapshot.State == RdpSessionState.Connected;
            if (!connected)
            {
                result.Fail($"didn't connect: {tab.Session.Snapshot.State} ({tab.Session.Snapshot.EndReason})");
                return;
            }
            using (var observer = new RawObserver(Ocx(tab.Session)!))
            {
                result.Note("login", WaitForLogin(observer));
            }
            // The whole grouped list beside the live session, as after a search is cleared.
            ((System.Windows.Controls.TextBox)window.FindName("SearchBox")).Clear();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(12));
            Shot("g10-connected-dark");

            LiveLabChecks.Enter("g10: Remote Desktop Services stopped", TimeSpan.FromSeconds(240));
            serviceStopped = true;
            result.Note("stop", RunToolPumping("net.exe", "stop TermService /y"));
            LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Failed or RdpSessionState.Disconnected, TimeSpan.FromSeconds(90));
            LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
            Shot("g10-ended-dark");
            tab.ReconnectTarget!.ReconnectWithIdentity(null);
            failed = LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State == RdpSessionState.Failed, TimeSpan.FromSeconds(90));
            LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
            Shot("g10-failed-dark");
            Press(tab.View!.CheckConnectionButton);
            LiveLabChecks.Pump(TimeSpan.FromSeconds(6));
            Shot("g10-checked-dark");
            Press(tab.View.WaitSwitch);
            LiveLabChecks.Pump(TimeSpan.FromSeconds(6));
            Shot("g10-waiting-dark");

            LiveLabChecks.Enter("g10: Remote Desktop Services back", TimeSpan.FromSeconds(240));
            result.Note("start", RunToolPumping("net.exe", "start TermService"));
            serviceStopped = false;
            back = LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State == RdpSessionState.Connected, TimeSpan.FromSeconds(150));
            LiveLabChecks.Pump(TimeSpan.FromSeconds(10));
            Shot("g10-reconnected-dark");
            LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
            result.Note("tab", $"{(window.Tabs.Count == 1 && ReferenceEquals(window.Tabs[0], tab) ? "same tab" : "tab changed")}, state {tab.Session.Snapshot.State}");
            result.Note("video frames", recorder.Frames);
        }
        finally
        {
            StartService();
            LiveLabChecks.RemoveOnStall(StartService);
        }
        typeof(MainWindow).GetMethod("SetAppearance", NonPublicInstance)!.Invoke(window, ["Light"]);
        LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
        Shot("g10-connected-light");
        result.Note("screenshots", string.Join(", ", shots));
        if (connected && failed && back)
        {
            result.Pass("found, connected, failed with Remote Desktop Services stopped, reconnected in the same tab when it came back");
        }
        else
        {
            result.Fail($"connected {connected}, failed while stopped {failed}, reconnected {back}");
        }
    }

    private static void Press(System.Windows.Controls.Primitives.ButtonBase button)
    {
        try
        {
            var peer = UIElementAutomationPeer.CreatePeerForElement(button);
            if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke) invoke.Invoke();
            // Through the dispatcher, as Windows calls it: what the switch starts comes back to the UI's thread only then.
            else if (peer.GetPattern(PatternInterface.Toggle) is IToggleProvider toggle) button.Dispatcher.Invoke(toggle.Toggle);
        }
        catch (ElementNotEnabledException)
        {
            // Recorded by the screenshot: the button wasn't available.
        }
    }

    /// <summary>A JPEG (quality 90) next to a PNG the harness wrote; false when there was no PNG.</summary>
    private static bool ToJpeg(string folder, string png)
    {
        var source = Path.Combine(folder, png);
        if (!File.Exists(source))
        {
            return false;
        }
        using var image = System.Drawing.Image.FromFile(source);
        var codec = System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders()
            .First(encoder => encoder.FormatID == System.Drawing.Imaging.ImageFormat.Jpeg.Guid);
        using var parameters = new System.Drawing.Imaging.EncoderParameters(1);
        parameters.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 90L);
        image.Save(Path.ChangeExtension(source, ".jpg"), codec, parameters);
        return true;
    }

    /// <summary>Captures RDCM's window every <c>interval</c> on its own thread into frame-00001.png and so on, until disposed.</summary>
    private sealed class FrameRecorder : IDisposable
    {
        private readonly IntPtr _window;
        private readonly string _folder;
        private readonly TimeSpan _interval;
        private readonly Thread _thread;
        private volatile bool _stop;
        private int _frames;

        public FrameRecorder(Window window, string folder, TimeSpan interval)
        {
            _window = new WindowInteropHelper(window).Handle;
            _folder = Directory.CreateDirectory(folder).FullName;
            _interval = interval;
            _thread = new Thread(Record) { IsBackground = true, Name = "G10 frame recorder" };
            _thread.Start();
        }

        public int Frames => Volatile.Read(ref _frames);

        private void Record()
        {
            var clock = Stopwatch.StartNew();
            var next = TimeSpan.Zero;
            while (!_stop)
            {
                if (LiveLabChecks.ScreenshotOf(_window, _folder, $"frame-{Frames + 1:00000}.png") is not null)
                {
                    Interlocked.Increment(ref _frames);
                }
                next += _interval;
                var wait = next - clock.Elapsed;
                if (wait > TimeSpan.Zero) Thread.Sleep(wait);
            }
        }

        public void Dispose()
        {
            _stop = true;
            _thread.Join(TimeSpan.FromSeconds(5));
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
        result.Note("RDPlex logged 1024 × 768 from the host", reported);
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
    // B8: a profile's Windows key choice reaches the control before connecting, and again when the tab reconnects.
    // ------------------------------------------------------------------------------------------------------------

    private static void WindowsKeys(string host, string user, ScenarioResult result)
    {
        using var lab = Lab.Open(host, user, new ProfileDisplay { WindowsKeys = WindowsKeyTarget.Local });
        var tab = lab.Connect(result);
        if (tab is null)
        {
            return;
        }
        dynamic client = Ocx(tab.Session)!;
        var first = ReadSetting(() => (object)client.SecuredSettings2.KeyboardHookMode);
        result.Note("KeyboardHookMode", first);
        LiveLabChecks.Enter("b8: reconnecting", TimeSpan.FromSeconds(150));
        tab.Session.DisconnectSession();
        LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Disconnected or RdpSessionState.Failed, TimeSpan.FromSeconds(60));
        tab.ReconnectTarget!.ReconnectWithIdentity(null);
        if (!LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State == RdpSessionState.Connected, TimeSpan.FromSeconds(90)))
        {
            result.Fail($"reconnect didn't reach Connected ({tab.Session.Snapshot.State})");
            return;
        }
        client = Ocx(tab.Session)!;
        var again = ReadSetting(() => (object)client.SecuredSettings2.KeyboardHookMode);
        result.Note("KeyboardHookMode after reconnect", again);
        if (first == "0" && again == "0")
        {
            result.Pass("On this computer reached the control as KeyboardHookMode 0, before and after a reconnect");
        }
        else
        {
            result.Fail($"KeyboardHookMode {first}, after reconnect {again}");
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // B3: a connection set to All monitors connects with UseMultimon on, before and after a reconnect, and stays in its tab.
    // Full screen moves the control into RDCM's spanning window: across every monitor when the host gives the session all
    // of them (as many remote monitors as local ones), else on the monitor the host gave or RDCM's. Leaving puts the control
    // back in its tab, fitted to it when the host takes display updates. Geometry and counts only: no screenshot, no remote
    // content.
    // ------------------------------------------------------------------------------------------------------------

    // IMsRdpClientNonScriptable5's remote monitor answers, read as RDCM reads them; null when the control can't tell yet.
    private static uint? RemoteMonitorCount(object control)
    {
        try
        {
            ((IMsRdpClientNonScriptable5)control).GetRemoteMonitorCount(out var count);
            return count;
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException)
        {
            return null;
        }
    }

    private static string RemoteLayout(object control)
    {
        try
        {
            var monitors = (IMsRdpClientNonScriptable5)control;
            monitors.GetRemoteMonitorsBoundingBox(out var left, out var top, out var right, out var bottom);
            monitors.GetRemoteMonitorLayoutMatchesLocal(out var matches);
            return $"monitors {RemoteMonitorCount(control)?.ToString() ?? "?"}; bounding box {left},{top} to {right},{bottom}; matches local {matches}";
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException)
        {
            return $"unavailable (0x{exception.HResult:X8})";
        }
    }

    private static void AllMonitors(string host, string user, ScenarioResult result)
    {
        using var lab = Lab.Open(host, user, new ProfileDisplay { Monitors = FullScreenMonitors.All });
        var tab = lab.Connect(result);
        if (tab is null)
        {
            return;
        }
        // A host that hands the client over (GNOME Remote Login) does so just after the first connection: let it settle,
        // with the one display update that fits the session to its tab. The timeline records only changes.
        using var observer = new RawObserver(Ocx(tab.Session)!);
        dynamic watched = Ocx(tab.Session)!;
        var timeline = new List<string>();
        var clock = Stopwatch.StartNew();
        var last = "";
        void Sample(TimeSpan length)
        {
            var until = clock.Elapsed + length;
            while (clock.Elapsed < until)
            {
                var now = $"FullScreen {ReadSetting(() => (object)watched.FullScreen)}, remote monitors {RemoteMonitorCount(Ocx(tab.Session)!)?.ToString() ?? "?"}";
                if (now != last)
                {
                    timeline.Add($"{clock.Elapsed.TotalSeconds:0.0} s {now}");
                    last = now;
                }
                LiveLabChecks.Pump(TimeSpan.FromMilliseconds(250));
            }
        }
        Sample(TimeSpan.FromSeconds(10));
        result.Note("timeline after connecting", string.Join("; ", timeline));
        if (tab.Session.Snapshot.State != RdpSessionState.Connected)
        {
            result.Fail($"didn't stay connected ({tab.Session.Snapshot.State})");
            return;
        }
        bool UseMultimon()
        {
            ((IMsRdpClientNonScriptable5)Ocx(tab.Session)!).GetUseMultimon(out var on);
            return on;
        }
        var span = System.Windows.Forms.SystemInformation.VirtualScreen;
        var local = System.Windows.Forms.Screen.AllScreens.Length;
        var mainHandle = new WindowInteropHelper(lab.Window).Handle;
        dynamic client = Ocx(tab.Session)!;
        IntPtr Root() => Win.Root(NativeHost(tab.Session)?.Handle ?? IntPtr.Zero);
        string Where()
        {
            var root = Root();
            Win.RectOf(root, out var left, out var top, out var right, out var bottom);
            return $"{(root == mainHandle ? "RDPlex's window" : Win.ClassOf(root))} {right - left}×{bottom - top} at {left},{top}";
        }
        // Where full screen must be: every monitor when the host gave them all, else the monitor it gave, else RDCM's.
        System.Drawing.Rectangle Expected()
        {
            var monitors = (IMsRdpClientNonScriptable5)Ocx(tab.Session)!;
            monitors.GetRemoteMonitorLayoutMatchesLocal(out var matches);
            monitors.GetRemoteMonitorsBoundingBox(out var left, out var top, out var right, out var bottom);
            return SpanningWindow.BoundsFor(span, [.. System.Windows.Forms.Screen.AllScreens.Select(screen => screen.Bounds)],
                System.Windows.Forms.Screen.FromHandle(mainHandle).Bounds, matches, System.Drawing.Rectangle.FromLTRB(left, top, right + 1, bottom + 1));
        }
        bool Spanning(System.Drawing.Rectangle expected)
        {
            var root = Root();
            Win.RectOf(root, out var left, out var top, out var right, out var bottom);
            return root != mainHandle && root != IntPtr.Zero && System.Drawing.Rectangle.FromLTRB(left, top, right, bottom) == expected;
        }
        var display = (RemoteDisplayCoordinator)typeof(EmbeddedRdpControl).GetField("_display", NonPublicInstance)!.GetValue(tab.Session)!;
        var first = UseMultimon();
        var declined = !tab.Session.IsFullScreen && ReadSetting(() => (object)client.FullScreen) == "False" && Root() == mainHandle;
        var windowedBefore = RemoteMonitorCount(Ocx(tab.Session)!);
        result.Note("UseMultimon", first.ToString());
        result.Note("local monitors", $"{local}; virtual screen {span}");
        result.Note("after connecting", $"in its tab {declined} (control's own request declined); remote monitors {windowedBefore?.ToString() ?? "unavailable"}");

        bool InFullScreen() => tab.Session.IsFullScreen && ReadSetting(() => (object)client.FullScreen) == "True";
        bool Left() => !tab.Session.IsFullScreen && ReadSetting(() => (object)client.FullScreen) == "False";
        // The remote monitors' bounding box (right and bottom inclusive) and whether it matches the local layout. Before full
        // screen it is the desktop the session has in its tab, which it keeps in full screen when the host lays out one monitor
        // and refuses the update RDPlex then sends for the monitor (TD-05).
        (System.Drawing.Rectangle? Box, bool? Matches) RemoteBox()
        {
            try
            {
                var layout = (IMsRdpClientNonScriptable5)Ocx(tab.Session)!;
                layout.GetRemoteMonitorsBoundingBox(out var boxLeft, out var boxTop, out var boxRight, out var boxBottom);
                layout.GetRemoteMonitorLayoutMatchesLocal(out var matches);
                return (System.Drawing.Rectangle.FromLTRB(boxLeft, boxTop, boxRight + 1, boxBottom + 1), matches);
            }
            catch (COMException)
            {
                return (null, null);
            }
        }
        var tabDesktop = RemoteBox().Box?.Size;
        // No click into the session: nothing on the remote screen (a sign-in screen, perhaps) is touched.
        LiveLabChecks.Enter("b3: entering full screen", TimeSpan.FromSeconds(50));
        typeof(MainWindow).GetMethod("EnterFullScreen", NonPublicInstance)!.Invoke(lab.Window, [tab]);
        var entered = LiveLabChecks.PumpUntil(InFullScreen, TimeSpan.FromSeconds(20));
        // The host's layout, and the window following it from the session's poll, settle within a few seconds (a smaller
        // layout counts after 3 s). Pumped as an idle message loop, so the poll's timer fires as it does in RDCM.
        void Settle()
        {
            var settle = Stopwatch.StartNew();
            while (settle.Elapsed < TimeSpan.FromSeconds(6))
            {
                System.Windows.Forms.Application.DoEvents();
                Thread.Sleep(50);
            }
        }
        Settle();
        var expected = Expected();
        var spanned = Spanning(expected);
        var remote = RemoteMonitorCount(Ocx(tab.Session)!);
        var allGiven = expected == span;
        result.Note("full screen", $"control in {Where()}, expected {expected.Width}×{expected.Height} at {expected.X},{expected.Y}; " +
                                   $"remote monitors {remote?.ToString() ?? "unavailable"}; layout {RemoteLayout(Ocx(tab.Session)!)}");
        // Phase 8: monitors at different scales. Geometry, DPI awareness and the pointer's client coordinates, no screen content.
        LiveLabChecks.Enter("b3: measuring each monitor", TimeSpan.FromSeconds(30));
        // When the host laid out one monitor at the tab's size, RDPlex asks it to fill the monitor: time for the answer.
        var fitting = Stopwatch.StartNew();
        while (fitting.Elapsed < TimeSpan.FromSeconds(8) && RemoteBox().Box?.Size != expected.Size)
        {
            System.Windows.Forms.Application.DoEvents();
            Thread.Sleep(50);
        }
        // The layout reports the new size before the control resizes its output windows.
        var resized = Stopwatch.StartNew();
        while (resized.Elapsed < TimeSpan.FromSeconds(2))
        {
            System.Windows.Forms.Application.DoEvents();
            Thread.Sleep(50);
        }
        var (remoteBox, layoutMatches) = RemoteBox();
        var scale = MixedScaleProbe.Measure(Root(), expected, remoteBox, layoutMatches, tabDesktop, allGiven, length =>
        {
            var pumped = Stopwatch.StartNew();
            while (pumped.Elapsed < length)
            {
                System.Windows.Forms.Application.DoEvents();
                Thread.Sleep(20);
            }
        });
        result.Note("full-screen updates", $"{display.FullScreenUpdatesTried} tried, {display.FullScreenUpdatesAccepted} accepted");
        // Black bars pass only where the host refused the update RDPlex sent for the monitor.
        if (scale.KeptTabDesktop is not null && (display.FullScreenUpdatesTried == 0 || display.FullScreenUpdatesAccepted > 0))
        {
            scale.Problems.Add(display.FullScreenUpdatesTried == 0 ? "RDPlex didn't ask the host to fill the monitor"
                : "the host accepted the update for the monitor, yet the tab's desktop stayed");
        }
        result.Note("monitor scales", string.Join("; ", scale.Lines));
        result.Note("monitor scale problems", scale.Problems.Count == 0 ? "none" : string.Join("; ", scale.Problems));
        var updatesBeforeLeaving = display.UpdatesSent;
        // The host gave the session the monitor's size: leaving must fit it to the tab again.
        var monitorSized = display.FullScreenUpdatesAccepted > 0;
        result.Note("own windows in full screen", Win.Summary(mainHandle));
        // Left as Restore and Ctrl+Alt+Break leave: the control leaves by itself and raises OnRequestLeaveFullScreen, which
        // RDCM follows. (The second pass, after the reconnect, leaves through RDCM.)
        LiveLabChecks.Enter("b3: leaving full screen", TimeSpan.FromSeconds(30));
        client.FullScreen = false;
        var left = LiveLabChecks.PumpUntil(() => Left() && Root() == mainHandle, TimeSpan.FromSeconds(15));
        timeline.Clear();
        timeline.Add($"left at {clock.Elapsed.TotalSeconds:0.0} s");
        Sample(TimeSpan.FromSeconds(6));
        // The re-sync waits on a Windows Forms timer, whose tick Windows makes only when nothing else is queued, which the
        // sampling pump never allows; RDPlex's own message loop does. Pumped the same way here.
        var refit = Stopwatch.StartNew();
        while (refit.Elapsed < TimeSpan.FromSeconds(3) && display.UpdatesSent == updatesBeforeLeaving)
        {
            System.Windows.Forms.Application.DoEvents();
            Thread.Sleep(50);
        }
        result.Note("timeline after leaving", string.Join("; ", timeline));
        result.Note("events", string.Join(", ", observer.Events));
        var windowedAfter = RemoteMonitorCount(Ocx(tab.Session)!);
        // A host that refuses display updates (0x8000FFFF, for any session) keeps the layout it has; one that takes the
        // update fits the session to its tab as one monitor.
        var fitted = display.UpdatesSent > updatesBeforeLeaving;
        if (monitorSized && !fitted)
        {
            scale.Problems.Add("the session left full screen at the monitor's size and wasn't fitted to its tab again");
        }
        var home = Root() == mainHandle;
        result.Note("after leaving", $"control in {Where()}; display update {(fitted ? "accepted" : "refused or not sent")}; " +
                                     $"remote monitors {windowedAfter?.ToString() ?? "unavailable"}");
        result.Note("full screen entered, left", $"{entered}, {left}");

        LiveLabChecks.Enter("b3: reconnecting", TimeSpan.FromSeconds(150));
        tab.Session.DisconnectSession();
        LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Disconnected or RdpSessionState.Failed, TimeSpan.FromSeconds(60));
        tab.ReconnectTarget!.ReconnectWithIdentity(null);
        if (!LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State == RdpSessionState.Connected, TimeSpan.FromSeconds(90)))
        {
            result.Fail($"reconnect didn't reach Connected ({tab.Session.Snapshot.State})");
            return;
        }
        var again = UseMultimon();
        result.Note("UseMultimon after reconnect", again.ToString());
        LiveLabChecks.Enter("b3: full screen after the reconnect", TimeSpan.FromSeconds(60));
        LiveLabChecks.Pump(TimeSpan.FromSeconds(5));
        client = Ocx(tab.Session)!;
        typeof(MainWindow).GetMethod("EnterFullScreen", NonPublicInstance)!.Invoke(lab.Window, [tab]);
        var enteredAgain = LiveLabChecks.PumpUntil(InFullScreen, TimeSpan.FromSeconds(20));
        Settle();
        var expectedAgain = Expected();
        var spannedAgain = Spanning(expectedAgain);
        result.Note("full screen after the reconnect", $"control in {Where()}, expected {expectedAgain.Width}×{expectedAgain.Height} at " +
                                                       $"{expectedAgain.X},{expectedAgain.Y}; layout {RemoteLayout(Ocx(tab.Session)!)}");
        (typeof(EmbeddedRdpControl).GetField("_fullScreen", NonPublicInstance)!.GetValue(tab.Session) as SessionFullScreen)?.RequestExit();
        var leftAgain = LiveLabChecks.PumpUntil(() => Left() && Root() == mainHandle, TimeSpan.FromSeconds(15));
        result.Note("full screen after the reconnect: entered, at the expected place, left", $"{enteredAgain}, {spannedAgain}, {leftAgain}");
        if (first && again && declined && entered && spanned && (!allGiven || remote == local) && left && home && (!fitted || windowedAfter == 1) &&
            enteredAgain && spannedAgain && leftAgain && scale.Problems.Count == 0)
        {
            result.Pass((allGiven ? $"Full screen spanned every monitor ({remote} remote for {local} local)"
                                  : $"The host gave {remote} monitor(s) for {local} local, and full screen covered {expected.Width}×{expected.Height}") +
                        $"; the control's own leave put the session back in its tab{(fitted ? ", fitted to it as one monitor" : " (the host refused the display update)")}; " +
                        "the same full screen after a reconnect, leaving through RDPlex; every covered monitor had " +
                        (scale.KeptTabDesktop is null ? "an exact, per-monitor aware output"
                            : "a per-monitor aware output at the tab's desktop size (the host refused the update for the monitor: black bars)") +
                        " that got the pointer's physical offset");
        }
        else
        {
            result.Fail($"UseMultimon {first}, after reconnect {again}; stayed in its tab on connecting {declined}; full screen entered " +
                        $"{entered}, at the expected place {spanned}, every monitor given {allGiven}, remote monitors {remote?.ToString() ?? "unavailable"} " +
                        $"for {local} local; left {left}, back in its tab {home}, update {fitted}, then remote monitors {windowedAfter?.ToString() ?? "unavailable"}; " +
                        $"after the reconnect entered {enteredAgain}, at the expected place {spannedAgain}, left {leftAgain}; " +
                        $"monitor scale problems: {(scale.Problems.Count == 0 ? "none" : string.Join("; ", scale.Problems))}");
        }
    }

    private static System.Windows.Forms.AxHost? NativeHost(EmbeddedRdpControl session)
    {
        var slot = typeof(EmbeddedRdpControl).GetField("_slot", NonPublicInstance)!.GetValue(session)!;
        return slot.GetType().GetProperty("Current")!.GetValue(slot) as System.Windows.Forms.AxHost;
    }

    // B3 spike, owner PC only: container-handled full screen with a bare control, as RDCM runs it. Windowed connection, a
    // display update, then the live control moves into a borderless form across the virtual screen and FullScreen is set;
    // then FullScreen is cleared and the control moves back. b3-bare-one connects without UseMultimon, to tell a host that
    // refuses display updates from one that refuses them only across monitors. Events, the control's monitor answers and
    // this process's windows (class and size only).
    private static void AllMonitorsContainerFullScreen(string host, string user, ScenarioResult result, bool multimon)
    {
        var span = System.Windows.Forms.SystemInformation.VirtualScreen;
        LiveLabChecks.Enter("b3-bare", TimeSpan.FromSeconds(150));
        using var form = new System.Windows.Forms.Form { Text = "Bare control, container-handled", StartPosition = System.Windows.Forms.FormStartPosition.Manual,
            Bounds = new System.Drawing.Rectangle(100, 100, 1024, 720) };
        var control = new BareRdpControl { Dock = System.Windows.Forms.DockStyle.Fill };
        form.Controls.Add(control);
        form.Show();
        LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
        dynamic client = control.GetOcx()!;
        client.Server = host;
        client.UserName = user;
        client.AdvancedSettings9.EnableCredSspSupport = true;
        client.AdvancedSettings9.AuthenticationLevel = 2;
        client.AdvancedSettings9.ContainerHandledFullScreen = 1;
        RdpExtendedSettings.SetConnectionBarText((object)control.GetOcx()!, "Spike");
        RdpExtendedSettings.SetUseMultimon((object)control.GetOcx()!, multimon);
        ((EmbeddedRdpControl.IMsRdpPreferredRedirectionInfo)control.GetOcx()!).SetUseRedirectionServerName(true);
        using var observer = new RawObserver(control.GetOcx()!);
        client.Connect();
        if (!LiveLabChecks.PumpUntil(() => observer.ConnectedEntries > 0 || observer.DisconnectedEntries > 0, TimeSpan.FromSeconds(60)) ||
            observer.ConnectedEntries == 0)
        {
            result.Fail($"didn't connect (disconnect reasons {string.Join("/", observer.DisconnectReasons)})");
            return;
        }
        LiveLabChecks.Pump(TimeSpan.FromSeconds(15));
        string Windows() => string.Join("; ", Win.ProcessTopLevel(visibleOnly: true).Select(window =>
        {
            Win.RectOf(window, out var left, out var top, out var right, out var bottom);
            return $"{Win.ClassOf(window)} {right - left}×{bottom - top} at {left},{top}";
        }));
        result.Note("windowed", $"FullScreen {ReadSetting(() => (object)client.FullScreen)}; {RemoteLayout(control.GetOcx()!)}; events {string.Join(", ", observer.Events.Skip(1))}");
        var mark = observer.Events.Count;
        // As RDCM's fit-to-tab display update would: does it collapse the monitor layout?
        client.FullScreen = false;
        LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
        result.Note("windowed, FullScreen = false", $"read {ReadSetting(() => (object)client.FullScreen)}; events {string.Join(", ", observer.Events.Skip(mark))}");
        mark = observer.Events.Count;
        string update;
        try
        {
            client.UpdateSessionDisplaySettings((uint)control.Width, (uint)control.Height, 0u, 0u, 0u, 100u, 100u);
            client.AdvancedSettings9.SmartSizing = true;
            update = "sent";
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException or ArgumentException)
        {
            update = $"refused 0x{exception.HResult:X8}";
        }
        LiveLabChecks.Pump(TimeSpan.FromSeconds(6));
        var outputs = Win.Children(control.Handle).Select(child =>
        {
            Win.RectOf(child, out var left, out var top, out var right, out var bottom);
            return $"{Win.ClassOf(child)} {right - left}×{bottom - top} at {left},{top}";
        });
        result.Note("windowed, display update", $"{update}; {RemoteLayout(control.GetOcx()!)}; events {string.Join(", ", observer.Events.Skip(mark))}; {string.Join("; ", outputs.Take(8))}");
        mark = observer.Events.Count;
        using var spanning = new System.Windows.Forms.Form { FormBorderStyle = System.Windows.Forms.FormBorderStyle.None,
            StartPosition = System.Windows.Forms.FormStartPosition.Manual, Bounds = span, ShowInTaskbar = false };
        spanning.Show();
        spanning.Bounds = span;
        spanning.Controls.Add(control);
        spanning.Activate();
        control.Focus();
        LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
        result.Note("moved, before FullScreen", $"FullScreen {ReadSetting(() => (object)client.FullScreen)}; events {string.Join(", ", observer.Events.Skip(mark))}");
        mark = observer.Events.Count;
        client.FullScreen = true;
        LiveLabChecks.Pump(TimeSpan.FromSeconds(5));
        result.Note("FullScreen = true", $"read {ReadSetting(() => (object)client.FullScreen)}; {RemoteLayout(control.GetOcx()!)}; events {string.Join(", ", observer.Events.Skip(mark))}; windows {Windows()}");
        mark = observer.Events.Count;
        client.FullScreen = false;
        LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
        result.Note("FullScreen = false", $"read {ReadSetting(() => (object)client.FullScreen)}; events {string.Join(", ", observer.Events.Skip(mark))}; windows {Windows()}");
        mark = observer.Events.Count;
        form.Controls.Add(control);
        spanning.Hide();
        LiveLabChecks.Pump(TimeSpan.FromSeconds(4));
        result.Note("moved back", $"FullScreen {ReadSetting(() => (object)client.FullScreen)}; connected {ReadSetting(() => (object)client.Connected)}; " +
                                  $"{RemoteLayout(control.GetOcx()!)}; events {string.Join(", ", observer.Events.Skip(mark))}");
        client.Disconnect();
        LiveLabChecks.PumpUntil(() => observer.DisconnectedEntries > 0, TimeSpan.FromSeconds(30));
        result.Pass("spike recorded");
    }

    // ------------------------------------------------------------------------------------------------------------
    // B7: a connection set to the administrative session connects with ConnectToAdministerServer on.
    // ------------------------------------------------------------------------------------------------------------

    private static void AdminSession(string host, string user, ScenarioResult result)
    {
        using var lab = Lab.Open(host, user, adminSession: true);
        var tab = lab.Connect(result);
        if (tab is null)
        {
            return;
        }
        dynamic client = Ocx(tab.Session)!;
        var setting = ReadSetting(() => (object)client.AdvancedSettings9.ConnectToAdministerServer);
        result.Note("ConnectToAdministerServer", setting);
        // As Save & reconnect after clearing it: the same control connects again, without it.
        LiveLabChecks.Enter("b7: reconnecting without it", TimeSpan.FromSeconds(150));
        tab.Session.DisconnectSession();
        LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Disconnected or RdpSessionState.Failed, TimeSpan.FromSeconds(60));
        tab.ReconnectTarget!.ReconnectWithIdentity(tab.Identity with { AdminSession = false });
        if (!LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State == RdpSessionState.Connected, TimeSpan.FromSeconds(90)))
        {
            result.Fail($"reconnect without it didn't reach Connected ({tab.Session.Snapshot.State})");
            return;
        }
        client = Ocx(tab.Session)!;
        var cleared = ReadSetting(() => (object)client.AdvancedSettings9.ConnectToAdministerServer);
        result.Note("ConnectToAdministerServer after reconnect", cleared);
        if (setting == "True" && cleared == "False")
        {
            result.Pass("the administrative session was requested and the session connected; a reconnect without it cleared it");
        }
        else
        {
            result.Fail($"ConnectToAdministerServer {setting}, then {cleared}");
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // B10: the maximum reconnect attempts reach the control before it connects; Save & reconnect with 0 turns automatic
    // reconnection off on the same control, and without a number a fresh control connects with Remote Desktop's own
    // setting (5 attempts, on: a bare control reports it on Windows 11 and Windows Server 2022, unlike the documented 20).
    // ------------------------------------------------------------------------------------------------------------

    private static void ReconnectAttempts(string host, string user, ScenarioResult result)
    {
        using var lab = Lab.Open(host, user, reconnectAttempts: 7);
        var tab = lab.Connect(result);
        if (tab is null)
        {
            return;
        }
        string Read()
        {
            dynamic client = Ocx(tab.Session)!;
            return $"{ReadSetting(() => (object)client.AdvancedSettings9.EnableAutoReconnect)}/" +
                   ReadSetting(() => (object)client.AdvancedSettings9.MaxReconnectAttempts);
        }
        bool Reconnect(int? attempts, string step)
        {
            LiveLabChecks.Enter($"b10: reconnecting with {step}", TimeSpan.FromSeconds(150));
            tab.Session.DisconnectSession();
            LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Disconnected or RdpSessionState.Failed, TimeSpan.FromSeconds(60));
            tab.ReconnectTarget!.ReconnectWithIdentity(tab.Identity with { ReconnectAttempts = attempts });
            if (LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State == RdpSessionState.Connected, TimeSpan.FromSeconds(90))) return true;
            result.Fail($"reconnect with {step} didn't reach Connected ({tab.Session.Snapshot.State})");
            return false;
        }
        var generation = tab.Session.ControlGeneration;
        var seven = Read();
        result.Note("EnableAutoReconnect/MaxReconnectAttempts with 7", seven);
        if (!Reconnect(0, "0")) return;
        var zero = Read();
        result.Note("EnableAutoReconnect/MaxReconnectAttempts with 0", zero);
        var kept = tab.Session.ControlGeneration == generation;
        if (!Reconnect(null, "no number")) return;
        var own = Read();
        result.Note("EnableAutoReconnect/MaxReconnectAttempts without a number", own);
        result.Note("control generation", $"{generation} -> {tab.Session.ControlGeneration}");
        if (seven == "True/7" && zero == "False/0" && kept && own == "True/5" && tab.Session.ControlGeneration > generation)
        {
            result.Pass("7 and then 0 reached the same control and the session connected each time; without a number a fresh control connected with Remote Desktop's own setting");
        }
        else
        {
            result.Fail($"{seven}, then {zero}, then {own}, control generation {generation} -> {tab.Session.ControlGeneration}");
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // B13: a connection with an RD Gateway connects through it, and Save & reconnect without it connects directly on the
    // same control. Only the gateway lab (rdcm-gateway-lab.yml) runs it: this runner is its own RD Gateway
    // (RDCM_GATEWAY_HOST), and the gateway's operational log is the evidence that the connection went through it.
    // ------------------------------------------------------------------------------------------------------------

    private static void Gateway(string host, string user, ScenarioResult result)
    {
        var name = Environment.GetEnvironmentVariable("RDCM_GATEWAY_HOST")?.Trim();
        if (!ProfileGateway.TryParse(name, bypassForLocalAddresses: false, useGatewaySignInForComputer: false, out var gateway) || gateway is null)
        {
            result.Fail("RDCM_GATEWAY_HOST must name this runner's RD Gateway (Initialize-RdcmGatewayLab.ps1)");
            return;
        }
        var started = DateTime.UtcNow;
        using var lab = Lab.Open(host, user, gateway: gateway);
        var tab = lab.Connect(result);
        if (tab is null)
        {
            result.Note("gateway events", string.Join(", ", GatewayEvents(started)));
            return;
        }
        dynamic client = Ocx(tab.Session)!;
        result.Note("transport settings", ReadSetting(() =>
            $"usage {client.TransportSettings.GatewayUsageMethod}, profile {client.TransportSettings.GatewayProfileUsageMethod}, " +
            $"sign-in {client.TransportSettings.GatewayCredsSource}, host set {((string)client.TransportSettings.GatewayHostname).Length > 0}"));
        LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
        var through = GatewayEvents(started);
        result.Note("gateway events", string.Join(", ", through));

        LiveLabChecks.Enter("b13: reconnecting without it", TimeSpan.FromSeconds(150));
        tab.Session.DisconnectSession();
        LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Disconnected or RdpSessionState.Failed, TimeSpan.FromSeconds(60));
        LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
        var reconnected = DateTime.UtcNow;
        // Live, a control reused after a gateway connection stays in Connecting, so RDCM connects directly on a fresh one.
        var generation = tab.Session.ControlGeneration;
        tab.ReconnectTarget!.ReconnectWithIdentity(tab.Identity with { Gateway = null });
        if (!LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State == RdpSessionState.Connected, TimeSpan.FromSeconds(90)))
        {
            result.Fail($"reconnect without it didn't reach Connected ({tab.Session.Snapshot.State})");
            return;
        }
        client = Ocx(tab.Session)!;
        var cleared = ReadSetting(() =>
            $"usage {client.TransportSettings.GatewayUsageMethod}, profile {client.TransportSettings.GatewayProfileUsageMethod}, " +
            $"host set {((string)client.TransportSettings.GatewayHostname).Length > 0}");
        result.Note("transport settings after reconnect", cleared);
        result.Note("control generation", $"{generation} -> {tab.Session.ControlGeneration}");
        LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
        var direct = GatewayEvents(reconnected);
        result.Note("gateway events after reconnect", string.Join(", ", direct));
        // 302: the gateway connected the user to the resource.
        // The reconnect goes directly, so the gateway records no new connection.
        if (through.Contains("302") && !direct.Contains("302") && tab.Session.ControlGeneration > generation)
        {
            result.Pass("the session connected through the RD Gateway; a reconnect without it connected directly on a fresh control");
        }
        else
        {
            result.Fail($"through the gateway: [{string.Join(", ", through)}]; settings after the reconnect {cleared}; control generation {generation} -> {tab.Session.ControlGeneration}; after: [{string.Join(", ", direct)}]");
        }
    }

    // The ids of the gateway's own events since a moment. Only ids are kept: the messages name the lab account.
    private static string[] GatewayEvents(DateTime sinceUtc)
    {
        try
        {
            var query = new System.Diagnostics.Eventing.Reader.EventLogQuery("Microsoft-Windows-TerminalServices-Gateway/Operational",
                System.Diagnostics.Eventing.Reader.PathType.LogName,
                $"*[System[TimeCreated[@SystemTime>='{sinceUtc.AddSeconds(-2):yyyy-MM-ddTHH:mm:ss.fffZ}']]]");
            using var reader = new System.Diagnostics.Eventing.Reader.EventLogReader(query);
            var ids = new List<string>();
            for (var record = reader.ReadEvent(); record is not null; record = reader.ReadEvent())
            {
                using (record) ids.Add(record.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            return [.. ids];
        }
        catch (Exception exception) when (exception is System.Diagnostics.Eventing.Reader.EventLogException or UnauthorizedAccessException)
        {
            return [$"unavailable ({exception.GetType().Name})"];
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // B12: moving a connected tab in the strip, selected or not, leaves its session alone: no state change, no new
    // connection, the same control and windows. The other tab aims at a reserved loopback port that never answers, so
    // the lab account never has a second session.
    // ------------------------------------------------------------------------------------------------------------

    private static void MoveConnectedTab(string host, string user, ScenarioResult result)
    {
        using var reserved = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork,
            System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
        reserved.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        var other = new ConnectionProfile { Name = "Other", Host = "127.0.0.1", Group = "Lab",
            Port = ((System.Net.IPEndPoint)reserved.LocalEndPoint!).Port };
        using var lab = Lab.Open(host, user, others: [other]);
        var tab = lab.Connect(result);
        if (tab is null)
        {
            return;
        }
        LiveLabChecks.Enter("b12: moving the connected tab", TimeSpan.FromSeconds(60));
        typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!
            .Invoke(lab.Window, [lab.Window.Profiles.Single(profile => profile.Id == other.Id)]);
        var strip = (System.Windows.Controls.TabControl)lab.Window.FindName("WorkspaceTabs");
        strip.SelectedItem = tab.Container;
        LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
        var states = new List<RdpSessionState>();
        tab.Session.SessionChanged += snapshot => states.Add(snapshot.State);
        var before = (tab.Session.ControlGeneration, tab.Session.Handle, tab.Session.Parent?.Handle, tab.Host!.Handle, lab.ConnectedCount(tab));
        var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(lab.Window)!;
        // Selected: Ctrl+Shift+Page Down, as the window's key handling finds it.
        commands.FindByShortcut(Key.PageDown, ModifierKeys.Control | ModifierKeys.Shift, inTextInput: false)?.Execute();
        LiveLabChecks.Pump(TimeSpan.FromSeconds(5));
        var movedSelected = lab.Window.Tabs.IndexOf(tab) == 1 && ReferenceEquals(strip.SelectedItem, tab.Container);
        // Not selected: dropped back in front of the other tab while that one shows.
        strip.SelectedItem = lab.Window.Tabs[0].Container;
        LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
        typeof(MainWindow).GetMethod("DropTab", NonPublicInstance)!.Invoke(lab.Window, [tab, lab.Window.Tabs[0]]);
        LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
        var movedUnselected = lab.Window.Tabs.IndexOf(tab) == 0;
        strip.SelectedItem = tab.Container;
        LiveLabChecks.Pump(TimeSpan.FromSeconds(5));
        var after = (tab.Session.ControlGeneration, tab.Session.Handle, tab.Session.Parent?.Handle, tab.Host!.Handle, lab.ConnectedCount(tab));
        var state = tab.Session.Snapshot.State;
        result.Note("moved", $"selected {movedSelected}, not selected {movedUnselected}");
        result.Note("state changes", states.Count == 0 ? "none" : string.Join(", ", states.Distinct()));
        result.Note("control and windows", before == after ? "unchanged" : "changed");
        if (movedSelected && movedUnselected && state == RdpSessionState.Connected &&
            states.All(item => item == RdpSessionState.Connected) && before == after)
        {
            result.Pass("the connected tab moved right while selected and back while not; it stayed connected on the same control and windows");
        }
        else
        {
            result.Fail($"after the moves: {state}, generation {before.Item1} then {after.Item1}, OnConnected {before.Item5} then {after.Item5}");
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
            typeof(MainWindow).GetMethod("StartWaiting", NonPublicInstance)!.Invoke(lab.Window, [tab, null]); // A13 added an optional results argument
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
        private readonly Dictionary<WorkspaceTab, RawObserver> _observed = [];

        private Lab(DirectoryInfo folder, MainWindow window, ConnectionProfile profile)
        {
            _folder = folder;
            Window = window;
            _profile = profile;
        }

        public Guid ProfileId => _profile.Id;

        /// <summary>D2: the lab's own data folder (connections and preferences), scanned before it is deleted.</summary>
        public DirectoryInfo Folder => _folder;

        /// <summary>How many times the tab's first control reported OnLoginComplete.</summary>
        public int LoginCount(WorkspaceTab tab) => _observed.TryGetValue(tab, out var observer) ? observer.LoginEntries : 0;

        /// <param name="others">More saved connections beside the lab's (G10: the fictional demo connections).</param>
        /// <param name="settings">Preferences to start with (G10: appearance and favourites); RDCM's defaults otherwise.</param>
        public static Lab Open(string host, string user, ProfileDisplay? display = null, string? environment = null,
            RdpLocalResources? resources = null, string name = "Live lab", IReadOnlyList<ConnectionProfile>? others = null,
            AppSettings? settings = null, bool adminSession = false, ProfileGateway? gateway = null, int? reconnectAttempts = null)
        {
            LiveLabChecks.Enter("opening RDPlex", TimeSpan.FromSeconds(30));
            // Runs any scenario with "Leave a session with Ctrl+Alt+arrow keys" on (O1).
            if (settings is null && Environment.GetEnvironmentVariable("RDCM_LIVE_ARROW_KEYS") == "1") settings = new AppSettings { ArrowKeysLeaveSession = true };
            var folder = Directory.CreateTempSubdirectory("rdcm-live-scenario-");
            var profile = new ConnectionProfile { Name = name, Host = host, Port = 3389, Username = user, Group = "Lab",
                Display = display, Environment = environment, LocalResources = resources, AdminSession = adminSession, Gateway = gateway,
                ReconnectAttempts = reconnectAttempts };
            var profiles = new List<ConnectionProfile>(others ?? []) { profile };
            new ProfileStore(Path.Combine(folder.FullName, "connections.json")).Save(profiles);
            if (settings is not null)
            {
                new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")).Save(settings);
            }
            var window = new MainWindow(new ProfileStore(Path.Combine(folder.FullName, "connections.json")),
                new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")))
            { Width = 1280, Height = 800, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            window.Show();
            window.Activate();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
            return new Lab(folder, window, profile);
        }

        /// <summary>RDPlex closed and started again on the same data. Only the new lab is to be disposed.</summary>
        public static Lab Restart(Lab before)
        {
            before.Close();
            LiveLabChecks.Enter("starting RDPlex again", TimeSpan.FromSeconds(30));
            var folder = before._folder.FullName;
            var window = new MainWindow(new ProfileStore(Path.Combine(folder, "connections.json")), new AppSettingsStore(Path.Combine(folder, "settings.json")))
                { Width = 1280, Height = 800, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            window.Show();
            window.Activate();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
            return new Lab(before._folder, window, before._profile);
        }

        public WorkspaceTab? OpenTab()
        {
            typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!
                .Invoke(Window, [Window.Profiles.Single(profile => profile.Id == _profile.Id)]);
            var tab = Window.Tabs.SingleOrDefault();
            // The tab creates its control on the next layout pass; attach as soon as it exists.
            if (tab is not null && !_observed.ContainsKey(tab) &&
                LiveLabChecks.PumpUntil(() => Ocx(tab.Session) is not null, TimeSpan.FromSeconds(5)))
            {
                _observed[tab] = new RawObserver(Ocx(tab.Session)!);
            }
            return tab;
        }

        /// <summary>
        /// The events of the tab's first control, from just after RDCM asked it to connect (diagnostics only). A
        /// reconnect that replaces the control isn't followed.
        /// </summary>
        public string RawEvents(WorkspaceTab tab) =>
            _observed.TryGetValue(tab, out var observer) ? $"(first control) {string.Join(", ", observer.Events)}" : "not observed";

        /// <summary>How many times the tab's first control reported OnConnected (E6: two after a hand-over).</summary>
        public int ConnectedCount(WorkspaceTab tab) => _observed.TryGetValue(tab, out var observer) ? observer.ConnectedEntries : 0;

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
                result.Fail($"didn't connect: {DescribeUnconnected(tab.Session)}; raw events {RawEvents(tab)}");
                return null;
            }
            return tab;
        }

        public static void Screenshot(Window window, string folder, string name) => LiveLabChecks.Screenshot(window, folder, name);

        public void Dispose()
        {
            Close();
            try { _folder.Delete(recursive: true); } catch (IOException) { }
        }

        private void Close()
        {
            LiveLabChecks.Enter("closing RDPlex", TimeSpan.FromSeconds(60));
            foreach (var tab in Window.Tabs.ToList())
            {
                tab.Session.DisconnectSession();
            }
            LiveLabChecks.PumpUntil(() => Window.Tabs.All(tab => tab.Session.Snapshot.State is not RdpSessionState.Connected
                and not RdpSessionState.Disconnecting), TimeSpan.FromSeconds(30));
            var stillActive = Window.Tabs.Where(tab => tab.Session.HasActiveSession).Select(tab => tab.Session.Snapshot.State).ToList();
            if (stillActive.Count > 0)
            {
                // A session still connecting (for example waiting on a sign-in the lab can't give) would otherwise stop the
                // lab at "Remote sessions are still active"; the lab's cleanup is not what that prompt protects.
                Trace.WriteLine($"Live lab: closing RDPlex with sessions still {string.Join(", ", stillActive)}; raw events " +
                                string.Join(" | ", Window.Tabs.Select(RawEvents)) + ".");
                Window.PrepareForFatalExit();
            }
            foreach (var observer in _observed.Values)
            {
                observer.Dispose();
            }
            Window.Close();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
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
        private readonly Action _entered;
        private readonly Action _left;
        private readonly Action _connecting;
        private readonly Action<object> _fatalError;
        private readonly Action<object> _warning;
        private readonly Action _authenticationShown;
        private readonly Action _authenticationDismissed;
        private readonly Action<object> _logonError;
        private readonly Action _requestGo;
        private readonly Action _requestLeave;
        private readonly Action _requestMinimize;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private bool _disposed;

        public int FocusEntries { get; private set; }
        public int ConnectedEntries { get; private set; }
        public int LoginEntries { get; private set; }
        public int DisconnectedEntries { get; private set; }
        public int EnteredEntries { get; private set; }
        public int LeftEntries { get; private set; }
        public List<string> Directions { get; } = [];
        public List<string> DisconnectReasons { get; } = [];

        /// <summary>Every observed event in order, with seconds since the observer attached (diagnostics only).</summary>
        public List<string> Events { get; } = [];

        public RawObserver(object control)
        {
            _control = control;
            _focus = direction => { FocusEntries++; Directions.Add(Convert.ToString(direction) ?? "null"); Log($"OnFocusReleased {direction}"); };
            _connected = () => { ConnectedEntries++; Log("OnConnected"); };
            _login = () => { LoginEntries++; Log("OnLoginComplete"); };
            _disconnected = reason => { DisconnectedEntries++; DisconnectReasons.Add(Convert.ToString(reason) ?? "null"); Log($"OnDisconnected {reason}"); };
            _entered = () => { EnteredEntries++; Log("OnEnterFullScreenMode"); };
            _left = () => { LeftEntries++; Log("OnLeaveFullScreenMode"); };
            _connecting = () => Log("OnConnecting");
            _fatalError = code => Log($"OnFatalError {code}");
            _warning = code => Log($"OnWarning {code}");
            _authenticationShown = () => Log("OnAuthenticationWarningDisplayed");
            _authenticationDismissed = () => Log("OnAuthenticationWarningDismissed");
            _logonError = code => Log($"OnLogonError {code}");
            _requestGo = () => Log("OnRequestGoFullScreen");
            _requestLeave = () => Log("OnRequestLeaveFullScreen");
            _requestMinimize = () => Log("OnRequestContainerMinimize");
            foreach (var (dispId, handler) in Handlers())
            {
                ComEventsHelper.Combine(control, EventsIid, dispId, handler);
            }
        }

        private void Log(string name) => Events.Add($"{_clock.Elapsed.TotalSeconds:0.0} s {name}");

        // IMsTscAxEvents DISPIDs: 1 OnConnecting, 2 OnConnected, 3 OnLoginComplete, 4 OnDisconnected, 5 and 6 full screen,
        // 10 OnFatalError, 11 OnWarning, 18 and 19 the server-authentication warning, 22 OnLogonError, 23 OnFocusReleased.
        private (int DispId, Delegate Handler)[] Handlers() =>
        [
            (23, _focus), (2, _connected), (3, _login), (4, _disconnected), (5, _entered), (6, _left), (1, _connecting),
            (10, _fatalError), (11, _warning), (18, _authenticationShown), (19, _authenticationDismissed), (22, _logonError),
            (8, _requestGo), (9, _requestLeave), (14, _requestMinimize)
        ];

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            foreach (var (dispId, handler) in Handlers())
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

    /// <summary>A session that didn't reach Connected: its state, any sign-in window of the control, and Windows' own prompts.</summary>
    private static string DescribeUnconnected(EmbeddedRdpControl session) =>
        $"{session.Snapshot.State} ({session.Snapshot.EndReason}) {session.Snapshot.Message}; control dialog open " +
        $"{session.Snapshot.NativeDialogOpen}; other sign-in windows {LiveLabChecks.OtherProcessPrompts()}";

    private static string WaitForLogin(RawObserver observer, Func<bool>? signedInEarlier = null)
    {
        LiveLabChecks.Enter("waiting for the remote sign-in to finish", LoginTimeout);
        var clock = Stopwatch.StartNew();
        var done = LiveLabChecks.PumpUntil(() => observer.LoginEntries > 0 || signedInEarlier?.Invoke() == true, LoginTimeout);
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
        var foreground = GetForegroundWindow() == new WindowInteropHelper(window).Handle ? "RDPlex foreground" : "RDPlex not foreground";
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

    /// <summary><see cref="RunTool"/> on another thread while this one keeps RDCM's window responsive.</summary>
    private static string RunToolPumping(string file, string arguments)
    {
        var task = Task.Run(() => RunTool(file, arguments));
        LiveLabChecks.PumpUntil(() => task.IsCompleted, TimeSpan.FromSeconds(150));
        return task.IsCompletedSuccessfully ? task.Result : "didn't finish";
    }

    /// <summary>Runs a program with its arguments passed as a list (no quoting) and returns its exit code and output.</summary>
    private static (int Exit, string Output) RunProcess(string file, params string[] arguments)
    {
        var info = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(10_000);
            return (-1, "timed out");
        }
        return (process.ExitCode, output.Result + error.Result);
    }

    private static string DescribeKeyboard(Window window, EmbeddedRdpControl session) =>
        DescribeKeyboard(new WindowInteropHelper(window).Handle, session.Handle);

    /// <summary>
    /// The foreground window, and the active and keyboard-focus windows of its thread (GetGUIThreadInfo, so the Remote
    /// Desktop control's input window on another thread is seen), each by class and where it is: RDCM's (or the form's)
    /// main window, inside the session, another top-level window of this process (such as the full-screen session), or
    /// another process. Plus WPF's focused element.
    /// </summary>
    private static string DescribeKeyboard(IntPtr main, IntPtr session)
    {
        var (foreground, active, focus) = Win.KeyboardState();
        string Role(IntPtr window)
        {
            if (window == IntPtr.Zero)
            {
                return "none";
            }
            var where = window == main ? "main window"
                : Win.IsInside(session, window) ? "inside the session"
                : Win.Root(window) == main ? "inside the main window"
                : GetWindowThreadProcessId(window, out var owner) != 0 && owner == Win.OwnProcessId ? $"own top-level {Win.ClassOf(Win.Root(window))}"
                : "another process";
            return $"{Win.ClassOf(window)} ({where})";
        }
        var wpf = Keyboard.FocusedElement as DependencyObject;
        return $"foreground {Role(foreground)}; active {Role(active)}; focus {Role(focus)}; WPF focus {wpf?.GetType().Name ?? "none"}";
    }

    /// <summary>Win32 window queries for the traces. Class names only: titles can carry a connection's name.</summary>
    private static class Win
    {
        public static uint OwnProcessId { get; } = (uint)Environment.ProcessId;

        public static List<IntPtr> ProcessTopLevel(bool visibleOnly)
        {
            var found = new List<IntPtr>();
            EnumWindows((handle, _) =>
            {
                if ((!visibleOnly || IsWindowVisible(handle)) && GetWindowThreadProcessId(handle, out var owner) != 0 && owner == OwnProcessId)
                {
                    found.Add(handle);
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public static void RectOf(IntPtr window, out int left, out int top, out int right, out int bottom)
        {
            GetWindowRect(window, out var rect);
            (left, top, right, bottom) = (rect.Left, rect.Top, rect.Right, rect.Bottom);
        }

        public static List<IntPtr> Children(IntPtr parent)
        {
            var found = new List<IntPtr>();
            EnumChildWindows(parent, (handle, _) => { found.Add(handle); return true; }, IntPtr.Zero);
            return found;
        }

        public static string ClassOf(IntPtr window)
        {
            var text = new System.Text.StringBuilder(256);
            GetClassName(window, text, text.Capacity);
            return text.ToString();
        }

        public static string Title(IntPtr window)
        {
            var text = new System.Text.StringBuilder(256);
            GetWindowText(window, text, text.Capacity);
            return text.ToString();
        }

        public static bool IsInside(IntPtr parent, IntPtr window) =>
            parent != IntPtr.Zero && window != IntPtr.Zero && (window == parent || IsChild(parent, window));

        public static IntPtr Root(IntPtr window) => GetAncestor(window, 2); // GA_ROOT

        public static (IntPtr Foreground, IntPtr Active, IntPtr Focus) KeyboardState()
        {
            var foreground = GetForegroundWindow();
            var thread = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, out _);
            var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
            return GetGUIThreadInfo(thread, ref info) ? (foreground, info.Active, info.Focus) : (foreground, IntPtr.Zero, IntPtr.Zero);
        }

        /// <summary>A dialog-like top-level window: a dialog class or a captioned window that isn't WPF's or a tooltip or menu.</summary>
        public static bool IsDialogLike(IntPtr window)
        {
            var name = ClassOf(window);
            if (name.StartsWith("HwndWrapper", StringComparison.Ordinal) || name is "tooltips_class32" or "#32768")
            {
                return false;
            }
            return name == "#32770" || (GetWindowLong(window, -16) & 0x00C00000) == 0x00C00000; // GWL_STYLE, WS_CAPTION
        }

        /// <summary>This process's visible top-level windows other than <paramref name="main"/>: class, size, position, topmost, child classes.</summary>
        public static string Summary(IntPtr main)
        {
            var others = ProcessTopLevel(visibleOnly: true).Where(window => window != main).Select(window =>
            {
                GetWindowRect(window, out var rect);
                var topmost = (GetWindowLong(window, -20) & 0x8) != 0; // GWL_EXSTYLE, WS_EX_TOPMOST
                var children = Children(window).Select(ClassOf).Distinct().Take(12);
                return $"{ClassOf(window)} {rect.Right - rect.Left}×{rect.Bottom - rect.Top} at {rect.Left},{rect.Top}" +
                       $"{(topmost ? " topmost" : "")} [{string.Join(", ", children)}]";
            }).ToList();
            return others.Count == 0 ? "none besides the main window" : string.Join("; ", others);
        }

        private delegate bool EnumProc(IntPtr window, IntPtr parameter);

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct GuiThreadInfo
        {
            public int Size, Flags;
            public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
            public Rect CaretRect;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumProc callback, IntPtr parameter);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr parameter);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsChild(IntPtr parent, IntPtr window);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr window, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, System.Text.StringBuilder text, int capacity);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr window, System.Text.StringBuilder text, int capacity);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr window, int index);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr window, out Rect rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    }

    /// <summary>
    /// S5: watches, on its own thread, for a dialog-like window of this process that wasn't visible when it started (the
    /// control's modal dialogs block the UI thread inside Connect). Each one is captured and answered through UI Automation:
    /// Cancel, or Continue once <see cref="Answer"/> says so; closed if no such button exists.
    /// </summary>
    private sealed class DialogSentry : IDisposable
    {
        public const string Cancel = "Cancel";
        public const string Continue = "Continue";
        private static readonly string[] CancelNames = ["Cancel", "Don't connect", "Do not connect", "No", "Close"];
        private static readonly string[] ContinueNames = ["Connect", "Continue", "Yes", "OK", "Allow"];
        private readonly HashSet<IntPtr> _known;
        private readonly List<string> _seen = [];
        private readonly string _folder;
        private readonly string _prefix;
        private readonly Thread _thread;
        private volatile bool _stop;

        public DialogSentry(string folder, string prefix)
        {
            _folder = folder;
            _prefix = prefix;
            _known = [.. Win.ProcessTopLevel(visibleOnly: true)];
            _thread = new Thread(Watch) { IsBackground = true, Name = "S5 dialog sentry" };
            _thread.Start();
        }

        public volatile string Answer = Cancel;

        public int Count
        {
            get { lock (_seen) return _seen.Count; }
        }

        public string Describe()
        {
            lock (_seen) return _seen.Count == 0 ? "none" : string.Join("; ", _seen);
        }

        private void Watch()
        {
            while (!_stop)
            {
                foreach (var window in Win.ProcessTopLevel(visibleOnly: true))
                {
                    if (!_known.Add(window) || !Win.IsDialogLike(window))
                    {
                        continue;
                    }
                    var shot = LiveLabChecks.ScreenshotOf(window, _folder, $"{_prefix}-dialog{Count + 1}.png");
                    var title = Win.Title(window);
                    var answer = Respond(window);
                    lock (_seen) _seen.Add($"'{title}' ({Win.ClassOf(window)}): {answer}; screenshot {shot ?? "-"}");
                }
                Thread.Sleep(200);
            }
        }

        private string Respond(IntPtr window)
        {
            var answer = Answer;
            var wanted = answer == Continue ? ContinueNames : CancelNames;
            try
            {
                var buttons = AutomationElement.FromHandle(window)
                    .FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))
                    .Cast<AutomationElement>().Select(button => (Element: button, Name: button.Current.Name.Replace("&", ""))).ToList();
                var names = string.Join("/", buttons.Select(button => button.Name));
                foreach (var name in wanted)
                {
                    var match = buttons.FirstOrDefault(button => string.Equals(button.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (match.Element is not null && match.Element.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern))
                    {
                        ((InvokePattern)pattern).Invoke();
                        return $"pressed {match.Name} ({answer}); buttons {names}";
                    }
                }
                PostMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
                return $"no {answer} button among {names}; closed";
            }
            catch (Exception exception) when (exception is ElementNotAvailableException or InvalidOperationException or COMException)
            {
                PostMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero);
                return $"UI Automation failed ({exception.GetType().Name}); closed";
            }
        }

        public void Dispose()
        {
            _stop = true;
            _thread.Join(TimeSpan.FromSeconds(5));
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint attach, uint attachTo, [MarshalAs(UnmanagedType.Bool)] bool doAttach);

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr window);

    private enum Keys : ushort
    {
        Cancel = 0x03, Tab = 0x09, Return = 0x0D, Shift = 0x10, Control = 0x11, Alt = 0x12, Escape = 0x1B, Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28,
        B = 0x42, F = 0x46, P = 0x50
    }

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
            ClickAt((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
        }

        public static void ClickAt(int x, int y)
        {
            SetCursorPos(x, y);
            Send([MouseInput(MouseLeftDown), MouseInput(MouseLeftUp)]);
        }

        /// <summary>
        /// A physical Ctrl+Break sends VK_CANCEL with scan code 0x46 and the extended flag (E0 46); the Remote Desktop client
        /// reads scan codes, so Break always gets that pair rather than whatever MapVirtualKey returns for VK_CANCEL.
        /// </summary>
        private const ushort BreakScanCode = 0x46;

        public static string DescribeBreak() =>
            $"VK_CANCEL with scan code 0x{BreakScanCode:X2} and the extended flag (E0 46, a physical Ctrl+Break); " +
            $"MapVirtualKey(VK_CANCEL) gives 0x{MapVirtualKey((uint)Keys.Cancel, 0):X2}";

        private static Input KeyInput(Keys key, bool up)
        {
            var extended = key is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Cancel;
            return new Input
            {
                Type = InputKeyboard,
                Union = new InputUnion
                {
                    Keyboard = new KeyboardInput
                    {
                        VirtualKey = (ushort)key,
                        ScanCode = key == Keys.Cancel ? BreakScanCode : (ushort)MapVirtualKey((uint)key, 0),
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
        /// <summary>The step under way, so a harness exception says where it happened.</summary>
        public void Step(string step) => Note("last step", step);
        public void Pass(string outcome) => (Passed, Outcome) = (true, outcome);
        public void Fail(string outcome) => (Passed, Outcome) = (false, outcome);
    }
}
