using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Microsoft.Win32;
using RDCM;

/// <summary>
/// D2 (TD-04) live scenarios. <c>d2</c>: a sign-in Windows saved for the host (on the test servers, a temporary
/// domain-password entry the harness writes and deletes) is reused with no prompt on the first connection, a reconnect in
/// the same tab and a new tab, and nothing of it reaches RDCM's data, log or Copy details. <c>d2-prompt</c> (hosted runner
/// only): with no saved sign-in, Windows' prompt offers "Remember me" for a connection and Quick Connect, and doesn't once
/// the DisablePasswordSaving policy is set. Nothing is ever typed into a prompt; every prompt is cancelled.
/// </summary>
internal static partial class LiveScenarioChecks
{
    private const string PasswordSavingPolicyKey = @"Software\Policies\Microsoft\Windows NT\Terminal Services";
    private const string PasswordSavingPolicyValue = "DisablePasswordSaving";
    private static readonly TimeSpan PromptTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Set by the test-server harness: whether a text contains the lent password. The scenario never gets the password, and
    /// only counts the places where the probe matches.
    /// </summary>
    internal static Func<string, bool>? SecretProbe { get; set; }

    private static void ReuseSavedSignIn(string folder, string host, string user, ScenarioResult result)
    {
        var expected = EmbeddedRdpControl.CredentialSavingAllowed(WindowsRdpPolicy.Read().PasswordSaving);
        using var lab = Lab.Open(host, user, name: "Saved sign-in");
        using var prompts = new PromptWatch();

        var first = lab.OpenTab();
        if (first is null)
        {
            result.Fail("no tab opened");
            return;
        }
        result.Note("first connection", WaitForSignIn(lab, first, 1, prompts));
        result.Note("AllowCredentialSaving", ReadSetting(() => RdpExtendedSettings.GetAllowCredentialSaving(Ocx(first.Session)!)));
        var generation = first.Session.ControlGeneration;

        // A reconnect in the same tab, as Reconnect does, on the same control.
        LiveLabChecks.Enter("d2: reconnecting in the same tab", LoginTimeout);
        first.Session.DisconnectSession();
        LiveLabChecks.PumpUntil(() => first.Session.Snapshot.State is RdpSessionState.Disconnected or RdpSessionState.Failed, TimeSpan.FromSeconds(60));
        first.ReconnectTarget!.ReconnectWithIdentity(first.Identity);
        result.Note("reconnect in the same tab", WaitForSignIn(lab, first, 2, prompts) +
                                                 (first.Session.ControlGeneration == generation ? "" : " (control replaced)"));

        // A new tab for the same connection.
        LiveLabChecks.Enter("d2: a new tab", LoginTimeout);
        first.Session.DisconnectSession();
        LiveLabChecks.PumpUntil(() => first.Session.Snapshot.State is RdpSessionState.Disconnected or RdpSessionState.Failed, TimeSpan.FromSeconds(60));
        typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance, [typeof(WorkspaceTab), typeof(bool)])!.Invoke(lab.Window, [first, false]);
        LiveLabChecks.PumpUntil(() => lab.Window.Tabs.Count == 0, TimeSpan.FromSeconds(30));
        var second = lab.OpenTab();
        result.Note("new tab", second is null ? "no tab opened" : WaitForSignIn(lab, second, 1, prompts));
        var details = second is null ? "" : RdpDiagnosticReport.Build(second.Session.Snapshot, DateTimeOffset.Now, "live scenario", "live scenario");
        File.WriteAllText(Path.Combine(folder, "d2-copy-details.txt"), details);
        second?.Session.DisconnectSession();
        LiveLabChecks.PumpUntil(() => lab.Window.Tabs.All(tab => !tab.Session.HasActiveSession), TimeSpan.FromSeconds(30));

