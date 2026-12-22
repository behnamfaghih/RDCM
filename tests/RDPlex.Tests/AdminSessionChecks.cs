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
/// B7: connect to the administrative session (as mstsc /admin) per saved connection, under the TD-01 rules: omitted when
/// off, a before-2.1.0 checkpoint before the first save with it. Synthetic data; nothing connects (the hosted lab's b7
/// scenario connects with it).
/// </summary>
internal static class AdminSessionChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags NonPublicStatic = BindingFlags.Static | BindingFlags.NonPublic;

    // The shape 1.5.3 wrote: a bare array, no AdminSession member.
    private const string Release153Profiles = """
        [{"Id":"7b2e3d4c-5f6a-4b8c-9d0e-1f2a3b4c5d6e","Name":"Synthetic admin","Host":"admin.example.invalid","Port":3390,
          "Username":"","Group":"Lab","Notes":"","Tags":["sql"]}]
        """;

    /// <summary>The saved member, its checkpoint, copies, exports, the session identity and the tab's description.</summary>
    public static void Storage()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-b7-storage-");
        try
        {
            var path = Path.Combine(folder.FullName, "connections.json");
            var checkpoints = Path.Combine(folder.FullName, "profile-recovery", "before-2.1.0");
            File.WriteAllText(path, Release153Profiles);
            var store = new ProfileStore(path, preserveUpgradeCheckpoint: true);
            var profiles = store.Load();
            store.Save(profiles);
            Require(!File.ReadAllText(path).Contains("AdminSession", StringComparison.Ordinal) && !Directory.Exists(checkpoints),
                "A connection without the administrative session writes no member and keeps no 2.1.0 checkpoint.");
            var before = File.ReadAllBytes(path);

            profiles = store.Load();
            profiles[0].AdminSession = true;
            store.Save(profiles);
            var checkpoint = Directory.GetFiles(checkpoints).Single();
            Require(File.ReadAllBytes(checkpoint).SequenceEqual(before), "The first save with it keeps the file it replaced, byte for byte.");
            Require(!Directory.Exists(Path.Combine(folder.FullName, "profile-recovery", "before-1.9.0")) &&
                    !Directory.Exists(Path.Combine(folder.FullName, "profile-recovery", "before-1.7.0")),
                "It keeps no environment or display checkpoint.");
            Require(File.ReadAllText(path).Contains("\"AdminSession\": true", StringComparison.Ordinal) &&
                    new ProfileStore(path).Load().Single().AdminSession, "It is saved and read back.");
            var listed = store.GetRecoveryPoints().Single(point => point.UpgradeVersion == "2.1.0");
            Require(listed.DisplayName.StartsWith("Before 2.1.0 connection changes", StringComparison.Ordinal) &&
                    !store.ReadRecoveryPoint(listed).Single().AdminSession, "The checkpoint is listed, verified and holds the connection without it.");
            var restore = store.PreviewRestore(store.Load(), listed);
            Require(restore.CanApply && restore.Rows.Single().Reason == "Administrative session: on → off.",
                $"Restoring the checkpoint turns it off and says so: {restore.Rows.Single().Reason}");

            var reopened = new ProfileStore(path, preserveUpgradeCheckpoint: true);
            reopened.Save(reopened.Load());
            Require(Directory.GetFiles(checkpoints).Single() == checkpoint && File.ReadAllBytes(checkpoint).SequenceEqual(before),
                "Later saves keep the one checkpoint unchanged.");

            var saved = reopened.Load().Single();
            var target = new ConnectionProfile();
            typeof(MainWindow).GetMethod("CopyProfile", NonPublicStatic, [typeof(ConnectionProfile), typeof(ConnectionProfile)])!
                .Invoke(null, [saved, target]);
            Require(target.AdminSession && saved.Copy().AdminSession, "An edit applied to the list and a copy keep it.");
            var export = Path.Combine(folder.FullName, "export.json");
            ProfileStore.Export(export, [saved]);
            Require(ProfileStore.ReadImport(export, out var unrecognised).Single().AdminSession && unrecognised is null,
                "An export carries it and this version imports it.");

            var identity = SessionIdentity.Capture(saved);
            Require(identity.AdminSession && !SessionIdentity.Capture(new ConnectionProfile { Name = "Plain", Host = "plain.example.invalid" }).AdminSession &&
                    !SessionIdentity.ForQuickConnect(new QuickConnectEndpoint("quick.example.invalid", 3389, "")).AdminSession,
                "A session started from the connection asks for the administrative session; others and Quick Connect never do.");
            Require(WorkspaceTab.Describe(identity).EndsWith(" · administrative session", StringComparison.Ordinal) &&
                    !WorkspaceTab.Describe(SessionIdentity.Capture(new ConnectionProfile { Name = "Plain", Host = "plain.example.invalid" }))
                        .Contains("administrative", StringComparison.Ordinal),
                $"The tab's description says so ({WorkspaceTab.Describe(identity)}).");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
        DroppedByOlderVersion();
        ControlSetting();
    }

    // When the only later detail is the administrative session and 1.5.3 saves (dropping it and rotating the previous
    // primary into the backup), this version's next save keeps that backup aside, byte for byte, and says why.
    private static void DroppedByOlderVersion()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-b7-dropped-");
        try
        {
            var path = Path.Combine(folder.FullName, "connections.json");
            var store = new ProfileStore(path);
            store.Save([new ConnectionProfile { Name = "Admin", Host = "admin.example.invalid", AdminSession = true },
                        new ConnectionProfile { Name = "Plain", Host = "plain.example.invalid" }]);
            var rows = (System.Text.Json.Nodes.JsonArray)System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
            foreach (var row in rows) row!.AsObject().Remove("AdminSession");
            File.Copy(path, path + ".bak", overwrite: true);
            File.WriteAllText(path, rows.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            var expected = File.ReadAllBytes(path + ".bak");

            var current = new ProfileStore(path);
            current.Save(current.Load());
            Require(current.PreservedBackupHadDroppedDetails && current.PreservedNewerDataPath is { } kept &&
                    File.ReadAllBytes(kept).SequenceEqual(expected),
                "A backup whose only dropped detail is the administrative session is kept aside, byte for byte, with the reason.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // The control's setting: requested and accepted, cleared on a reused control, or refused (the connection stops).
    private static void ControlSetting()
    {
        bool Stops(bool requested, bool accepted, bool? readBack)
        {
            try
            {
                EmbeddedRdpControl.ApplyAdminSession(requested, _ => accepted, () => readBack);
                return false;
            }
            catch (RdpClientException)
            {
                return true;
            }
        }
        var written = new List<bool>();
        EmbeddedRdpControl.ApplyAdminSession(false, value => { written.Add(value); return true; }, () => false);
        EmbeddedRdpControl.ApplyAdminSession(true, value => { written.Add(value); return true; }, () => true);
        Require(written.SequenceEqual([false, true]), "The choice is written to the control, on and off.");
        Require(Stops(true, accepted: false, readBack: null) && Stops(true, accepted: true, readBack: false),
            "A refused or unconfirmed administrative session stops the connection.");
        Require(Stops(false, accepted: false, readBack: true) && Stops(false, accepted: true, readBack: true),
            "A control that keeps an earlier administrative session stops an ordinary connection.");
        Require(!Stops(false, accepted: false, readBack: null) && !Stops(true, accepted: true, readBack: null),
            "A control that can't report the setting connects as written (a fresh control starts without it).");
    }

    /// <summary>The editor's choice: named, labelled, reachable, saved, duplicated; a new tab's session gets it.</summary>
    public static void Desktop()
    {
        // A reserved loopback port, in case anything connects: nothing listens there. The tabs close before they start.
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reserved.LocalEndPoint!).Port;
        var folder = Directory.CreateTempSubdirectory("rdcm-b7-desktop-");
        var profiles = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
        // Read back through a second store, so the window's store isn't reloaded behind its back.
        List<ConnectionProfile> Saved() => new ProfileStore(Path.Combine(folder.FullName, "connections.json")).Load();
        var admin = new ConnectionProfile { Name = "Admin console", Host = "127.0.0.1", Port = port, AdminSession = true };
        var plain = new ConnectionProfile { Name = "Plain console", Host = "127.0.0.1", Port = port };
        profiles.Save([admin, plain]);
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
                var box = (CheckBox)dialog.FindName("AdminSessionBox");
                Require(box.IsChecked == false, "A connection without it shows it clear.");
                box.IsChecked = true;
                DisplayPreferenceChecks.Invoke((Button)dialog.FindName("SaveProfileButton"));
            });
            Require(Saved().Single(item => item.Id == plain.Id).AdminSession, "Choosing it saves it.");

            list.SelectedItem = window.Profiles.Single(item => item.Id == admin.Id);
            DisplayPreferenceChecks.Modal<ProfileDialog>(window, commands.Get("connection.edit").Execute, dialog =>
            {
                var box = (CheckBox)dialog.FindName("AdminSessionBox");
                Require(new CheckBoxAutomationPeer(box).GetName() == "Connect to the administrative session" &&
                        AutomationProperties.GetHelpText(box).Contains("/admin", StringComparison.Ordinal) &&
                        ReferenceEquals(PageNavigator.AccessKeyTarget(dialog, 'S'), box) && box.Focusable && box.IsTabStop,
                    "The choice is named, explained, has an access key and is keyboard reachable.");
                Require(box.IsChecked == true, "The saved choice is shown.");
                box.IsChecked = false;
                DisplayPreferenceChecks.Invoke((Button)dialog.FindName("SaveProfileButton"));
            });
            Require(!Saved().Single(item => item.Id == admin.Id).AdminSession, "Clearing it saves the connection without it.");
            list.SelectedItem = window.Profiles.Single(item => item.Id == plain.Id);
            DisplayPreferenceChecks.Modal<ProfileDialog>(window, commands.Get("connection.duplicate").Execute, dialog =>
                DisplayPreferenceChecks.Invoke((Button)dialog.FindName("SaveProfileButton")));
            Require(Saved().Count(item => item.AdminSession) == 2, "A duplicate copies it.");

            var close = typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!;
            var open = typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!;
            open.Invoke(window, [window.Profiles.Single(item => item.Id == plain.Id)]);
            var tab = window.Tabs.Single();
            Require(tab.Identity.AdminSession && AutomationProperties.GetHelpText(tab.Container).EndsWith(" · administrative session", StringComparison.Ordinal),
                "A new tab's session asks for the administrative session, and the tab says so.");
            close.Invoke(window, [tab, false]);
            typeof(MainWindow).GetMethod("OpenQuickConnect", NonPublicInstance)!.Invoke(window, [new QuickConnectEndpoint("127.0.0.1", port, "")]);
            var temporary = window.Tabs.Single();
            Require(!temporary.Identity.AdminSession, "Quick Connect never does.");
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
        if (!condition) throw new InvalidOperationException($"Administrative session check failed: {message}");
    }
}
