using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using RDCM;

/// <summary>
/// B13: an RD Gateway per saved connection, set on the Remote Desktop control's transport settings, under the TD-01 rules:
/// omitted without one, a before-2.4.0 checkpoint before the first save with one. Synthetic data; nothing connects (the
/// gateway lab's b13 scenario connects through a real gateway).
/// </summary>
internal static class GatewayChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags NonPublicStatic = BindingFlags.Static | BindingFlags.NonPublic;
    private const string GatewayHost = "gw.example.test";

    // The shape 1.5.3 wrote: a bare array, no Gateway member.
    private const string Release153Profiles = """
        [{"Id":"5c1d2e3f-4a5b-4c6d-8e7f-9a0b1c2d3e4f","Name":"Synthetic gateway","Host":"app.example.invalid","Port":3389,
          "Username":"","Group":"Lab","Notes":"","Tags":[]}]
        """;

    /// <summary>Parsing, the saved member, its checkpoint, copies, exports, the session identity and the tab's description.</summary>
    public static void Storage()
    {
        Parsing();
        var folder = Directory.CreateTempSubdirectory("rdcm-b13-storage-");
        try
        {
            var path = Path.Combine(folder.FullName, "connections.json");
            var checkpoints = Path.Combine(folder.FullName, "profile-recovery", "before-2.4.0");
            File.WriteAllText(path, Release153Profiles);
            var store = new ProfileStore(path, preserveUpgradeCheckpoint: true);
            var profiles = store.Load();
            store.Save(profiles);
            Require(!File.ReadAllText(path).Contains("Gateway", StringComparison.Ordinal) && !Directory.Exists(checkpoints),
                "A connection without a gateway writes no member and keeps no 2.4.0 checkpoint.");
            var before = File.ReadAllBytes(path);

            var gateway = new ProfileGateway { Host = GatewayHost, UseGatewaySignInForComputer = true };
            profiles = store.Load();
            profiles[0].Gateway = gateway;
            store.Save(profiles);
            var checkpoint = Directory.GetFiles(checkpoints).Single();
            Require(File.ReadAllBytes(checkpoint).SequenceEqual(before), "The first save with a gateway keeps the file it replaced, byte for byte.");
            Require(!Directory.Exists(Path.Combine(folder.FullName, "profile-recovery", "before-2.1.0")),
                "It keeps no administrative session checkpoint.");
            var text = File.ReadAllText(path);
            Require(text.Contains("\"Gateway\": {", StringComparison.Ordinal) && new ProfileStore(path).Load().Single().Gateway == gateway &&
                    !new[] { "password", "credential", "domain" }.Any(word => text.Contains(word, StringComparison.OrdinalIgnoreCase)),
                "It is saved with no sign-in detail and read back.");
            var listed = store.GetRecoveryPoints().Single(point => point.UpgradeVersion == "2.4.0");
            Require(listed.DisplayName.StartsWith("Before 2.4.0 profile changes", StringComparison.Ordinal) &&
                    store.ReadRecoveryPoint(listed).Single().Gateway is null, "The checkpoint is listed, verified and holds the connection without it.");
            var restore = store.PreviewRestore(store.Load(), listed);
            Require(restore.CanApply && restore.Rows.Single().Reason == $"RD Gateway: “{GatewayHost}”, sign-in shared → none.",
                $"Restoring the checkpoint removes the gateway and says so: {restore.Rows.Single().Reason}");

            var saved = store.Load().Single();
            var target = new ConnectionProfile();
            typeof(MainWindow).GetMethod("CopyProfile", NonPublicStatic, [typeof(ConnectionProfile), typeof(ConnectionProfile)])!
                .Invoke(null, [saved, target]);
            Require(target.Gateway == gateway && saved.Copy().Gateway == gateway, "An edit applied to the list and a copy keep it.");
            var export = Path.Combine(folder.FullName, "export.json");
            ProfileStore.Export(export, [saved]);
            Require(ProfileStore.ReadImport(export, out var unrecognised).Single().Gateway == gateway && unrecognised is null,
                "An export carries it and this version imports it.");

            var identity = SessionIdentity.Capture(saved);
            var plain = new ConnectionProfile { Name = "Plain", Host = "plain.example.invalid" };
            Require(identity.Gateway == gateway && SessionIdentity.Capture(plain).Gateway is null &&
                    SessionIdentity.ForQuickConnect(new QuickConnectEndpoint("quick.example.invalid", 3389, "")).Gateway is null,
                "A session started from the connection goes through its gateway; others and Quick Connect never do.");
            Require(WorkspaceTab.Describe(identity).EndsWith($" · through RD Gateway {GatewayHost}", StringComparison.Ordinal) &&
                    !WorkspaceTab.Describe(SessionIdentity.Capture(plain)).Contains("Gateway", StringComparison.Ordinal),
                $"The tab's description says so ({WorkspaceTab.Describe(identity)}).");
            Require(ProfileValidation.Validate(new ConnectionProfile { Name = "Bad", Host = "app.example.invalid",
                    Gateway = new ProfileGateway { Host = "bad host" } }, [])?.Field == "gateway" &&
                    ProfileValidation.Validate(new ConnectionProfile { Name = "Bad port", Host = "app.example.invalid",
                    Gateway = new ProfileGateway { Host = GatewayHost, Port = 0 } }, [])?.Field == "gateway",
                "A saved gateway with an invalid host or port doesn't validate.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
        DroppedByOlderVersion();
        ControlSetting();
        RdpFiles();
        NeverUnseenOrAroundIt();
    }

    // Reviews name a gateway they add, and Check connection never contacts the computer behind one.
    private static void NeverUnseenOrAroundIt()
    {
        var gateway = new ProfileGateway { Host = GatewayHost, UseGatewaySignInForComputer = true };
        var through = new ConnectionProfile { Name = "Through", Host = "internal.example.invalid", Gateway = gateway };
        const string Named = $" Connects through RD Gateway “{GatewayHost}”, sign-in shared.";
        var folder = Directory.CreateTempSubdirectory("rdcm-b13-review-");
        try
        {
            var export = Path.Combine(folder.FullName, "export.json");
            ProfileStore.Export(export, [through]);
            var store = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
            var import = store.PreviewImport(store.Load(), export);
            Require(import.Rows.Single() is { Action: "Add" } row && row.Reason.EndsWith(Named, StringComparison.Ordinal),
                $"A JSON import that adds a connection names its gateway: {import.Rows.Single().Reason}");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
        Require(ProfileChangePlan.Restore([], [through]).Rows.Single() is { Action: "Add" } restored &&
                restored.Reason.EndsWith(Named, StringComparison.Ordinal), "A restore that brings a connection back names its gateway.");
        var direct = through.Copy();
        direct.Gateway = null;
        Require(ProfileIdentity.Differences(direct, through).SingleOrDefault() is { } difference &&
                difference.StartsWith("RD Gateway: saved ", StringComparison.Ordinal) && difference.Contains("(sign-in shared)", StringComparison.Ordinal),
            "A duplicate that differs only in its gateway says so.");

        var probe = new RecordingProbe();
        var batch = new ConnectionCheckBatch([through, new ConnectionProfile { Name = "Direct", Host = "direct.example.invalid" }], probe);
        batch.Start();
        Require(probe.Hosts.SequenceEqual(["direct.example.invalid"]) && batch.Rows[0].Status == "Not checked: through an RD Gateway" &&
                batch.Rows[0].Details == ConnectionRecovery.ThroughGateway && !batch.Rows[0].Answered &&
                batch.Summary == "The connection answered. 1 through an RD Gateway wasn't checked.",
            $"Check connection skips the connection through a gateway and says so: {batch.Summary}");
        var only = new ConnectionCheckBatch([through], probe);
        only.Start();
        Require(probe.Hosts.Count == 1 && only.Summary == "Not checked: the connection goes through an RD Gateway.",
            "A selection of only gateway connections checks nothing.");
    }

    private sealed class RecordingProbe : IReachabilityProbe
    {
        public List<string> Hosts { get; } = [];

        public Task<ReachabilityResult> CheckAsync(string host, int port, TimeSpan timeout, CancellationToken cancellation)
        {
            Hosts.Add(host);
            return Task.FromResult(new ReachabilityResult(NameCheck.Resolved, PortCheck.Open));
        }
    }

    private static void Parsing()
    {
        Require(ProfileGateway.TryParse("  ", false, true, out var none) && none is null, "Empty text is no gateway.");
        Require(ProfileGateway.TryParse($" {GatewayHost} ", false, true, out var plain) &&
                plain is { Host: GatewayHost, Port: 443, BypassForLocalAddresses: false, UseGatewaySignInForComputer: true } &&
                plain.Address == GatewayHost, "A name alone uses port 443, and the address is the name.");
        Require(ProfileGateway.TryParse($"{GatewayHost}:8443", true, false, out var ported) &&
                ported is { Port: 8443, BypassForLocalAddresses: true, UseGatewaySignInForComputer: false } &&
                ported.Address == $"{GatewayHost}:8443" && ProfileGateway.TryParse($"{GatewayHost}:3389", false, false, out var rdpPort) &&
                rdpPort is { Port: 3389, Address: $"{GatewayHost}:3389" } && ProfileGateway.TryParse("[2001:db8::1]", false, false, out var bare6) &&
                bare6 is { Port: 443, Address: "[2001:db8::1]:443" },
            "A port other than 443 is kept and written with the name, 3389 included; IPv6 always has brackets and its port.");
        Require(ProfileGateway.TryParse("[2001:db8::1]:4443", false, false, out var ipv6) && ipv6 is { Host: "2001:db8::1", Port: 4443 } &&
                ipv6.Address == "[2001:db8::1]:4443" && ProfileGateway.TryParse("198.51.100.010", false, false, out var ipv4) &&
                ipv4 is { Host: "198.51.100.8" }, "Addresses are saved in the form RDPlex saves for computers.");
        foreach (var bad in new[] { "gw example.test", "https://gw.example.test", $"{GatewayHost}:0", $"{GatewayHost}:70000",
                     ":443", $"{GatewayHost}/rpc", "gw\u202E.example.test", "-gw.example.test", "gw.example.test:443:1" })
        {
            Require(!ProfileGateway.TryParse(bad, false, false, out var refused) && refused is null, $"“{bad}” is refused.");
        }
    }

    // When the only later detail is a gateway and 1.5.3 saves (dropping it and rotating the previous primary into the
    // backup), this version's next save keeps that backup aside, byte for byte, and says why.
    private static void DroppedByOlderVersion()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-b13-dropped-");
        try
        {
            var path = Path.Combine(folder.FullName, "connections.json");
            var store = new ProfileStore(path);
            store.Save([new ConnectionProfile { Name = "Through", Host = "app.example.invalid", Gateway = new ProfileGateway { Host = GatewayHost } },
                        new ConnectionProfile { Name = "Plain", Host = "plain.example.invalid" }]);
            var rows = (System.Text.Json.Nodes.JsonArray)System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
            foreach (var row in rows) row!.AsObject().Remove("Gateway");
            File.Copy(path, path + ".bak", overwrite: true);
            File.WriteAllText(path, rows.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            var expected = File.ReadAllBytes(path + ".bak");

            var current = new ProfileStore(path);
            current.Save(current.Load());
            Require(current.PreservedBackupHadDroppedDetails && current.PreservedNewerDataPath is { } kept &&
                    File.ReadAllBytes(kept).SequenceEqual(expected),
                "A backup whose only dropped detail is a gateway is kept aside, byte for byte, with the reason.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // The control's transport settings: written and confirmed, or refused (the connection stops); and a fresh control
    // for each change of route.
    private static void ControlSetting()
    {
        var gateway = new ProfileGateway { Host = GatewayHost, Port = 8443, BypassForLocalAddresses = true };
        var wanted = new EmbeddedRdpControl.GatewayTransport($"{GatewayHost}:8443", 2, 1, 4, 0);
        Require(EmbeddedRdpControl.GatewayTransportFor(gateway) == wanted &&
                EmbeddedRdpControl.GatewayTransportFor(gateway with { Port = 443, BypassForLocalAddresses = false, UseGatewaySignInForComputer = true }) ==
                new EmbeddedRdpControl.GatewayTransport(GatewayHost, 1, 1, 4, 1) && EmbeddedRdpControl.GatewayTransportFor(null) is null,
            "A gateway is always used (or only when a direct connection can't be made), with explicit settings, Windows asking for the sign-in, and the sign-in shared as chosen.");

        // What a fresh control reports (the hosted lab's bare control, before any connection).
        var fresh = new EmbeddedRdpControl.GatewayTransport("", 0, 0, 4, 0);
        var direct = new FakeTransport(fresh);
        EmbeddedRdpControl.ApplyGateway(null, direct.Write, direct.Read);
        Require(direct.Writes == 0 && direct.State == fresh, "A connection without a gateway writes nothing, as before B13.");
        var control = new FakeTransport(fresh);
        EmbeddedRdpControl.ApplyGateway(gateway, control.Write, control.Read);
        Require(control.Writes == 1 && control.State == wanted, "A gateway is written and confirmed.");

        bool Stops(ProfileGateway? wantedGateway, FakeTransport fake)
        {
            try { EmbeddedRdpControl.ApplyGateway(wantedGateway, fake.Write, fake.Read); return false; }
            catch (RdpClientException) { return true; }
        }
        Require(Stops(gateway, new FakeTransport(fresh) { Accepts = false }) &&
                Stops(gateway, new FakeTransport(fresh) { Changes = value => value with { UsageMethod = 0 } }) &&
                Stops(gateway, new FakeTransport(fresh) { Changes = value => value with { Hostname = "other.example.test" } }) &&
                Stops(gateway, new FakeTransport(fresh) { Readable = false }),
            "A refused, changed or unconfirmed gateway stops the connection, so it never goes around the gateway.");
        Require(!Stops(gateway, new FakeTransport(fresh) { Changes = value => value with { Hostname = value.Hostname.ToUpperInvariant() } }),
            "The host name's case doesn't matter.");
        Require(Stops(null, new FakeTransport(wanted)) && !Stops(null, new FakeTransport(fresh) { Readable = false }),
            "A control that reports an earlier gateway stops a connection without one; one that can't report connects, as before.");
        var invalid = new FakeTransport(fresh);
        Require(Stops(new ProfileGateway { Host = "bad host" }, invalid) && invalid.Writes == 0 && invalid.Reads == 0,
            "An invalid saved gateway stops the connection before anything is read or written.");

        // Live, a control that connected through a gateway stays in Connecting when it's reused to connect directly, so
        // the controller gives an attempt whose gateway changed a fresh control, and one whose gateway didn't the same.
        var client = new FakeRdpClient();
        var through = SessionIdentity.Capture(new ConnectionProfile { Name = "Routed", Host = "inner.example.test", Gateway = gateway });
        var controller = new RdpConnectionController(through, client) { NativeEventsAvailable = true };
        controller.Start();
        var connects = 1;
        void Connected()
        {
            controller.OnNativeConnecting();
            client.State = RdpConnectionController.NativeConnected;
            controller.OnNativeConnected();
        }
        void ReconnectWith(SessionIdentity identity)
        {
            controller.Reconnect(identity);
            client.State = RdpConnectionController.NativeNotConnected;
            controller.OnNativeDisconnected(1);
            for (var i = 0; i < 3 && client.ConnectCalls == connects; i++) controller.Poll();
        }
        Connected();
        ReconnectWith(through);
        Require(client.ConnectCalls == 2 && client.ReplaceCalls == 0 && client.LastIdentity!.Gateway == gateway,
            "Reconnecting through the same gateway keeps the control.");
        connects = 2;
        Connected();
        // As live, the fresh control isn't ready until its host reports it started; the attempt waits for it.
        client.ReadyAfterReplace = false;
        ReconnectWith(through with { Gateway = null });
        Require(client.ConnectCalls == 2 && client.ReplaceCalls == 1 && controller.State == RdpSessionState.Connecting,
            "Reconnecting directly replaces the control and waits for the fresh one.");
        client.IsReady = true;
        client.ReadyAfterReplace = true;
        controller.Start();
        Require(client.ConnectCalls == 3 && client.ReplaceCalls == 1 && client.LastIdentity!.Gateway is null &&
                controller.State == RdpSessionState.Connecting, "The fresh control connects directly once it started.");
        connects = 3;
        Connected();
        ReconnectWith(through with { Gateway = gateway with { Port = 443 } });
        Require(client.ConnectCalls == 4 && client.ReplaceCalls == 2, "Reconnecting through a gateway again, or another one, also gets a fresh control.");
    }

    private sealed class FakeTransport(EmbeddedRdpControl.GatewayTransport state)
    {
        public EmbeddedRdpControl.GatewayTransport State { get; private set; } = state;
        public bool Accepts { get; init; } = true;
        public bool Readable { get; init; } = true;
        public Func<EmbeddedRdpControl.GatewayTransport, EmbeddedRdpControl.GatewayTransport> Changes { get; init; } = value => value;
        public int Writes { get; private set; }
        public int Reads { get; private set; }

        public bool Write(EmbeddedRdpControl.GatewayTransport values)
        {
            Writes++;
            if (Accepts) State = Changes(values);
            return Accepts;
        }

        public EmbeddedRdpControl.GatewayTransport? Read()
        {
            Reads++;
            return Readable ? State : null;
        }
    }

    // B13 (TD-02): an explicit gateway in an .rdp file is imported; every other gateway combination still skips the file.
    private static void RdpFiles()
    {
        RdpFileResult Parse(string text) => RdpFileImport.Parse("server.rdp", Encoding.UTF8.GetBytes(text));
        const string Explicit = "full address:s:app.example.test\r\ngatewayhostname:s:gw.example.test:8443\r\ngatewayusagemethod:i:1\r\ngatewayprofileusagemethod:i:1\r\n";
        var imported = Parse(Explicit);
        Require(Parse(Explicit.Replace("gatewayusagemethod:i:1", "gatewayusagemethod:I:1")).Profile?.Gateway is not null,
            "A type's case doesn't matter, as for the other lines.");
        Require(imported.Profile?.Gateway == new ProfileGateway { Host = GatewayHost, Port = 8443 } &&
                imported.Note == $"Connects through RD Gateway {GatewayHost}:8443." && !imported.NotApplied.Contains(RdpFileImport.GatewaySignInCategory),
            "A gateway with a port and no sign-in setting is imported, named in the review, and not shared without promptcredentialonce.");
        Require(Parse(Explicit + "gatewaycredentialssource:i:2\r\npromptcredentialonce:i:1\r\n") is
                { Profile.Gateway.UseGatewaySignInForComputer: true } shared && shared.NotApplied.Contains(RdpFileImport.GatewaySignInCategory),
            "A sign-in method RDPlex doesn't apply is listed; promptcredentialonce 1 shares the sign-in.");
        foreach (var (text, reason, label) in new (string, string, string)[]
        {
            (Explicit.Replace("gatewayprofileusagemethod:i:1", "gatewayprofileusagemethod:i:0"), RdpFileImport.RoutingReason, "default gateway settings"),
            (Explicit.Replace("gatewayusagemethod:i:1", "gatewayusagemethod:i:3"), RdpFileImport.RoutingReason, "usage method 3"),
            (Explicit.Replace("gw.example.test:8443", "gw example.test"), RdpFileImport.InvalidGatewayReason, "an invalid gateway name"),
            (Explicit + "gatewaycredentialssource:i:5\r\n", RdpFileImport.RoutingReason, "cookie-based sign-in"),
            (Explicit + "gatewayhostname:s:other.example.test\r\n", RdpFileImport.RoutingReason, "two gateway names"),
            (Explicit + "loadbalanceinfo:s:tsv://MS Terminal Services Plugin.1.Pool\r\n", RdpFileImport.RoutingReason, "load balancing beside it"),
            (Explicit + "gatewayaccesstoken:s:synthetic-token\r\n", RdpFileImport.RoutingReason, "a gateway access token"),
            (Explicit + "kdcproxyname:s:kdc.example.test\r\n", RdpFileImport.RoutingReason, "a KDC proxy beside it"),
            (Explicit.Replace("gw.example.test:8443", ""), RdpFileImport.RoutingReason, "no gateway name"),
            (Explicit.Replace("gatewayusagemethod:i:1", "gatewayusagemethod:s:1"), RdpFileImport.RoutingReason, "a usage method typed as text"),
            (Explicit.Replace("gatewayhostname:s:", "gatewayhostname:i:"), RdpFileImport.InvalidGatewayReason, "a gateway name typed as a number"),
            (Explicit.Replace("gatewayusagemethod:i:1", "gatewayusagemethod:1"), RdpFileImport.RoutingReason, "a usage method without a type"),
            (Explicit + "promptcredentialonce:s:1\r\n", RdpFileImport.RoutingReason, "a shared sign-in typed as text")
        })
        {
            var result = Parse(text);
            Require(result.Profile is null && result.SkipReason == reason, $"An .rdp file with {label} is skipped ({result.SkipReason}).");
        }
        Require(!Parse(Explicit + "gatewayaccesstoken:s:synthetic-token\r\n").SkipReason!.Contains("synthetic-token", StringComparison.Ordinal),
            "A skipped file's reason never repeats its token.");
    }

    /// <summary>The editor's section: named, explained, reachable, validated, saved and duplicated; a new tab's session gets it.</summary>
    public static void Desktop()
    {
        // A reserved loopback port, in case anything connects: nothing listens there. The tabs close before they start.
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reserved.LocalEndPoint!).Port;
        var folder = Directory.CreateTempSubdirectory("rdcm-b13-desktop-");
        var profiles = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
        List<ConnectionProfile> Saved() => new ProfileStore(Path.Combine(folder.FullName, "connections.json")).Load();
        var through = new ConnectionProfile { Name = "Through gateway", Host = "127.0.0.1", Port = port,
            Gateway = new ProfileGateway { Host = GatewayHost, Port = 8443, BypassForLocalAddresses = true } };
        var plain = new ConnectionProfile { Name = "Direct", Host = "127.0.0.1", Port = port };
        profiles.Save([through, plain]);
        var window = new MainWindow(profiles, new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")))
            { ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        try
        {
            var list = (ListBox)window.FindName("ConnectionsList");
            var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;

            list.SelectedItem = window.Profiles.Single(item => item.Id == plain.Id);
            DisplayPreferenceChecks.Modal<ProfileDialog>(window, commands.Get("connection.edit").Execute, dialog =>
            {
                var expander = (Expander)dialog.FindName("GatewayExpander");
                var box = (TextBox)dialog.FindName("GatewayBox");
                var bypass = (CheckBox)dialog.FindName("GatewayBypassBox");
                var share = (CheckBox)dialog.FindName("GatewayShareBox");
                Require(!expander.IsExpanded && box.Text == "" && bypass.IsChecked == false && share.IsChecked == true,
                    "A direct connection shows the section closed and empty, with the sign-in shared as mstsc does by default.");
                Require(AutomationProperties.GetName(expander) == "RD Gateway for this connection" &&
                        AutomationProperties.GetHeadingLevel(expander) == AutomationHeadingLevel.Level2 &&
                        new TextBoxAutomationPeer(box).GetName() == "RD Gateway host (optional)" &&
                        AutomationProperties.GetHelpText(box).Contains("443", StringComparison.Ordinal) &&
                        new CheckBoxAutomationPeer(bypass).GetName() == "Bypass the gateway for local addresses" &&
                        new CheckBoxAutomationPeer(share).GetName() == "Use the gateway sign-in for the remote computer" &&
                        new[] { (Control)box, bypass, share }.All(control => control.Focusable && control.IsTabStop),
                    "The section is a level 2 heading, and its fields are named, explained and keyboard reachable.");
                expander.IsExpanded = true;
                box.Text = "gw example.test";
                DisplayPreferenceChecks.Invoke((Button)dialog.FindName("SaveProfileButton"));
                var error = (TextBlock)dialog.FindName("GatewayError");
                Require(dialog.IsVisible && error.Text == ProfileGateway.Limits && AutomationProperties.GetHelpText(box) == ProfileGateway.Limits,
                    "An invalid gateway keeps the editor open, says why and puts the message on the field.");
                box.Text = GatewayHost;
                Require(error.Text.Length == 0, "Typing clears the message.");
                share.IsChecked = false;
                DisplayPreferenceChecks.Invoke((Button)dialog.FindName("SaveProfileButton"));
            });
            Require(Saved().Single(item => item.Id == plain.Id).Gateway == new ProfileGateway { Host = GatewayHost },
                "A typed gateway is saved with its choices.");

            list.SelectedItem = window.Profiles.Single(item => item.Id == through.Id);
            DisplayPreferenceChecks.Modal<ProfileDialog>(window, commands.Get("connection.edit").Execute, dialog =>
            {
                Require(((Expander)dialog.FindName("GatewayExpander")).IsExpanded &&
                        ((TextBox)dialog.FindName("GatewayBox")).Text == $"{GatewayHost}:8443" &&
                        ((CheckBox)dialog.FindName("GatewayBypassBox")).IsChecked == true &&
                        ((CheckBox)dialog.FindName("GatewayShareBox")).IsChecked == false,
                    "A saved gateway opens the section and shows its address and choices.");
                ((TextBox)dialog.FindName("GatewayBox")).Text = "";
                DisplayPreferenceChecks.Invoke((Button)dialog.FindName("SaveProfileButton"));
            });
            Require(Saved().Single(item => item.Id == through.Id).Gateway is null, "Clearing the host saves a direct connection.");
            list.SelectedItem = window.Profiles.Single(item => item.Id == plain.Id);
            DisplayPreferenceChecks.Modal<ProfileDialog>(window, commands.Get("connection.duplicate").Execute, dialog =>
                DisplayPreferenceChecks.Invoke((Button)dialog.FindName("SaveProfileButton")));
            Require(Saved().Count(item => item.Gateway is not null) == 2, "A duplicate copies it.");

            var close = typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!;
            var open = typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!;
            open.Invoke(window, [window.Profiles.Single(item => item.Id == plain.Id)]);
            var tab = window.Tabs.Single();
            Require(tab.Identity.Gateway is { Host: GatewayHost } &&
                    AutomationProperties.GetHelpText(tab.Container).EndsWith($" · through RD Gateway {GatewayHost}", StringComparison.Ordinal),
                "A new tab's session goes through the gateway, and the tab says so.");
            close.Invoke(window, [tab, false]);
            typeof(MainWindow).GetMethod("OpenQuickConnect", NonPublicInstance)!.Invoke(window, [new QuickConnectEndpoint("127.0.0.1", port, "")]);
            var temporary = window.Tabs.Single();
            Require(temporary.Identity.Gateway is null, "Quick Connect never does.");
            close.Invoke(window, [temporary, false]);
        }
        finally
        {
            window.Close();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            folder.Delete(recursive: true);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"RD Gateway check failed: {message}");
    }
}
