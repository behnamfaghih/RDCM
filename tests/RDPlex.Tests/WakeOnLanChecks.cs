using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using RDCM;

/// <summary>
/// A13: Wake-on-LAN per saved connection, under the TD-01 rules: omitted without a MAC address, a before-2.5.0 checkpoint
/// before the first save with one. Synthetic data: MAC addresses from the documentation block 00-00-5E-00-53-xx (RFC 7042)
/// and IPv4 addresses from 192.0.2.0/24. Only <see cref="Sending"/> sends a packet, and only to a UDP socket it binds on
/// 127.0.0.1; the window's checks use a recording sender.
/// </summary>
internal static class WakeOnLanChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags NonPublicStatic = BindingFlags.Static | BindingFlags.NonPublic;
    private const string Mac = "00-00-5E-00-53-01";

    // The shape 1.5.3 wrote: a bare array, no WakeOnLan member.
    private const string Release153Profiles = """
        [{"Id":"3d4e5f60-7182-4934-a5b6-c7d8e9f0a1b2","Name":"Synthetic sleeper","Host":"sleeper.example.invalid","Port":3389,
          "Username":"","Group":"Lab","Notes":"","Tags":[]}]
        """;

    /// <summary>Parsing, the packet, sending, the saved member, its checkpoint, copies, exports, backups and reviews.</summary>
    public static void Storage()
    {
        Parsing();
        Packet();
        Sending();
        var folder = Directory.CreateTempSubdirectory("rdcm-a13-storage-");
        try
        {
            var path = Path.Combine(folder.FullName, "connections.json");
            var checkpoints = Path.Combine(folder.FullName, "profile-recovery", "before-2.5.0");
            File.WriteAllText(path, Release153Profiles);
            var store = new ProfileStore(path, preserveUpgradeCheckpoint: true);
            var profiles = store.Load();
            store.Save(profiles);
            Require(!File.ReadAllText(path).Contains("WakeOnLan", StringComparison.Ordinal) && !Directory.Exists(checkpoints),
                "A connection without Wake-on-LAN writes no member and keeps no 2.5.0 checkpoint.");
            var before = File.ReadAllBytes(path);

            var wake = new ProfileWakeOnLan { MacAddress = "00:00:5e:00:53:01", BroadcastAddress = "192.0.2.255", Port = 7 };
            Require(wake.MacAddress == Mac && wake.IsValid, "A MAC address typed with colons is kept in the form Windows shows.");
            profiles = store.Load();
            profiles[0].WakeOnLan = wake;
            store.Save(profiles);
            var checkpoint = Directory.GetFiles(checkpoints).Single();
            Require(File.ReadAllBytes(checkpoint).SequenceEqual(before), "The first save with it keeps the file it replaced, byte for byte.");
            Require(!Directory.Exists(Path.Combine(folder.FullName, "profile-recovery", "before-2.4.0")),
                "It keeps no RD Gateway checkpoint.");
            var text = File.ReadAllText(path);
            var member = JsonNode.Parse(text)![0]!["WakeOnLan"]!.ToJsonString();
            Require(member == """{"MacAddress":"00-00-5E-00-53-01","BroadcastAddress":"192.0.2.255","Port":7}""" &&
                    new ProfileStore(path).Load().Single().WakeOnLan == wake,
                $"It is saved as connections.json's WakeOnLan member and read back ({member}).");
            var listed = store.GetRecoveryPoints().Single(point => point.UpgradeVersion == "2.5.0");
            Require(listed.DisplayName.StartsWith("Before 2.5.0 profile changes", StringComparison.Ordinal) &&
                    store.ReadRecoveryPoint(listed).Single().WakeOnLan is null, "The checkpoint is listed, verified and holds the connection without it.");
            var restore = store.PreviewRestore(store.Load(), listed);
            Require(restore.CanApply && restore.Rows.Single().Reason == $"Wake-on-LAN: “{Mac} via 192.0.2.255:7” → none.",
                $"Restoring the checkpoint removes it and says so: {restore.Rows.Single().Reason}");

            // A hand-edited file in another accepted form loads in the saved form, so the connection isn't skipped.
            var lower = text.Replace(Mac, "00005e005301", StringComparison.Ordinal);
            File.WriteAllText(path, lower);
            var edited = new ProfileStore(path).Load().Single();
            Require(edited.WakeOnLan == wake && ProfileValidation.Validate(edited, []) is null, "A MAC address in another accepted form still loads.");
            File.WriteAllText(path, text);

            var saved = store.Load().Single();
            var target = new ConnectionProfile();
            typeof(MainWindow).GetMethod("CopyProfile", NonPublicStatic, [typeof(ConnectionProfile), typeof(ConnectionProfile)])!
                .Invoke(null, [saved, target]);
            Require(target.WakeOnLan == wake && saved.Copy().WakeOnLan == wake, "An edit applied to the list and a copy keep it.");
            var export = Path.Combine(folder.FullName, "export.json");
            ProfileStore.Export(export, [saved]);
            Require(ProfileStore.ReadImport(export, out var unrecognised).Single().WakeOnLan == wake && unrecognised is null,
                "A JSON export carries it and this version imports it.");
            const string Named = " Wake-on-LAN “00-00-5E-00-53-01 via 192.0.2.255:7”.";
            var reviewStore = new ProfileStore(Path.Combine(Directory.CreateDirectory(Path.Combine(folder.FullName, "review")).FullName, "connections.json"));
            Require(reviewStore.PreviewImport(reviewStore.Load(), export).Rows.Single() is { Action: "Add" } added &&
                    added.Reason.EndsWith(Named, StringComparison.Ordinal) &&
                    ProfileChangePlan.Restore([], [saved]).Rows.Single() is { Action: "Add" } restored && restored.Reason.EndsWith(Named, StringComparison.Ordinal),
                "A JSON import or a restore that adds a connection says where Wake would send.");
            Require(!ProfileCsv.Serialize([saved]).Contains("53-01", StringComparison.Ordinal) &&
                    !RdpFileExport.Content(saved).Contains("53-01", StringComparison.Ordinal),
                "The CSV inventory and an .rdp file don't (an .rdp file has no such setting).");
            var backup = BackupProfile.Capture(saved);
            Require(backup.UsesSchema4 && !backup.UsesSchema3 && backup.ToNative().WakeOnLan == wake &&
                    !BackupProfile.Capture(new ConnectionProfile { Name = "Plain", Host = "plain.example.invalid" }).UsesSchema4,
                "A workspace backup carries it as profiles schema 4, and only when set.");

            var direct = saved.Copy();
            direct.WakeOnLan = null;
            Require(ProfileIdentity.Differences(direct, saved).SingleOrDefault() == $"Wake-on-LAN: saved “none”, imported “{Mac} via 192.0.2.255:7”",
                $"A duplicate that differs only in Wake-on-LAN says so: {ProfileIdentity.Differences(direct, saved).SingleOrDefault()}");
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        foreach (var (value, label) in new (ProfileWakeOnLan, string)[]
                 {
                     (new() { MacAddress = "00-00-5E-00-53" }, "a short MAC address"),
                     (new() { MacAddress = "FF-FF-FF-FF-FF-FF" }, "the broadcast MAC address"),
                     (new() { MacAddress = Mac, BroadcastAddress = "192.0.2" }, "a short broadcast address"),
                     (new() { MacAddress = Mac, BroadcastAddress = "2001:db8::ff" }, "an IPv6 broadcast address"),
                     (new() { MacAddress = Mac, Port = 0 }, "port 0"),
                     (new() { MacAddress = Mac, Port = 65536 }, "port 65536")
                 })
        {
            Require(ProfileValidation.Validate(new ConnectionProfile { Name = "Bad", Host = "bad.example.invalid", WakeOnLan = value }, []) is
                    { Field: "wake", Message: ProfileWakeOnLan.Limits }, $"A saved Wake-on-LAN with {label} doesn't validate.");
        }
        Require(ProfileValidation.Validate(new ConnectionProfile { Name = "Good", Host = "good.example.invalid",
                WakeOnLan = new ProfileWakeOnLan { MacAddress = Mac, Port = 65535 } }, []) is null, "Port 65535 validates.");
        DroppedByOlderVersion();
    }

    private static void Parsing()
    {
        foreach (var form in new[] { "00-00-5E-00-53-01", "00:00:5e:00:53:01", "0000.5E00.5301", "00005E005301", " 00-00-5e-00-53-01 " })
        {
            Require(ProfileWakeOnLan.TryParseMac(form, out var normalised) && normalised == Mac, $"“{form}” reads as {Mac}.");
        }
        foreach (var bad in new[] { "", "  ", "00-00-5E-00-53", "00-00-5E-00-53-01-02", "00:00-5E:00-53:01", "00-00-5E-00-53-0G",
                     "0000.5E00.530", "00.00.5E.00.53.01", "0-0-5E-0-53-1", "00005E00530", "00 00 5E 00 53 01",
                     "01-00-5E-00-00-FB", "FF-FF-FF-FF-FF-FF", "00-00-00-00-00-00", "00\u200B-00-5E-00-53-01" })
        {
            Require(!ProfileWakeOnLan.TryParseMac(bad, out var refused) && refused == "", $"“{bad}” is refused.");
        }

        foreach (var good in new[] { "255.255.255.255", "192.0.2.255", "192.0.2.0", "127.0.0.1", "10.0.0.255" })
        {
            Require(ProfileWakeOnLan.IsBroadcastAddress(good), $"{good} is a usable IPv4 address.");
        }
        foreach (var bad in new[] { "", "0.0.0.0", "192.0.2", "192.0.2.256", "192.0.2.010", "192.0.2.-1", "192.0.2.255.1", "192.0.2.ff",
                     "2001:db8::ff", "::ffff:192.0.2.255", " 192.0.2.255", "192.0.2.255/24", "broadcast.example.test", "4294967295" })
        {
            Require(!ProfileWakeOnLan.IsBroadcastAddress(bad), $"“{bad}” isn't accepted as an IPv4 broadcast address.");
        }

        ProfileWakeOnLan? Read(string mac, string destination, out string? macError, out string? destinationError) =>
            ProfileWakeOnLan.Read(mac, destination, out macError, out destinationError);
        Require(Read(" ", "", out var noMac, out var noDestination) is null && noMac is null && noDestination is null,
            "Two empty fields are no Wake-on-LAN.");
        Require(Read("00:00:5e:00:53:01", " ", out _, out _) is { MacAddress: Mac, BroadcastAddress: "255.255.255.255", Port: 9, Destination: "" },
            "A MAC address alone sends to 255.255.255.255 on port 9, and the broadcast field stays empty.");
        Require(Read(Mac, "192.0.2.255", out _, out _) is { BroadcastAddress: "192.0.2.255", Port: 9, Destination: "192.0.2.255" } &&
                Read(Mac, "192.0.2.255:7", out _, out _) is { Port: 7, Destination: "192.0.2.255:7" } &&
                Read(Mac, "255.255.255.255:40000", out _, out _) is { Port: 40000, Destination: "255.255.255.255:40000" } &&
                Read(Mac, "192.0.2.255:9", out _, out _) is { Port: 9, Destination: "192.0.2.255" },
            "A broadcast address, with :port only when it isn't 9 (any port from 1 to 65535).");
        Require(Read("", "192.0.2.255", out var missing, out var fine) is null && missing == ProfileWakeOnLan.MacNeeded && fine is null,
            "A broadcast address without a MAC address asks for the MAC address.");
        Require(Read("00-00-5E", "", out var short_, out _) is null && short_ == ProfileWakeOnLan.MacLimits, "A bad MAC address says why.");
        foreach (var bad in new[] { "192.0.2.255:0", "192.0.2.255:65536", "192.0.2.255:", ":7", "192.0.2.255:7:7", "192.0.2.255:+7",
                     "[2001:db8::1]:9", "gateway.example.test", "192.0.2.255 :7" })
        {
            Require(Read(Mac, bad, out var macError, out var destinationError) is null && macError is null &&
                    destinationError == ProfileWakeOnLan.BroadcastLimits, $"The broadcast field “{bad}” is refused and says why.");
        }
    }

    // Six 0xFF bytes, then the MAC address sixteen times: 102 bytes.
    private static void Packet()
    {
        var packet = ProfileWakeOnLan.MagicPacket(Mac);
        var mac = new byte[] { 0x00, 0x00, 0x5E, 0x00, 0x53, 0x01 };
        var expected = Enumerable.Repeat((byte)0xFF, 6).Concat(Enumerable.Repeat(mac, 16).SelectMany(bytes => bytes)).ToArray();
        Require(packet.Length == 102 && packet.SequenceEqual(expected), $"The magic packet is exact: {Convert.ToHexString(packet)}");
        Require(ProfileWakeOnLan.MagicPacket("0000.5e00.5301").SequenceEqual(expected), "Every accepted form gives the same packet.");
        var thrown = false;
        try { ProfileWakeOnLan.MagicPacket("FF-FF-FF-FF-FF-FF"); }
        catch (ArgumentException) { thrown = true; }
        Require(thrown, "No packet is built for an address that isn't a network card's.");
    }

    // The production sender, to a UDP socket bound here on 127.0.0.1 only; then send failures as plain messages.
    private static void Sending()
    {
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        receiver.Client.ReceiveTimeout = 5000;
        var port = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port;
        var wake = new ProfileWakeOnLan { MacAddress = Mac, BroadcastAddress = "127.0.0.1", Port = port };
        Require(new SystemWakeOnLanSender().Send(wake) is null, "Sending to a loopback socket succeeds.");
        var received = new List<byte[]>();
        for (var i = 0; i < SystemWakeOnLanSender.Repeats; i++)
        {
            var from = new IPEndPoint(IPAddress.Any, 0);
            received.Add(receiver.Receive(ref from));
            Require(IPAddress.IsLoopback(from.Address), "The packet came from this computer.");
        }
        Require(SystemWakeOnLanSender.Repeats == 3 && received.All(datagram => datagram.SequenceEqual(ProfileWakeOnLan.MagicPacket(Mac))) &&
                receiver.Available == 0, "The packet arrives three times, exactly, and nothing else.");

        Require(new SystemWakeOnLanSender((_, _, _) => throw new SocketException((int)SocketError.NetworkUnreachable)).Send(wake) ==
                SystemWakeOnLanSender.NoRoute, "No route to the broadcast address is a plain message.");
        Require(new SystemWakeOnLanSender((_, _, _) => throw new SocketException((int)SocketError.AccessDenied)).Send(wake) ==
                SystemWakeOnLanSender.NotSent && new SystemWakeOnLanSender((_, _, _) => throw new InvalidOperationException("synthetic")).Send(wake) ==
                SystemWakeOnLanSender.NotSent, "Any other failure is a plain message too, never a crash, and never quotes the exception.");
        var sent = 0;
        Require(new SystemWakeOnLanSender((_, _, _) => sent++).Send(wake with { Port = 0 }) == ProfileWakeOnLan.Limits && sent == 0,
            "An invalid saved value sends nothing.");
        IPEndPoint? destination = null;
        var times = 0;
        new SystemWakeOnLanSender((_, to, count) => (destination, times) = (to, count)).Send(new ProfileWakeOnLan { MacAddress = Mac });
        Require(destination is { Port: 9 } && destination.Address.Equals(IPAddress.Broadcast) && times == 3,
            "By default the packet goes to 255.255.255.255 on port 9, three times.");
    }

    // When the only later detail is Wake-on-LAN and 1.5.3 saves (dropping it and rotating the previous primary into the
    // backup), this version's next save keeps that backup aside, byte for byte, and says why.
    private static void DroppedByOlderVersion()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-a13-dropped-");
        try
        {
            var path = Path.Combine(folder.FullName, "connections.json");
            var store = new ProfileStore(path);
            store.Save([new ConnectionProfile { Name = "Sleeper", Host = "sleeper.example.invalid", WakeOnLan = new ProfileWakeOnLan { MacAddress = Mac } },
                        new ConnectionProfile { Name = "Plain", Host = "plain.example.invalid" }]);
            var rows = (JsonArray)JsonNode.Parse(File.ReadAllText(path))!;
            foreach (var row in rows) row!.AsObject().Remove("WakeOnLan");
            File.Copy(path, path + ".bak", overwrite: true);
            File.WriteAllText(path, rows.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            var expected = File.ReadAllBytes(path + ".bak");

            var current = new ProfileStore(path);
            current.Save(current.Load());
            Require(current.PreservedBackupHadDroppedDetails && current.PreservedNewerDataPath is { } kept &&
                    File.ReadAllBytes(kept).SequenceEqual(expected),
                "A backup whose only dropped detail is Wake-on-LAN is kept aside, byte for byte, with the reason.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>The editor's section, and Wake in the list's menu and Go to…, with a recording sender (nothing is sent).</summary>
    public static void Desktop()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-a13-desktop-");
        var profiles = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
        List<ConnectionProfile> Saved() => new ProfileStore(Path.Combine(folder.FullName, "connections.json")).Load();
        var sleeper = new ConnectionProfile { Name = "Sleeper", Host = "sleeper.example.invalid",
            WakeOnLan = new ProfileWakeOnLan { MacAddress = Mac, BroadcastAddress = "192.0.2.255", Port = 7 } };
        var plain = new ConnectionProfile { Name = "Always on", Host = "always.example.invalid" };
        profiles.Save([sleeper, plain]);
        var window = new MainWindow(profiles, new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")))
            { ShowActivated = false, ShowInTaskbar = false };
        var sender = new RecordingSender();
        window.WakeSender = sender;
        window.Show();
        try
        {
            var list = (ListBox)window.FindName("ConnectionsList");
            var status = (TextBlock)window.FindName("StatusText");
            var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;
            var command = commands.Get("connection.wake");
            void Select(params ConnectionProfile[] chosen)
            {
                list.SelectedItems.Clear();
                foreach (var profile in chosen) list.SelectedItems.Add(window.Profiles.Single(item => item.Id == profile.Id));
                Idle(window);
            }

            list.SelectedItem = window.Profiles.Single(item => item.Id == plain.Id);
            DisplayPreferenceChecks.Modal<ProfileDialog>(window, commands.Get("connection.edit").Execute, dialog =>
            {
                var expander = (Expander)dialog.FindName("WakeExpander");
                var mac = (TextBox)dialog.FindName("WakeMacBox");
                var destination = (TextBox)dialog.FindName("WakeBroadcastBox");
                Require(!expander.IsExpanded && mac.Text == "" && destination.Text == "", "A connection without it shows the section closed and empty.");
                Require(AutomationProperties.GetName(expander) == "Wake-on-LAN for this connection" &&
                        AutomationProperties.GetHeadingLevel(expander) == AutomationHeadingLevel.Level2 &&
                        new TextBoxAutomationPeer(mac).GetName() == "Network card MAC address (optional)" &&
                        new TextBoxAutomationPeer(destination).GetName() == "Broadcast address (optional)" &&
                        AutomationProperties.GetHelpText(mac).Contains("ipconfig", StringComparison.Ordinal) &&
                        AutomationProperties.GetHelpText(destination).Contains("255.255.255.255", StringComparison.Ordinal) &&
                        new[] { mac, destination }.All(box => box.Focusable && box.IsTabStop),
                    "The section is a level 2 heading, and its fields are named, explained and keyboard reachable.");
                expander.IsExpanded = true;
                destination.Text = "192.0.2.255";
                expander.IsExpanded = false;
                DisplayPreferenceChecks.Invoke((Button)dialog.FindName("SaveProfileButton"));
                var macError = (TextBlock)dialog.FindName("WakeMacError");
                Require(dialog.IsVisible && expander.IsExpanded && macError.Text == ProfileWakeOnLan.MacNeeded && mac.IsKeyboardFocused &&
                        AutomationProperties.GetHelpText(mac) == ProfileWakeOnLan.MacNeeded,
                    "A broadcast address without a MAC address keeps the editor open, says why and focuses the field.");
                mac.Text = "00-00-5E";
                Require(macError.Text.Length == 0, "Typing clears the message.");
                DisplayPreferenceChecks.Invoke((Button)dialog.FindName("SaveProfileButton"));
                Require(dialog.IsVisible && macError.Text == ProfileWakeOnLan.MacLimits, "A bad MAC address says why.");
                mac.Text = "00:00:5e:00:53:02";
                destination.Text = "192.0.2.255:0";
                DisplayPreferenceChecks.Invoke((Button)dialog.FindName("SaveProfileButton"));
                var destinationError = (TextBlock)dialog.FindName("WakeBroadcastError");
                Require(dialog.IsVisible && destinationError.Text == ProfileWakeOnLan.BroadcastLimits && destination.IsKeyboardFocused,
                    "A bad broadcast address or port says why on its field.");
                destination.Text = "192.0.2.255";
                DisplayPreferenceChecks.Invoke((Button)dialog.FindName("SaveProfileButton"));
            });
            Require(Saved().Single(item => item.Id == plain.Id).WakeOnLan ==
                    new ProfileWakeOnLan { MacAddress = "00-00-5E-00-53-02", BroadcastAddress = "192.0.2.255" },
                "A typed MAC address is saved in the form Windows shows, with the broadcast address and port 9.");

            list.SelectedItem = window.Profiles.Single(item => item.Id == sleeper.Id);
            DisplayPreferenceChecks.Modal<ProfileDialog>(window, commands.Get("connection.edit").Execute, dialog =>
            {
                Require(((Expander)dialog.FindName("WakeExpander")).IsExpanded && ((TextBox)dialog.FindName("WakeMacBox")).Text == Mac &&
                        ((TextBox)dialog.FindName("WakeBroadcastBox")).Text == "192.0.2.255:7",
                    "A saved Wake-on-LAN opens the section and shows the MAC address and where the packet goes.");
                ((TextBox)dialog.FindName("WakeMacBox")).Text = "";
                ((TextBox)dialog.FindName("WakeBroadcastBox")).Text = "";
                DisplayPreferenceChecks.Invoke((Button)dialog.FindName("SaveProfileButton"));
            });
            Require(Saved().Single(item => item.Id == sleeper.Id).WakeOnLan is null, "Clearing both fields removes it.");
            list.SelectedItem = window.Profiles.Single(item => item.Id == plain.Id);
            DisplayPreferenceChecks.Modal<ProfileDialog>(window, commands.Get("connection.duplicate").Execute, dialog =>
                DisplayPreferenceChecks.Invoke((Button)dialog.FindName("SaveProfileButton")));
            Require(Saved().Count(item => item.WakeOnLan is not null) == 2, "A duplicate copies it.");

            // Wake: only for selected connections with a MAC address; sends each once, says what it did, never connects.
            var awake = window.Profiles.Single(item => item.Id == sleeper.Id);
            var woken = window.Profiles.Where(item => item.WakeOnLan is not null).ToArray();
            var menu = list.ContextMenu!.Items.OfType<MenuItem>().Single(item => item.Name == "WakeMenuItem");
            Select(awake);
            RaiseContextMenu(list);
            Require(!command.CanExecute() && menu.Visibility == Visibility.Collapsed,
                "Without a MAC address the command is hidden from Go to… and the list's menu.");
            Select(woken[0]);
            RaiseContextMenu(list);
            Require(command.CanExecute() && command.Title == "Wake selected connections" && menu.Visibility == Visibility.Visible &&
                    menu.IsEnabled && (string)menu.Header == "Wake" && AutomationProperties.GetName(menu).Length > 0,
                "With one, the command and the list's menu item are offered.");
            ((IInvokeProvider)new MenuItemAutomationPeer(menu).GetPattern(PatternInterface.Invoke)).Invoke();
            Idle(window);
            Require(sender.Sent.SequenceEqual([woken[0].WakeOnLan!]) && status.Text == $"Wake-up packet sent for {woken[0].Name}." &&
                    window.Tabs.Count == 0, $"The list's menu sends its packet and says so, and connects nothing: {status.Text}");
            Select([.. woken, awake]);
            command.Execute();
            Require(sender.Sent.Count == 3 && sender.Sent.Skip(1).All(sent => woken.Any(item => item.WakeOnLan == sent)) &&
                    status.Text == "Wake-up packets sent for 2 connections. 1 selected has no MAC address.",
                $"Go to… sends one for each selected connection that has a MAC address: {status.Text}");
            sender.Problem = SystemWakeOnLanSender.NoRoute;
            Select(woken[0]);
            command.Execute();
            Require(status.Text == SystemWakeOnLanSender.NoRoute, $"A packet that couldn't be sent says so: {status.Text}");
        }
        finally
        {
            window.Close();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Raises ContextMenuOpening on the list as a right-click on a row or Shift+F10 would.</summary>
    private static void RaiseContextMenu(FrameworkElement target)
    {
        var constructor = typeof(ContextMenuEventArgs).GetConstructors(NonPublicInstance)
            .Single(candidate => candidate.GetParameters().Length == 4);
        target.RaiseEvent((ContextMenuEventArgs)constructor.Invoke([target, true, -1.0, -1.0]));
        Idle(target);
    }

    private sealed class RecordingSender : IWakeOnLanSender
    {
        public List<ProfileWakeOnLan> Sent { get; } = [];
        public string? Problem { get; set; }

        public string? Send(ProfileWakeOnLan wake)
        {
            Sent.Add(wake);
            return Problem;
        }
    }

    private static void Idle(FrameworkElement element) =>
        element.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, element.UpdateLayout);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Wake-on-LAN check failed: {message}");
    }
}
