using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using RDCM;

internal static class SecurityChecks
{
    public static void RunAll(Action<string, Action> run)
    {
        run("security: policy and control evidence must agree before enforcement can be inferred", Authentication);
        run("security: normalized policy observations distinguish absent, unreadable, invalid and scope", Policy);
        run("security: redirection preserves native defaults and refuses an unconfirmed block", Redirection);
        run("security: future credential eligibility requires positive evidence and exact attempt binding", Eligibility);
        run("security: local resource settings survive JSON and import/restore planning", Compatibility);
        run("security: import and restore previews identify local resource choices before applying", ResourceReview);
        run("security: native evidence is refreshed on reconnect and stale proof cannot cross generations", Lifecycle);
        run("security: diagnostics omit unstructured native text and format only known settings", Diagnostics);
    }

    private static void Authentication()
    {
        var requested = ServerAuthentication.RequestedMode;
        var managed = ServerAuthentication.Evaluate(requested, 0, new PolicyDword(PolicyReadState.Configured, 0));
        Check(managed is { Requested: ServerAuthenticationMode.WarnIfUnverified, ControlSetting: ServerAuthenticationMode.Off,
            Effective: ServerAuthenticationMode.Off, Source: ServerAuthenticationSource.MachinePolicy });
        Check(ServerAuthentication.Evaluate(requested, 0, new PolicyDword(PolicyReadState.Configured, 1)).Effective is null);
        Check(ServerAuthentication.Evaluate(requested, null, new PolicyDword(PolicyReadState.Configured, 1)).Effective is null);
        Check(ServerAuthentication.Evaluate(requested, 1, new PolicyDword(PolicyReadState.Unreadable)).Effective is null);
    }

    private static void Policy()
    {
        Check(PolicyDword.From(null, 1).State == PolicyReadState.NotConfigured);
        Check(PolicyDword.From("1", 1).State == PolicyReadState.Invalid);
        Check(PolicyDword.From(2, 1).State == PolicyReadState.Invalid);
        Check(PolicyDword.From(0, 1) == new PolicyDword(PolicyReadState.Configured, 0));
        var missing = new PolicyDword(PolicyReadState.NotConfigured);
        Check(WindowsRdpPolicy.AssessPasswordSaving(missing, PolicyDword.From(1, 1)) == SecurityPolicyState.Denied);
        Check(WindowsRdpPolicy.AssessPasswordSaving(PolicyDword.From(0, 1), PolicyDword.From(1, 1)) == SecurityPolicyState.Unknown);
        Check(WindowsRdpPolicy.AssessPasswordSaving(missing, missing) == SecurityPolicyState.NotConfigured);
        Check(WindowsRdpPolicy.AssessDelegation([missing, missing, missing], universalDeny: false) == SecurityPolicyState.NotConfigured);
        Check(WindowsRdpPolicy.AssessDelegation([PolicyDword.From(1, 1)], universalDeny: true) == SecurityPolicyState.Denied);
        var observed = WindowsRdpPolicy.Read((hive, _, name, max) => (hive, name) switch
        {
            (RegistryHive.LocalMachine, "AuthenticationLevel") => PolicyDword.From(0, max),
            (RegistryHive.LocalMachine, "DenySavedCredentials") => PolicyDword.From(1, max),
            (RegistryHive.CurrentUser, "DisablePasswordSaving") => PolicyDword.From(1, max),
            (RegistryHive.CurrentUser, _) => throw new InvalidOperationException("A machine-only policy was read from user scope."),
            _ => missing
        }, deny => deny == "DenySavedCredentials");
        Check(observed is { ServerIdentity.Value: 0, PasswordSaving: SecurityPolicyState.Denied,
            SavedDelegation: SecurityPolicyState.Denied, DefaultDelegation: SecurityPolicyState.NotConfigured });
    }

