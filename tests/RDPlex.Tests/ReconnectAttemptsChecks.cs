using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using RDCM;

/// <summary>
/// B10: the maximum reconnect attempts per saved connection, under the TD-01 rules: omitted when empty, the before-2.4.0
/// checkpoint (shared with B13) before the first save with it. Synthetic data; nothing connects.
/// </summary>
internal static class ReconnectAttemptsChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags NonPublicStatic = BindingFlags.Static | BindingFlags.NonPublic;

    // The shape 1.5.3 wrote: a bare array, no ReconnectAttempts member.
    private const string Release153Profiles = """
        [{"Id":"5a1c2d3e-4f50-4617-8293-a4b5c6d7e8f9","Name":"Synthetic reconnect","Host":"reconnect.example.invalid","Port":3389,
          "Username":"","Group":"Lab","Notes":"","Tags":[]}]
        """;

    /// <summary>The saved member, its checkpoint, validation, copies, exports, backups, the session and the control.</summary>
    public static void Storage()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-b10-storage-");
        try
        {
            var path = Path.Combine(folder.FullName, "connections.json");
            var checkpoints = Path.Combine(folder.FullName, "profile-recovery", "before-2.4.0");
            File.WriteAllText(path, Release153Profiles);
            var store = new ProfileStore(path, preserveUpgradeCheckpoint: true);
            var profiles = store.Load();
            store.Save(profiles);
            Require(!File.ReadAllText(path).Contains("ReconnectAttempts", StringComparison.Ordinal) && !Directory.Exists(checkpoints),
                "A connection that leaves Remote Desktop's setting writes no member and keeps no 2.4.0 checkpoint.");
            var before = File.ReadAllBytes(path);

            // 0 is a choice (never reconnect), so it's written, unlike an empty field.
            profiles = store.Load();
            profiles[0].ReconnectAttempts = 0;
            store.Save(profiles);
            var checkpoint = Directory.GetFiles(checkpoints).Single();
            Require(File.ReadAllBytes(checkpoint).SequenceEqual(before), "The first save with it keeps the file it replaced, byte for byte.");
            Require(File.ReadAllText(path).Contains("\"ReconnectAttempts\": 0", StringComparison.Ordinal) &&
                    new ProfileStore(path).Load().Single().ReconnectAttempts == 0, "0 is saved and read back.");
            var listed = store.GetRecoveryPoints().Single(point => point.UpgradeVersion == "2.4.0");
            var restore = store.PreviewRestore(store.Load(), listed);
            Require(restore.CanApply && restore.Rows.Single().Reason == "Maximum reconnect attempts: 0 → Remote Desktop's setting.",
                $"Restoring the checkpoint puts back Remote Desktop's setting and says so: {restore.Rows.Single().Reason}");

            var saved = new ProfileStore(path).Load().Single();
            var target = new ConnectionProfile();
            typeof(MainWindow).GetMethod("CopyProfile", NonPublicStatic, [typeof(ConnectionProfile), typeof(ConnectionProfile)])!
                .Invoke(null, [saved, target]);
            Require(target.ReconnectAttempts == 0 && saved.Copy().ReconnectAttempts == 0, "An edit applied to the list and a copy keep it.");
            var export = Path.Combine(folder.FullName, "export.json");
            ProfileStore.Export(export, [saved]);
            Require(ProfileStore.ReadImport(export, out var unrecognised).Single().ReconnectAttempts == 0 && unrecognised is null,
                "An export carries it and this version imports it.");
            var backup = BackupProfile.Capture(saved);
            Require(backup.UsesSchema3 && backup.ToNative().ReconnectAttempts == 0 &&
                    !BackupProfile.Capture(new ConnectionProfile { Name = "Plain", Host = "plain.example.invalid" }).UsesSchema3,
                "A workspace backup carries it as profiles schema 3, and only when set.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        foreach (var (value, valid) in new (int?, bool)[] { (null, true), (0, true), (200, true), (-1, false), (201, false) })
        {
            var issue = ProfileValidation.Validate(new ConnectionProfile { Name = "Range", Host = "range.example.invalid", ReconnectAttempts = value }, []);
            Require(valid ? issue is null : issue is { Field: "reconnect", Message: ConnectionProfile.ReconnectAttemptsLimits },
                $"{value?.ToString() ?? "empty"} is {(valid ? "valid" : "refused with the range")}.");
        }
        var five = new ConnectionProfile { Name = "Five", Host = "five.example.invalid", ReconnectAttempts = 5 };
        var unset = five.Copy();
        unset.ReconnectAttempts = null;
        Require(ProfileIdentity.Differences(unset, five).SingleOrDefault() == "Maximum reconnect attempts: saved \u201CRemote Desktop's setting\u201D, imported \u201C5\u201D",
            $"A duplicate that differs only here says so: {ProfileIdentity.Differences(unset, five).SingleOrDefault()}");
        Require(SessionIdentity.Capture(five).ReconnectAttempts == 5 &&
                SessionIdentity.ForQuickConnect(new QuickConnectEndpoint("quick.example.invalid", 3389, "")).ReconnectAttempts is null,
            "A session started from the connection gets it; Quick Connect keeps Remote Desktop's setting.");
        DroppedByOlderVersion();
        ControlSetting();
    }

    // When the only later detail is the reconnect attempts and 1.5.3 saves (dropping it and rotating the previous primary
    // into the backup), this version's next save keeps that backup aside, byte for byte, and says why.
    private static void DroppedByOlderVersion()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-b10-dropped-");
        try
        {
            var path = Path.Combine(folder.FullName, "connections.json");
            var store = new ProfileStore(path);
            store.Save([new ConnectionProfile { Name = "Never", Host = "never.example.invalid", ReconnectAttempts = 0 },
                        new ConnectionProfile { Name = "Plain", Host = "plain.example.invalid" }]);
            var rows = (System.Text.Json.Nodes.JsonArray)System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
            foreach (var row in rows) row!.AsObject().Remove("ReconnectAttempts");
            File.Copy(path, path + ".bak", overwrite: true);
            File.WriteAllText(path, rows.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            var expected = File.ReadAllBytes(path + ".bak");

            var current = new ProfileStore(path);
            current.Save(current.Load());
            Require(current.PreservedBackupHadDroppedDetails && current.PreservedNewerDataPath is { } kept &&
                    File.ReadAllBytes(kept).SequenceEqual(expected),
                "A backup whose only dropped detail is the reconnect attempts is kept aside, byte for byte, with the reason.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // The control's setting: written for a number (0 turns automatic reconnection off), and the control's own setting
    // put back for a later connection on it without one. A refusal is logged; the connection goes ahead.
    private static void ControlSetting()
    {
        // Remote Desktop's own setting on Windows 11 and Windows Server 2022.
        var own = new EmbeddedRdpControl.ReconnectSettings(true, 5);
        var state = own;
        var writes = 0;
        var accepts = true;
        bool Write(EmbeddedRdpControl.ReconnectSettings values)
        {
            writes++;
            if (accepts) state = values;
            return accepts;
        }
        EmbeddedRdpControl.ApplyReconnectAttempts(null, Write);
        Require(writes == 0 && state == own, "Without a number nothing is written, as before B10.");
        EmbeddedRdpControl.ApplyReconnectAttempts(12, Write);
        Require(state == new EmbeddedRdpControl.ReconnectSettings(true, 12), "A number is written.");
        EmbeddedRdpControl.ApplyReconnectAttempts(0, Write);
        Require(state == new EmbeddedRdpControl.ReconnectSettings(false, 0), "0 turns automatic reconnection off.");
        accepts = false;
        EmbeddedRdpControl.ApplyReconnectAttempts(7, Write);
        Require(state == new EmbeddedRdpControl.ReconnectSettings(false, 0) && writes == 3,
            "A refused number leaves the control as it was and the connection goes ahead.");

        // The controller gives an attempt without a number a fresh control once its control was given one, so the
        // control's own setting comes back without being read; other attempts keep the control.
        var client = new FakeRdpClient();
        var limited = SessionIdentity.Capture(new ConnectionProfile { Name = "Limited", Host = "limited.example.test", ReconnectAttempts = 5 });
        var controller = new RdpConnectionController(limited, client) { NativeEventsAvailable = true };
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
        ReconnectWith(limited with { ReconnectAttempts = 0 });
        Require(client.ConnectCalls == 2 && client.ReplaceCalls == 0 && client.LastIdentity!.ReconnectAttempts == 0,
            "Another number keeps the control.");
        connects = 2;
        Connected();
        client.ReadyAfterReplace = false;
        ReconnectWith(limited with { ReconnectAttempts = null });
        Require(client.ConnectCalls == 2 && client.ReplaceCalls == 1 && controller.State == RdpSessionState.Connecting,
            "Without a number the control is replaced, and the attempt waits for the fresh one.");
        client.IsReady = true;
        client.ReadyAfterReplace = true;
        controller.Start();
        Require(client.ConnectCalls == 3 && client.ReplaceCalls == 1 && client.LastIdentity!.ReconnectAttempts is null,
            "The fresh control connects with Remote Desktop's own setting.");
        connects = 3;
        Connected();
        ReconnectWith(limited with { ReconnectAttempts = null });
        Require(client.ConnectCalls == 4 && client.ReplaceCalls == 1, "A control never given a number is kept.");
        connects = 4;
        Connected();
        ReconnectWith(limited with { ReconnectAttempts = 9 });
        Require(client.ConnectCalls == 5 && client.ReplaceCalls == 1, "Setting a number keeps the control.");
    }

    /// <summary>The editor's field: named, explained, reachable, validated, saved and duplicated; a new tab's session gets it.</summary>
    public static void Desktop()
    {
        // A reserved loopback port, in case anything connects: nothing listens there. The tabs close before they start.
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reserved.LocalEndPoint!).Port;
        var folder = Directory.CreateTempSubdirectory("rdcm-b10-desktop-");
        var profiles = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
        List<ConnectionProfile> Saved() => new ProfileStore(Path.Combine(folder.FullName, "connections.json")).Load();
        var limited = new ConnectionProfile { Name = "Limited", Host = "127.0.0.1", Port = port, ReconnectAttempts = 50 };
        var plain = new ConnectionProfile { Name = "Plain", Host = "127.0.0.1", Port = port };
        profiles.Save([limited, plain]);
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
                var box = (TextBox)dialog.FindName("ReconnectAttemptsBox");
                Require(box.Text == "", "A connection without a number shows the field empty.");
                Require(new TextBoxAutomationPeer(box).GetName() == "Maximum reconnect attempts (optional)" &&
                        AutomationProperties.GetHelpText(box).Contains("200", StringComparison.Ordinal) && box.Focusable && box.IsTabStop,
                    "The field is named, explained and keyboard reachable.");
                box.Text = "201";
                DisplayPreferenceChecks.Invoke((Button)dialog.FindName("SaveProfileButton"));
                var error = (TextBlock)dialog.FindName("ReconnectAttemptsError");
                Require(dialog.IsVisible && error.Text == ConnectionProfile.ReconnectAttemptsLimits &&
                        AutomationProperties.GetHelpText(box) == ConnectionProfile.ReconnectAttemptsLimits,
                    "A number out of range keeps the editor open, says why and puts the message on the field.");
                box.Text = "x1";
                Require(error.Text.Length == 0, "Typing clears the message.");
                DisplayPreferenceChecks.Invoke((Button)dialog.FindName("SaveProfileButton"));
                Require(dialog.IsVisible && error.Text == ConnectionProfile.ReconnectAttemptsLimits, "Text that isn't a number is refused the same way.");
                box.Text = "0";
                DisplayPreferenceChecks.Invoke((Button)dialog.FindName("SaveProfileButton"));
            });
            Require(Saved().Single(item => item.Id == plain.Id).ReconnectAttempts == 0, "A typed number is saved, 0 included.");

            list.SelectedItem = window.Profiles.Single(item => item.Id == limited.Id);
            DisplayPreferenceChecks.Modal<ProfileDialog>(window, commands.Get("connection.edit").Execute, dialog =>
            {
                var box = (TextBox)dialog.FindName("ReconnectAttemptsBox");
                Require(box.Text == "50", "A saved number is shown.");
                box.Text = " ";
                DisplayPreferenceChecks.Invoke((Button)dialog.FindName("SaveProfileButton"));
            });
            Require(Saved().Single(item => item.Id == limited.Id).ReconnectAttempts is null, "Clearing the field saves Remote Desktop's setting.");
            list.SelectedItem = window.Profiles.Single(item => item.Id == plain.Id);
            DisplayPreferenceChecks.Modal<ProfileDialog>(window, commands.Get("connection.duplicate").Execute, dialog =>
                DisplayPreferenceChecks.Invoke((Button)dialog.FindName("SaveProfileButton")));
            Require(Saved().Count(item => item.ReconnectAttempts == 0) == 2, "A duplicate copies it.");

            var close = typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!;
            var open = typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!;
            open.Invoke(window, [window.Profiles.Single(item => item.Id == plain.Id)]);
            var tab = window.Tabs.Single();
            Require(tab.Identity.ReconnectAttempts == 0, "A new tab's session gets the number.");
            close.Invoke(window, [tab, false]);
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
        if (!condition) throw new InvalidOperationException($"Reconnect attempts check failed: {message}");
    }
}