        result.Note("sign-in prompts", prompts.Describe());
        var files = lab.Folder.EnumerateFiles("*", SearchOption.AllDirectories).ToList();
        result.Note("RDPlex data files", string.Join(", ", files.Select(file => Path.GetRelativePath(lab.Folder.FullName, file.FullName))));
        string? leaks = null;
        if (SecretProbe is { } probe)
        {
            var places = files.Select(file => (Place: file.Name, Text: ReadShared(file.FullName)))
                .Append((Place: "trace", Text: ReadShared(Path.Combine(folder, "rdcm-trace.log"))))
                .Append((Place: "Copy details", Text: details))
                .Where(place => probe(place.Text)).Select(place => place.Place).ToList();
            leaks = places.Count == 0 ? null : string.Join(", ", places);
            result.Note("password in RDPlex data, trace or Copy details", leaks ?? $"none ({files.Count + 2} places)");
        }
        else
        {
            result.Note("password in RDPlex data, trace or Copy details", "not checked (no password known to this run)");
        }

        var signedIn = result.Observations["first connection"].StartsWith("signed in") &&
                       result.Observations["reconnect in the same tab"].StartsWith("signed in") &&
                       !result.Observations["reconnect in the same tab"].Contains("replaced") &&
                       result.Observations["new tab"].StartsWith("signed in");
        if (signedIn && !prompts.Seen && leaks is null && result.Observations["AllowCredentialSaving"] == expected.ToString())
        {
            result.Pass("the saved sign-in was reused with no prompt on connecting, reconnecting in the same tab and in a new tab; " +
                        $"AllowCredentialSaving {expected}; " + (SecretProbe is null
                            ? "the password wasn't looked for (no password known to this run)"
                            : "the password wasn't in RDPlex's data, trace or Copy details"));
        }
        else
        {
            result.Fail($"signed in each time {signedIn}, prompt {prompts.Seen}, AllowCredentialSaving " +
                        $"{result.Observations["AllowCredentialSaving"]} (expected {expected}), password found in {leaks ?? "none"}");
        }
    }

    /// <summary>
    /// D2 diagnosis: the same saved sign-in with a bare control and no RDCM code (CredSSP, server authentication Warn,
    /// AllowCredentialSaving on), so a result can be told apart from RDCM's. Records the control's events.
    /// </summary>
    private static void ReuseSavedSignInBareControl(string host, string user, ScenarioResult result)
    {
        LiveLabChecks.Enter("d2-bare: connecting", LoginTimeout + TimeSpan.FromSeconds(30));
        using var form = new System.Windows.Forms.Form { Width = 1024, Height = 720, Text = "Bare control, saved sign-in",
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
        RdpExtendedSettings.SetAllowCredentialSaving(control.GetOcx()!, true);
        using var observer = new RawObserver(control.GetOcx()!);
        using var prompts = new PromptWatch();
        var clock = Stopwatch.StartNew();
        client.Connect();
        LiveLabChecks.PumpUntil(() => observer.LoginEntries > 0 || observer.DisconnectedEntries > 0 || prompts.Seen, LoginTimeout);
        LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
        result.Note("raw events", string.Join(", ", observer.Events));
        result.Note("sign-in prompts", prompts.Describe());
        var signedIn = observer.LoginEntries > 0;
        if ((int)client.Connected != 0) client.Disconnect();
        LiveLabChecks.PumpUntil(() => observer.DisconnectedEntries > 0, TimeSpan.FromSeconds(20));
        form.Close();
        LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
        if (signedIn) result.Pass($"the bare control signed in with the saved sign-in after {clock.Elapsed.TotalSeconds:0} s, no prompt");
        else result.Fail($"the bare control didn't sign in (disconnect reasons {string.Join("/", observer.DisconnectReasons)}, prompts {prompts.Describe()})");
    }

    /// <summary>Waits for the tab's first control to report its <paramref name="logins"/>th sign-in; a prompt ends the wait.</summary>
    private static string WaitForSignIn(Lab lab, WorkspaceTab tab, int logins, PromptWatch prompts)
    {
        LiveLabChecks.Enter("d2: waiting for the sign-in", LoginTimeout);
        var clock = Stopwatch.StartNew();
        LiveLabChecks.PumpUntil(() => prompts.Seen || lab.LoginCount(tab) >= logins ||
                                      tab.Session.Snapshot.State == RdpSessionState.Failed ||
                                      (tab.Session.Snapshot.State == RdpSessionState.Disconnected && clock.Elapsed.TotalSeconds > 10), LoginTimeout);
        LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
        return lab.LoginCount(tab) >= logins && tab.Session.Snapshot.State == RdpSessionState.Connected
            ? $"signed in after {clock.Elapsed.TotalSeconds:0} s"
            : $"not signed in after {clock.Elapsed.TotalSeconds:0} s: {DescribeUnconnected(tab.Session)}; prompts {prompts.Describe()}; " +
              $"raw events {lab.RawEvents(tab)}";
    }

    private static void SignInPrompt(string host, string user, ScenarioResult result)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
        {
            result.Fail("refused: d2-prompt sets a user policy, so it runs only on a disposable GitHub-hosted runner");
            return;
        }
        // The runner's own address: Windows holds the lab's sign-in for its name only, so this connection has none.
        var address = Dns.GetHostAddresses(host).FirstOrDefault(item => item.AddressFamily == AddressFamily.InterNetwork &&
                                                                         !IPAddress.IsLoopback(item));
        if (address is null)
        {
            result.Fail("the runner's IPv4 address wasn't found");
            return;
        }
        result.Note("profile, no policy", PromptOffers(address.ToString(), user, quickConnect: false, policy: false));
        result.Note("Quick Connect, no policy", PromptOffers(address.ToString(), user, quickConnect: true, policy: false));
        result.Note("profile, DisablePasswordSaving", PromptOffers(address.ToString(), user, quickConnect: false, policy: true));
        result.Note("Quick Connect, DisablePasswordSaving", PromptOffers(address.ToString(), user, quickConnect: true, policy: true));
        var offered = result.Observations["profile, no policy"].StartsWith("AllowCredentialSaving True; Remember me offered") &&
                      result.Observations["Quick Connect, no policy"].StartsWith("AllowCredentialSaving True; Remember me offered");
        var hidden = result.Observations["profile, DisablePasswordSaving"].StartsWith("AllowCredentialSaving False; Remember me not offered") &&
                     result.Observations["Quick Connect, DisablePasswordSaving"].StartsWith("AllowCredentialSaving False; Remember me not offered");
        if (offered && hidden)
        {
            result.Pass("Windows' prompt offered Remember me for a connection and Quick Connect, and not under DisablePasswordSaving; every prompt was cancelled");
        }
        else
        {
            result.Fail($"offered without the policy {offered}, hidden with it {hidden}");
        }
    }

    /// <summary>One tab with no saved sign-in: what the control was told, and whether Windows' prompt offers Remember me.</summary>
    private static string PromptOffers(string address, string user, bool quickConnect, bool policy)
    {
        using var lab = Lab.Open(address, user, name: "No saved sign-in");
        LiveLabChecks.Enter($"d2-prompt: {(quickConnect ? "Quick Connect" : "profile")}, policy {policy}", TimeSpan.FromSeconds(150));
        var restore = policy ? SetPasswordSavingPolicy() : null;
        if (restore is not null) LiveLabChecks.OnStall(restore);
        // Before the tab opens: the control shows the prompt in a modal loop inside its first connection attempt.
        using var prompts = new PromptWatch();
        try
        {
            if (quickConnect)
            {
                typeof(MainWindow).GetMethod("OpenQuickConnect", NonPublicInstance)!
                    .Invoke(lab.Window, [new QuickConnectEndpoint(address, 3389, user)]);
            }
            else
            {
                lab.OpenTab();
            }
            var tab = lab.Window.Tabs.SingleOrDefault();
            if (tab is null)
            {
                return "no tab opened";
            }
            LiveLabChecks.PumpUntil(() => prompts.Seen ||
                                          tab.Session.Snapshot.State is RdpSessionState.Failed or RdpSessionState.Connected, PromptTimeout);
            LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
            var setting = Ocx(tab.Session) is { } control ? ReadSetting(() => RdpExtendedSettings.GetAllowCredentialSaving(control)) : "no control";
            var boxes = prompts.CheckBoxes();
            LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State is not (RdpSessionState.Connecting or RdpSessionState.Connected), TimeSpan.FromSeconds(30));
            var remember = boxes.Any(name => name.StartsWith("Remember", StringComparison.OrdinalIgnoreCase));
            // "Not offered" counts only for a prompt that was read and cancelled: no prompt, an unreadable one or one that
            // couldn't be cancelled says nothing about the check box.
            var answer = remember ? "offered"
                : !prompts.Seen ? "unknown (no prompt)"
                : !prompts.AllRead ? "unknown (prompt not read)"
                : "not offered";
            return $"AllowCredentialSaving {setting}; Remember me {answer}; prompt {prompts.Describe()}; " +
                   $"check boxes [{string.Join(", ", boxes)}]; tab {tab.Session.Snapshot.State}";
        }
        finally
        {
            if (restore is not null)
            {
                restore();
                LiveLabChecks.RemoveOnStall(restore);
            }
        }
    }

    /// <summary>DisablePasswordSaving = 1 for this (throwaway) user; the action puts the value back as it was.</summary>
    private static Action SetPasswordSavingPolicy()
    {
        using var key = Registry.CurrentUser.CreateSubKey(PasswordSavingPolicyKey, writable: true);
        var previous = key.GetValue(PasswordSavingPolicyValue);
        key.SetValue(PasswordSavingPolicyValue, 1, RegistryValueKind.DWord);
        return () =>
        {
            using var restore = Registry.CurrentUser.CreateSubKey(PasswordSavingPolicyKey, writable: true);
            if (previous is null) restore.DeleteValue(PasswordSavingPolicyValue, throwOnMissingValue: false);
            else restore.SetValue(PasswordSavingPolicyValue, previous, RegistryValueKind.DWord);
        };
    }

    private static string ReadShared(string path)
    {
        try
        {
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return reader.ReadToEnd();
        }
        catch (IOException)
        {
            return "";
        }
    }

    /// <summary>
    /// Windows' credential prompt: in this process (class "Credential Dialog Xaml Host", as the control shows it) or in
    /// CredentialUIBroker.exe. The control shows it in a modal loop inside its own call, so this watches from a background
    /// thread: it reads the prompt's check boxes through UI Automation, then closes it like its Cancel button. Nothing is
    /// typed and titles aren't recorded.
    /// </summary>
    private sealed class PromptWatch : IDisposable
    {
        private const string PromptClass = "Credential Dialog Xaml Host";
        private readonly CancellationTokenSource _stop = new();
        private readonly Thread _thread;
        private readonly object _lock = new();
        private readonly List<string> _seen = [];
        private readonly List<string> _boxes = [];

        public PromptWatch()
        {
            _thread = new Thread(Watch) { IsBackground = true, Name = "D2 prompt watch" };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }

        private bool _unread;

        public bool Seen { get { lock (_lock) return _seen.Count > 0; } }

        /// <summary>Every prompt seen was read and cancelled through its own Cancel button.</summary>
        public bool AllRead { get { lock (_lock) return _seen.Count > 0 && !_unread; } }

        public string Describe() { lock (_lock) return _seen.Count == 0 ? "none" : string.Join(", ", _seen.Distinct()); }

        /// <summary>Each check box of the prompts seen, as "name (on|off)".</summary>
        public List<string> CheckBoxes() { lock (_lock) return [.. _boxes]; }

        private void Watch()
        {
            try
            {
                WatchUntilStopped();
            }
            catch (Exception exception)
            {
                // A prompt closing mid-read (or any other surprise) ends the watch; it never ends the process.
                lock (_lock) _unread = true;
                Trace.WriteLine($"D2 prompt watch stopped: {exception.GetType().Name}.");
            }
        }

        private void WatchUntilStopped()
        {
            var stop = _stop.Token.WaitHandle;
            while (!stop.WaitOne(300))
            {
                List<IntPtr> windows;
                try
                {
                    windows = PromptWindows();
                }
                catch (Exception exception) when (exception is ElementNotAvailableException or InvalidOperationException or COMException)
                {
                    continue; // a broker window closed while it was listed; look again
                }
                foreach (var window in windows)
                {
                    if (_stop.IsCancellationRequested) return;
                    lock (_lock) _seen.Add("Windows' credential prompt");
                    Trace.WriteLine("D2 prompt watch: a credential prompt is open; reading it and pressing Cancel.");
                    var boxes = ReadAndCancel(window);
                    Trace.WriteLine($"D2 prompt watch: {string.Join("; ", boxes)}.");
                    lock (_lock)
                    {
                        _boxes.AddRange(boxes.Where(line => !line.StartsWith("cancel", StringComparison.Ordinal) && line != "read done"));
                        _unread |= !boxes.Contains("read done") || !boxes.Contains("cancel pressed") ||
                                   boxes.Any(line => line.StartsWith("unreadable", StringComparison.Ordinal));
                    }
                    Thread.Sleep(2000);
                    if (IsWindowVisible(window))
                    {
                        // Cancel wasn't reachable: close it as its title bar's close button would.
                        Trace.WriteLine("D2 prompt watch: still open; sending SC_CLOSE.");
                        PostMessage(window, 0x0112, new IntPtr(0xF060), IntPtr.Zero);
                        Thread.Sleep(2000);
                    }
                }
            }
        }

        /// <summary>
        /// Read from another process (Windows PowerShell's UI Automation client), as a screen reader would: a client in this
        /// process waits forever on the prompt, which runs on this process's UI thread inside the control's call.
        /// </summary>
        private static List<string> ReadAndCancel(IntPtr window)
        {
            // -Command takes no arguments after the script, so the handle (a number) is part of the text.
            var script =
                "$ErrorActionPreference = 'Stop'; Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes; " +
                $"$w = [Windows.Automation.AutomationElement]::FromHandle([IntPtr][long]{window.ToInt64()}); " +
                "$c = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::CheckBox); " +
                "foreach ($b in $w.FindAll([Windows.Automation.TreeScope]::Descendants, $c)) { " +
                "$t = $b.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState; " +
                "'{0} ({1})' -f $b.Current.Name, $(if ($t -eq 'On') { 'on' } else { 'off' }) }; " +
                "$n = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'Cancel'); " +
                "'read done'; $x = $w.FindFirst([Windows.Automation.TreeScope]::Descendants, $n); " +
                "if ($x) { $x.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); 'cancel pressed' } else { 'cancel not found' }";
            var start = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
            };
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", script })
            {
                start.ArgumentList.Add(argument);
            }
            try
            {
                using var reader = Process.Start(start)!;
                var output = reader.StandardOutput.ReadToEndAsync();
                _ = reader.StandardError.ReadToEndAsync(); // drained, never printed
                if (!reader.WaitForExit(20000))
                {
                    reader.Kill();
                    return ["unreadable (timeout)"];
                }
                return [.. output.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                return [$"unreadable ({exception.GetType().Name})"];
            }
        }

        private static List<IntPtr> PromptWindows()
        {
            var found = LiveLabChecks.VisibleProcessWindows().Where(window => LiveLabChecks.WindowClass(window) == PromptClass).ToList();
            foreach (var process in Process.GetProcessesByName("CredentialUIBroker"))
            {
                using (process)
                {
                    found.AddRange(AutomationElement.RootElement.FindAll(TreeScope.Children,
                            new PropertyCondition(AutomationElement.ProcessIdProperty, process.Id)).Cast<AutomationElement>()
                        .Select(element => new IntPtr(element.Current.NativeWindowHandle))
                        .Where(OwnedHere));
                }
            }
            return found;
        }

        /// <summary>
        /// A broker prompt counts only when a window of this process owns it, so another program's prompt on the owner's PC
        /// is never read or cancelled. On a disposable GitHub-hosted runner every broker prompt is this run's.
        /// </summary>
        private static bool OwnedHere(IntPtr window)
        {
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
                Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted") return true;
            var owner = GetWindow(window, 4); // GW_OWNER
            if (owner == IntPtr.Zero) return false;
            GetWindowThreadProcessId(owner, out var processId);
            return processId == (uint)Environment.ProcessId;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr window, uint command);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        public void Dispose()
        {
            _stop.Cancel();
            // A reader can take up to 20 s; if the thread is still busy the token source isn't disposed (its wait handle's
            // SafeHandle is released by its own finaliser), so the thread never sees it disposed.
            if (_thread.Join(TimeSpan.FromSeconds(30))) _stop.Dispose();
        }

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);
    }
}