    private static void Redirection()
    {
        var native = new Dictionary<RdpResource, int> { [RdpResource.Clipboard] = 1, [RdpResource.Drives] = 0 };
        var writes = 0;
        int? Get(RdpResource resource) => native.TryGetValue(resource, out var value) ? value : null;
        bool Set(RdpResource resource, bool value)
        {
            writes++;
            native[resource] = value ? 1 : 0;
            return true;
        }
        var defaults = RdpRedirection.Apply(null, Get, Set);
        Check(writes == 0 && defaults.Single(row => row.Resource == RdpResource.Clipboard).ControlValue == 1);
        var preferences = new RdpLocalResources { Clipboard = RedirectionPreference.Block, Drives = RedirectionPreference.Allow };
        var explicitSettings = RdpRedirection.Apply(preferences, Get, Set);
        Check(writes == 2 && explicitSettings.Single(row => row.Resource == RdpResource.Clipboard).ControlValue == 0 &&
            explicitSettings.Single(row => row.Resource == RdpResource.Drives).ControlValue == 1);
        var restored = RdpRedirection.Apply(null, Get, Set, preferences, defaults);
        Check(writes == 4 && restored.Single(row => row.Resource == RdpResource.Clipboard).ControlValue == 1 &&
            restored.Single(row => row.Resource == RdpResource.Drives).ControlValue == 0);
        var optional = RdpRedirection.Apply(new() { Printers = RedirectionPreference.Allow }, _ => null, (_, _) => false);
        Check(optional.Single(row => row.Resource == RdpResource.Printers) is { RequestAccepted: false, ControlValue: null });
        try { RdpRedirection.Apply(preferences, _ => 1, (_, _) => true); }
        catch (RdpClientException) { return; }
        throw new InvalidOperationException("An unconfirmed redirection block did not stop the attempt.");
    }

    private static void Eligibility()
    {
        var binding = new CredentialAttemptBinding(Guid.NewGuid(), Guid.NewGuid(), 1, "test.example.com", 3389, "SyntheticUser");
        var proof = new CredentialHandoffEvidence(Evidence.Yes, Evidence.Yes, Evidence.Yes, Evidence.Yes, Evidence.Yes);
        Check(CredentialEligibility.Evaluate(binding, binding, proof).Status == CredentialEligibilityStatus.Eligible);
        Check(CredentialEligibility.Evaluate(binding, binding, proof with { IdentityVerified = Evidence.Unknown }).Status
            == CredentialEligibilityStatus.Unknown);
        foreach (var mismatch in new[]
        {
            binding with { ProfileId = null }, binding with { Generation = 2 }, binding with { AttemptId = Guid.NewGuid() },
            binding with { IsCurrent = false }, binding with { ProfileId = Guid.Empty },
            binding with { Host = "other.example.com" }, binding with { Port = 3390 }, binding with { Username = "Other" }
        })
        {
            Check(CredentialEligibility.Evaluate(binding, mismatch, proof).Status == CredentialEligibilityStatus.Blocked);
        }
        foreach (var denied in new[]
        {
            proof with { IdentityVerified = Evidence.No }, proof with { DelegationPermitted = Evidence.No },
            proof with { SavingPermitted = Evidence.No }, proof with { NativeHandoffSupported = Evidence.No },
            proof with { CredSspInUse = Evidence.No }
        })
        {
            Check(CredentialEligibility.Evaluate(binding, binding, denied).Status == CredentialEligibilityStatus.Blocked);
        }
    }

    private static void Compatibility()
    {
        var profile = new ConnectionProfile { Name = "Fixture", Host = "test.example.com" };
        Check(!JsonSerializer.Serialize(profile).Contains("LocalResources", StringComparison.Ordinal));
        var settings = new RdpLocalResources { Clipboard = RedirectionPreference.Block };
        var directory = Directory.CreateTempSubdirectory("rdcm-security-tests-");
        try
        {
            var target = Path.Combine(directory.FullName, "connections.json");
            var import = Path.Combine(directory.FullName, "import.json");
            var store = new ProfileStore(target);
            store.Save([]);
            profile.LocalResources = settings;
            ProfileStore.Export(import, [profile]);
            store.Apply(store.PreviewImport(store.Load(), import));
            var loaded = store.Load().Single();
            Check(loaded.LocalResources == settings);
            var defaults = new ConnectionProfile { Id = loaded.Id, Name = loaded.Name, Host = loaded.Host };
            Check(ProfileChangePlan.Restore([defaults], [loaded]).Rows.Single().Action == "Replace");
            Check(SessionIdentity.Capture(loaded).LocalResources == settings);
            var invalid = new ConnectionProfile { Name = "Invalid", Host = "invalid.example.com",
                LocalResources = new() { Microphone = (RedirectionPreference)123 } };
            Check(ProfileChangePlan.Import([loaded], [invalid]).Rows.Single().Action == "Skip");
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void Lifecycle()
    {
        var identity = SessionIdentity.Capture(new ConnectionProfile { Name = "Fixture", Host = "test.example.com",
            Username = "Synthetic", LocalResources = new() { Clipboard = RedirectionPreference.Block } });
        var native = new FakeRdpClient
        {
            SecurityObservation = new(1, true, new(new(PolicyReadState.NotConfigured), SecurityPolicyState.NotConfigured,
                SecurityPolicyState.NotConfigured, SecurityPolicyState.NotConfigured),
                [new(RdpResource.Clipboard, RedirectionPreference.Block, 0, true)]),
            AuthenticationType = RdpAuthenticationType.Kerberos
        };
        var controller = new RdpConnectionController(identity, native) { NativeEventsAvailable = true };
        controller.Start();
        var first = controller.Snapshot.Security!;
        Check(first.Native.Generation == 1 && first.AuthenticationType is null &&
            native.LastIdentity?.LocalResources?.Clipboard == RedirectionPreference.Block);
        native.State = RdpConnectionController.NativeConnected;
        controller.OnNativeConnected();
        Check(controller.Snapshot.Security?.AuthenticationType == RdpAuthenticationType.Kerberos);
        controller.OnNativeAutoReconnecting(2308, false, 1, 5);
        Check(controller.Snapshot.Security?.AuthenticationType is null);
        controller.Disconnect();
        controller.Poll();
        Check(controller.Snapshot.Security is null && native.ReplaceCalls == 1);
        native.SecurityObservation = first.Native with { Generation = 2 };
        controller.Reconnect();
        var next = controller.Snapshot.Security!;
        Check(next.AttemptId != first.AttemptId && next.Native.Generation == 2 && next.AuthenticationType is null &&
            native.LastIdentity?.LocalResources == identity.LocalResources);
        Check(next.GetEligibility(controller.Snapshot).Status == CredentialEligibilityStatus.Blocked);
        Check(first.GetEligibility(controller.Snapshot).Reason.Contains("no longer current"));
    }

    private static void ResourceReview()
    {
        var previous = new ConnectionProfile
        {
            Name = "Fixture", Host = "test.example.com",
            LocalResources = new() { Clipboard = RedirectionPreference.Block, Microphone = RedirectionPreference.Block }
        };
        var incoming = new ConnectionProfile
        {
            Id = previous.Id, Name = previous.Name, Host = previous.Host,
            LocalResources = new() { Clipboard = RedirectionPreference.Allow, Drives = RedirectionPreference.Allow }
        };
        var import = ProfileChangePlan.Import([], [incoming]).Rows.Single();
        Check(import.Reason.Contains("Clipboard: Allow") && import.AccessibleName.Contains("Local drives: Allow all"));
        var addedByRestore = ProfileChangePlan.Restore([], [incoming]).Rows.Single();
        Check(addedByRestore.Reason.Contains("Local drives: Allow all"));
        var replacement = ProfileChangePlan.Restore([previous], [incoming]).Rows.Single();
        Check(replacement.Reason.Contains("Clipboard: Block → Allow") &&
            replacement.Reason.Contains("Microphone: Block → Default") &&
            replacement.Reason.Contains("Local drives: Default → Allow all"));
    }

    private static void Diagnostics()
    {
        string[] canaries = ["host-canary", "account-canary", "certificate-canary", "printer-canary", "path-canary", "policy-canary"];
        var identity = SessionIdentity.ForQuickConnect(new("host-canary", 3389, "account-canary"));
        var auth = ServerAuthentication.Evaluate(ServerAuthentication.RequestedMode, 0, 0);
        var native = new NativeSecurityObservation(1, true, new(new(PolicyReadState.Configured, 0),
            SecurityPolicyState.Denied, SecurityPolicyState.Managed, SecurityPolicyState.NotConfigured),
            [new(RdpResource.Clipboard, RedirectionPreference.Block, 0, true)], auth);
        var snapshot = new RdpSessionSnapshot(1, RdpSessionState.Connected, RdpEndReason.None, string.Join(' ', canaries),
            string.Join(' ', canaries), identity, ServerAuthentication: auth, Security: new(Guid.NewGuid(), native, null));
        var report = RdpDiagnosticReport.Build(snapshot, DateTimeOffset.UnixEpoch, "1.0", "Test");
        Check(canaries.All(canary => !report.Contains(canary, StringComparison.OrdinalIgnoreCase)));
        Check(report.Contains("Clipboard: requested Block; control Off") &&
            report.Contains("Authentication policy source: MachinePolicy"));
    }

    public static void Desktop()
    {
        var view = new SessionView();
        var owner = new Window { Content = view, Width = 760, Height = 480, ShowInTaskbar = false };
        var identity = SessionIdentity.ForQuickConnect(new("test.example.com", 3389, ""));
        var auth = ServerAuthentication.Evaluate(ServerAuthentication.RequestedMode, 0, 0);
        view.Apply(new(1, RdpSessionState.Connected, RdpEndReason.None, "Connected", null, identity, ServerAuthentication: auth));
        try
        {
            owner.Show();
            var button = (Button)view.FindName("SecurityButton");
            Check(button.Content as string == "Identity off" && new ButtonAutomationPeer(button).GetName().Contains("isn't checked"));
            var opened = false;
            Exception? failure = null;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var operation = owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                var dialog = owner.OwnedWindows.OfType<SecurityDetailsDialog>().SingleOrDefault();
                try
                {
                    if (dialog is null) return;
                    var rows = ((ItemsControl)dialog.FindName("DetailsRows")).Items.OfType<SecurityDetailRow>().ToArray();
                    Check(rows.First().Description.Contains("Not enforced") && rows.Any(row => row.Name == "Network Level Authentication" && row.Description.Contains("Whether the connection used it, or the computer requires it, isn't reported")));
                    Check(AutomationProperties.GetName((ScrollViewer)dialog.FindName("DetailsScroll")) == "Connection security observations");
                    // The scroll viewer takes focus for scrolling; the list itself isn't a second, unnamed Tab stop.
                    var detailsList = (ItemsControl)dialog.FindName("DetailsRows");
                    Check(!detailsList.Focusable && AutomationProperties.GetName(detailsList) == "Connection security details");
                    Console.WriteLine(FormattableString.Invariant($"PERF security dialog opened in {watch.Elapsed.TotalMilliseconds:F1} ms"));
                    opened = true;
                }
                catch (Exception exception) { failure = exception; }
                finally { dialog?.Close(); }
            });
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            operation.Abort();
            if (failure is not null) throw failure;
            Check(opened);
        }
        finally { owner.Close(); }
    }

    /// <summary>A usual connected session, for the audit and the pictures: nothing in it is out of the ordinary.</summary>
    internal static RdpSessionSnapshot Usual(SessionIdentity identity)
    {
        var auth = ServerAuthentication.Evaluate(ServerAuthentication.RequestedMode, (int)ServerAuthentication.RequestedMode, (int?)null);
        var native = new NativeSecurityObservation(1, true, new(new(PolicyReadState.NotConfigured, null),
            SecurityPolicyState.NotConfigured, SecurityPolicyState.NotConfigured, SecurityPolicyState.NotConfigured),
            [
                new(RdpResource.Clipboard, RedirectionPreference.Default, 1, true), new(RdpResource.Drives, RedirectionPreference.Block, 0, true),
                new(RdpResource.Printers, RedirectionPreference.Default, 1, true), new(RdpResource.Microphone, RedirectionPreference.Default, 0, true)
            ], auth);
        return new(1, RdpSessionState.Connected, RdpEndReason.None, "Connected", null, identity, ServerAuthentication: auth,
            Security: new(Guid.NewGuid(), native, RdpAuthenticationType.Certificate));
    }

    public static void NativeResources()
    {
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reserved.LocalEndPoint!).Port;
        var folder = Directory.CreateTempSubdirectory("rdcm-security-native-");
        try
        {
            var profile = new ConnectionProfile { Name = "Synthetic", Host = "127.0.0.1", Port = port,
                LocalResources = new() { Clipboard = RedirectionPreference.Block } };
            var store = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
            store.Save([profile]);
            var window = new MainWindow(store, new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")))
            { ShowInTaskbar = false, ShowActivated = false };
            try
            {
                window.Show();
                var tabs = (TabControl)window.FindName("WorkspaceTabs");
                var watch = System.Diagnostics.Stopwatch.StartNew();
                typeof(MainWindow).GetMethod("OpenTab", BindingFlags.Instance | BindingFlags.NonPublic,
                    [typeof(ConnectionProfile)])!.Invoke(window, [profile]);
                var saved = (WorkspaceTab)((TabItem)tabs.SelectedItem).Tag;
                WaitForNativeObservation(window, saved);
                Check(saved.Session.Snapshot.Security?.Native.Resources.Single(resource => resource.Resource == RdpResource.Clipboard)
                    is { Requested: RedirectionPreference.Block, ControlValue: 0, RequestAccepted: true });
                Console.WriteLine(FormattableString.Invariant($"PERF real control reached first security observation in {watch.Elapsed.TotalMilliseconds:F1} ms"));
                var previous = saved.Session.Snapshot.Security!.AttemptId;
                window.Profiles.Single().LocalResources = profile.LocalResources! with { Microphone = RedirectionPreference.Block };
                store.Save(window.Profiles);
                saved.View!.ProfileChangedChip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WaitForNativeObservation(window, saved, previous);
                Check(saved.Session.Snapshot.Security?.Native.Resources.Single(resource => resource.Resource == RdpResource.Microphone)
                    is { Requested: RedirectionPreference.Block, ControlValue: 0, RequestAccepted: true });

                typeof(MainWindow).GetMethod("OpenQuickConnect", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window, [new QuickConnectEndpoint("127.0.0.1", port, "")]);
                var temporary = (WorkspaceTab)((TabItem)tabs.SelectedItem).Tag;
                WaitForNativeObservation(window, temporary);
                Check(temporary.Identity.IsTransient &&
                    temporary.Session.Snapshot.Security?.Native.Resources.Single(resource => resource.Resource == RdpResource.Clipboard).Requested
                    == RedirectionPreference.Default);
                Check(temporary.Session.Snapshot.Security?.GetEligibility(temporary.Session.Snapshot).Reason.Contains("Quick Connect") == true);
                var close = typeof(MainWindow).GetMethod("CloseTab", BindingFlags.Instance | BindingFlags.NonPublic)!;
                close.Invoke(window, [temporary, false]);
                close.Invoke(window, [saved, false]);
            }
            finally { window.Close(); }
        }
        finally { folder.Delete(recursive: true); }
    }

    private static void WaitForNativeObservation(MainWindow owner, WorkspaceTab tab, Guid? previous = null)
    {
        bool Ready() => tab.Session.Snapshot.Security is { } security &&
            security.AttemptId != previous && security.Native.Generation == tab.Session.ControlGeneration &&
            security.Native.Resources.Count > 0;
        owner.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => owner.UpdateLayout());
        if (!Ready())
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(30) };
            var deadline = Environment.TickCount64 + 3000;
            timer.Tick += (_, _) =>
            {
                if (Ready() || Environment.TickCount64 >= deadline)
                    frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }
        Check(Ready());
    }

    private static void Check(bool valid)
    {
        if (!valid) throw new InvalidOperationException("Security contract failed.");
    }
}
