using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using RDCM;

/// <summary>
/// B2 (stage S8): resolution, remote scale and "start in full screen" saved per profile and used by new tabs, under the
/// TD-01 rules: omitted at default, a 1.7.0 checkpoint before the first save with the new member, reported by the 1.6
/// reader, dropped by 1.5.3. Synthetic data and sessions only; nothing connects.
/// </summary>
internal static class DisplayPreferenceChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags NonPublicStatic = BindingFlags.Static | BindingFlags.NonPublic;
    private static readonly RemoteResolution FullHd = RemoteDisplayOptions.Resolutions.Single(item => item.Width == 1920);
    private static readonly RemoteScale OneFifty = RemoteDisplayOptions.Scales.Single(item => item.Percent == 150);

    // The shape 1.5.3 wrote: a bare array, no Display member.
    private const string Release153 = """
        [{"Id":"0f8a3c52-1d2e-4b7a-9c61-5e2f4a7b8c90","Name":"Lab","Host":"lab.example.invalid","Port":3390,
          "Username":"LAB\\synthetic","Group":"Lab","Notes":"Synthetic","Tags":["SQL"],"LocalResources":{"Clipboard":2}}]
        """;

    public static void RunAll(Action<string, Action> run)
    {
        run("display preferences: defaults are omitted, and values round-trip through the store, copies, exports and recovery points", Model);
        run("display preferences: a 1.5.3 file loads and saves without them, and the first save with them keeps a 1.7.0 checkpoint first", Checkpoint);
        run("display preferences: the 1.6 reader reports the new member and 1.5.3 drops only it; members added under it are reported", Downgrade);
        run("display preferences: values this version doesn't offer are kept, and a new tab uses Fit to tab and 100% for them", Unlisted);
    }

    private static void Model() => WithFolder(folder =>
    {
        Require(ProfileDisplay.From(RemoteDisplayOptions.Resolutions[0], RemoteDisplayOptions.Scales[0], false) is null &&
                new ConnectionProfile { Display = new ProfileDisplay { Scale = 100 } }.Display is null &&
                new ConnectionProfile { Display = new ProfileDisplay() }.Display is null,
            "Default preferences are not kept as a Display member.");
        var plain = new ConnectionProfile { Name = "Plain", Host = "plain.example.invalid" };
        Require(!Serialize(plain).Contains("Display", StringComparison.Ordinal), "A profile without preferences has no Display member.");

        var resolutionOnly = new ConnectionProfile { Name = "Fixed", Host = "fixed.example.invalid",
            Display = ProfileDisplay.From(FullHd, RemoteDisplayOptions.Scales[0], false) };
        var resolutionJson = Member(resolutionOnly);
        Require(Names(resolutionJson).SequenceEqual(["Width", "Height"]) &&
                resolutionJson.GetProperty("Width").GetInt32() == 1920 && resolutionJson.GetProperty("Height").GetInt32() == 1080,
            "Only the chosen resolution is written; 100% and windowed are omitted.");
        var fullScreenOnly = new ConnectionProfile { Name = "Full", Host = "full.example.invalid",
            Display = ProfileDisplay.From(RemoteDisplayOptions.Resolutions[0], OneFifty, true) };
        Require(Names(Member(fullScreenOnly)).SequenceEqual(["Scale", "StartFullScreen"]), "Fit to tab is omitted.");

        var path = Path.Combine(folder, "connections.json");
        var store = new ProfileStore(path);
        store.Load();
        store.Save([plain, resolutionOnly, fullScreenOnly]);
        var loaded = new ProfileStore(path).Load();
        Require(loaded[0].Display is null && loaded[1].Display == resolutionOnly.Display && loaded[2].Display == fullScreenOnly.Display,
            "The store round-trips display preferences.");
        Require(loaded[2].Copy().Display == fullScreenOnly.Display, "A profile copy keeps them.");
        var target = new ConnectionProfile();
        typeof(MainWindow).GetMethod("CopyProfile", NonPublicStatic, [typeof(ConnectionProfile), typeof(ConnectionProfile)])!
            .Invoke(null, [loaded[1], target]);
        Require(target.Display == resolutionOnly.Display, "An edit applied to the list keeps them.");

        var export = Path.Combine(folder, "export.json");
        ProfileStore.Export(export, loaded);
        var imported = ProfileStore.ReadImport(export, out var unrecognised);
        Require(unrecognised is null && imported[2].Display == fullScreenOnly.Display, "An export carries them and this version imports them.");

        var incoming = Path.Combine(folder, "incoming.json");
        ProfileStore.Export(incoming, [new ConnectionProfile { Name = "Other", Host = "other.example.invalid" }]);
        var reviewed = new ProfileStore(path);
        var point = reviewed.Apply(reviewed.PreviewImport(reviewed.Load(), incoming));
        Require(reviewed.ReadRecoveryPoint(point)[2].Display == fullScreenOnly.Display, "A recovery point keeps them.");
    });

    private static void Checkpoint()
    {
        WithFolder(folder =>
        {
            var path = Path.Combine(folder, "connections.json");
            File.WriteAllText(path, Release153);
            var store = new ProfileStore(path, preserveUpgradeCheckpoint: true);
            var profiles = store.Load();
            Require(store.UnrecognisedField is null && profiles.Single() is { Display: null, Port: 3390, Tags: ["SQL"] }, "1.5.3 data loads.");
            store.Save(profiles);
            var saved = File.ReadAllBytes(path);
            Require(!File.ReadAllText(path).Contains("Display", StringComparison.Ordinal) && !Directory.Exists(DisplayCheckpoints(folder)),
                "A save without display preferences writes none and keeps no 1.7.0 checkpoint.");
            store.Save(store.Load());
            Require(File.ReadAllBytes(path).SequenceEqual(saved), "Saving 1.5.3 data again changes nothing.");

            profiles = store.Load();
            profiles[0].Display = ProfileDisplay.From(FullHd, OneFifty, true);
            store.Save(profiles);
            var checkpoint = Directory.GetFiles(DisplayCheckpoints(folder)).Single();
            Require(File.ReadAllBytes(checkpoint).SequenceEqual(saved), "The checkpoint holds the file exactly as it was before the first such save.");
            var listed = store.GetRecoveryPoints().Single(item => item.UpgradeVersion == "1.7.0");
            Require(listed.DisplayName.StartsWith("Before 1.7.0 connection changes", StringComparison.Ordinal) &&
                    store.ReadRecoveryPoint(listed).Single().Display is null && store.PreviewRestore(store.Load(), listed).CanApply,
                "The checkpoint is listed, verified and restorable.");
            Require(store.PreviewRestore(store.Load(), listed).Rows.Single() is { Action: "Replace" } row &&
                    row.Reason == "Display preferences for new tabs: 1920 × 1080, 150%, start in full screen → defaults.",
                "Restoring it replaces only the display preferences and says so.");
            var back = ProfileChangePlan.Restore([new ConnectionProfile { Id = profiles[0].Id, Name = "Lab", Host = "lab.example.invalid",
                Port = 3390, Username = @"LAB\synthetic", Group = "Lab", Notes = "Synthetic", Tags = ["SQL"],
                LocalResources = profiles[0].LocalResources, Display = new ProfileDisplay { Width = 3840, Height = 2160, Scale = 300 } }],
                [profiles[0]]);
            Require(back.CanApply && back.Rows.Single().Reason ==
                    "Display preferences for new tabs: 3840 × 2160, 300% → 1920 × 1080, 150%, start in full screen.",
                "A restore that changes display preferences describes both sides, including values this version doesn't offer.");

            profiles = store.Load();
            profiles[0].Display = ProfileDisplay.From(RemoteDisplayOptions.Resolutions[0], OneFifty, false);
            store.Save(profiles);
            var reopened = new ProfileStore(path, preserveUpgradeCheckpoint: true);
            reopened.Save(reopened.Load());
            Require(Directory.GetFiles(DisplayCheckpoints(folder)).Single() == checkpoint && File.ReadAllBytes(checkpoint).SequenceEqual(saved),
                "Later saves keep the one checkpoint unchanged.");
        });

        // A reviewed change (here an import) that brings the first display preferences: checkpoint before replacing.
        WithFolder(folder =>
        {
            var path = Path.Combine(folder, "connections.json");
            File.WriteAllText(path, Release153);
            var original = File.ReadAllBytes(path);
            var export = Path.Combine(folder, "export.json");
            ProfileStore.Export(export, [new ConnectionProfile { Name = "Imported", Host = "imported.example.invalid",
                Display = ProfileDisplay.From(FullHd, RemoteDisplayOptions.Scales[0], false) }]);
            var store = new ProfileStore(path, preserveUpgradeCheckpoint: true);
            store.Apply(store.PreviewImport(store.Load(), export));
            Require(File.ReadAllBytes(Directory.GetFiles(DisplayCheckpoints(folder)).Single()).SequenceEqual(original),
                "A reviewed change keeps the checkpoint before saving the new member.");
        });

        // Data that already has display preferences gets no "before" checkpoint after the fact, and a test store keeps none.
        WithFolder(folder =>
        {
            var path = Path.Combine(folder, "connections.json");
            var plain = new ProfileStore(path);
            plain.Load();
            plain.Save([new ConnectionProfile { Name = "Has", Host = "has.example.invalid",
                Display = ProfileDisplay.From(FullHd, RemoteDisplayOptions.Scales[0], false) }]);
            Require(!Directory.Exists(DisplayCheckpoints(folder)), "A store without upgrade checkpoints keeps none.");
            var store = new ProfileStore(path, preserveUpgradeCheckpoint: true);
            store.Save(store.Load());
            Require(!Directory.Exists(DisplayCheckpoints(folder)), "Existing display preferences don't create a misleading checkpoint.");
        });
    }

    private static void Downgrade()
    {
        var profile = new ConnectionProfile { Name = "Web", Host = "web.example.invalid", Port = 3390, Username = @"LAB\synthetic",
            Group = "Lab", Notes = "Synthetic", Tags = ["SQL"], LocalResources = new() { Clipboard = RedirectionPreference.Block },
            Display = ProfileDisplay.From(FullHd, OneFifty, true) };
        var json = Serialize(profile);

        // 1.6 (S1) reads strictly: the new member is reported, by name only, and the file is protected by S1's handling.
        var strict = Catch(() => JsonSerializer.Deserialize<List<Release16Profile>>(json,
            new JsonSerializerOptions { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow }));
        Require(strict?.Path is { } where && ProfileStore.DescribeField(where) == "“Display” in entry 1" &&
                !strict.Message.Contains("1920", StringComparison.Ordinal),
            "The 1.6 reader reports “Display” in entry 1 without its values.");

        // 1.5.3 reads leniently: everything else survives and only Display is lost on its next save.
        var lenient = JsonSerializer.Deserialize<List<Release16Profile>>(json)!.Single();
        Require(lenient is { Name: "Web", Host: "web.example.invalid", Port: 3390, Group: "Lab", Notes: "Synthetic", Tags: ["SQL"] } &&
                lenient.Username == @"LAB\synthetic" && lenient.LocalResources?.Clipboard == RedirectionPreference.Block &&
                !JsonSerializer.Serialize(new[] { lenient }).Contains("Display", StringComparison.Ordinal),
            "1.5.3 keeps every older member and drops Display.");

        // This version reports a member a later version adds under Display, as S1 does for any unknown member.
        var later = json.Replace("\"StartFullScreen\": true", "\"StartFullScreen\": true, \"Panels\": 2", StringComparison.Ordinal);
        Require(later != json, "The fixture gained a later member.");
        var read = ProfileStore.Deserialize(later, out var unrecognised);
        Require(unrecognised == "$[0].Display.Panels" && read.Single().Display == profile.Display,
            "A later member under Display is reported and the recognised values still load.");
    }

    private static void Unlisted() => WithFolder(folder =>
    {
        var future = new ProfileDisplay { Width = 3840, Height = 2160, Scale = 300 };
        var path = Path.Combine(folder, "connections.json");
        var store = new ProfileStore(path);
        store.Load();
        store.Save([new ConnectionProfile { Name = "Future", Host = "future.example.invalid", Display = future }]);
        var loaded = new ProfileStore(path).Load().Single().Display;
        Require(loaded == future, "Values this version doesn't offer are kept unchanged.");
        Require(RemoteDisplayOptions.ResolutionFor(loaded) == RemoteDisplayOptions.Resolutions[0] &&
                RemoteDisplayOptions.ScaleFor(loaded) == RemoteDisplayOptions.Scales[0],
            "A new tab uses Fit to tab and 100% for them.");
        Require(RemoteDisplayOptions.ResolutionFor(null) == RemoteDisplayOptions.Resolutions[0] &&
                RemoteDisplayOptions.ScaleFor(null) == RemoteDisplayOptions.Scales[0] &&
                RemoteDisplayOptions.ResolutionFor(new ProfileDisplay { Width = 1920 }) == RemoteDisplayOptions.Resolutions[0] &&
                RemoteDisplayOptions.ResolutionFor(ProfileDisplay.From(FullHd, OneFifty, false)) == FullHd &&
                RemoteDisplayOptions.ScaleFor(ProfileDisplay.From(FullHd, OneFifty, false)) == OneFifty,
            "Listed values map to the toolbar's choices; anything else uses the defaults.");
    });

    /// <summary>The editor's Display section: named, labelled, keyboard reachable, round-trips values and keeps them.</summary>
    public static void Editor()
    {
        using var fixture = new Fixture();
        var future = new ProfileDisplay { Width = 3840, Height = 2160, Scale = 300 };
        var withDisplay = new ConnectionProfile { Name = "Display", Host = "display.example.invalid",
            Display = ProfileDisplay.From(FullHd, OneFifty, true) };
        var unlisted = new ConnectionProfile { Name = "Future", Host = "future.example.invalid", Display = future };
        var plain = new ConnectionProfile { Name = "Plain", Host = "plain.example.invalid" };
        fixture.Profiles.Save([withDisplay, unlisted, plain]);
        var window = fixture.Open();
        try
        {
            var list = (ListBox)window.FindName("ConnectionsList");
            var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;

            list.SelectedItem = window.Profiles.Single(item => item.Id == withDisplay.Id);
            Modal<ProfileDialog>(window, commands.Get("connection.edit").Execute, dialog =>
            {
                var pages = (ListBox)dialog.FindName("PageList");
                var resolution = (ComboBox)dialog.FindName("DisplayResolution");
                var scale = (ComboBox)dialog.FindName("DisplayScale");
                var fullScreen = (CheckBox)dialog.FindName("DisplayStartFullScreen");
                Require(((PageItem)pages.Items[2]).IsInUse, "Saved preferences mark the Display page.");
                pages.SelectedIndex = 2;
                Idle(dialog);
                Require(new ComboBoxAutomationPeer(resolution).GetName() == "Resolution for new tabs" &&
                        new ComboBoxAutomationPeer(scale).GetName() == "DPI scale for new tabs" &&
                        new CheckBoxAutomationPeer(fullScreen).GetName() == "Start in full screen" &&
                        AutomationProperties.GetHelpText(fullScreen).Contains("Ctrl+Alt+Break", StringComparison.Ordinal),
                    "The controls are named, and full screen says how to leave it.");
                Require(PageNavigator.AccessKeyTarget(dialog, 'E') == resolution && PageNavigator.AccessKeyTarget(dialog, 'D') == scale, "Each picker has a title with an access key.");
                Require(new Control[] { resolution, scale, fullScreen }.All(control => control.Focusable && control.IsTabStop),
                    "Every control is keyboard reachable.");
                Require(ReferenceEquals(resolution.SelectedItem, FullHd) && ReferenceEquals(scale.SelectedItem, OneFifty) &&
                        fullScreen.IsChecked == true && resolution.Items.Count == RemoteDisplayOptions.Resolutions.Count &&
                        scale.Items.Count == RemoteDisplayOptions.Scales.Count,
                    "Saved values are selected from the toolbar's choices.");
                ((TextBox)dialog.FindName("NotesBox")).Text = "Edited notes";
                Invoke((Button)dialog.FindName("SaveProfileButton"));
            });
            var edited = fixture.Profiles.Load().Single(item => item.Id == withDisplay.Id);
            Require(edited.Notes == "Edited notes" && edited.Display == withDisplay.Display, "An unrelated edit keeps the preferences.");

            Modal<ProfileDialog>(window, commands.Get("connection.duplicate").Execute, dialog =>
                Invoke((Button)dialog.FindName("SaveProfileButton")));
            Require(fixture.Profiles.Load().Count(item => item.Display == withDisplay.Display) == 2, "A duplicate copies them.");

            list.SelectedItem = window.Profiles.Single(item => item.Id == unlisted.Id);
            Modal<ProfileDialog>(window, commands.Get("connection.edit").Execute, dialog =>
            {
                var resolution = (ComboBox)dialog.FindName("DisplayResolution");
                var scale = (ComboBox)dialog.FindName("DisplayScale");
                Require(resolution.SelectedItem is RemoteResolution { Width: 3840, Height: 2160 } shown &&
                        shown.Label.Contains("3840 × 2160", StringComparison.Ordinal) &&
                        scale.SelectedItem is RemoteScale { Percent: 300 },
                    "Values this version doesn't offer are shown as saved.");
                ((TextBox)dialog.FindName("NotesBox")).Text = "Kept";
                Invoke((Button)dialog.FindName("SaveProfileButton"));
            });
            Require(fixture.Profiles.Load().Single(item => item.Id == unlisted.Id).Display == future, "Editing keeps values this version doesn't offer.");

            list.SelectedItem = window.Profiles.Single(item => item.Id == withDisplay.Id);
            Modal<ProfileDialog>(window, commands.Get("connection.edit").Execute, dialog =>
            {
                ((ComboBox)dialog.FindName("DisplayResolution")).SelectedItem = RemoteDisplayOptions.Resolutions[0];
                ((ComboBox)dialog.FindName("DisplayScale")).SelectedItem = RemoteDisplayOptions.Scales[0];
                ((CheckBox)dialog.FindName("DisplayStartFullScreen")).IsChecked = false;
                Invoke((Button)dialog.FindName("SaveProfileButton"));
            });
            Require(fixture.Profiles.Load().Single(item => item.Id == withDisplay.Id).Display is null,
                "Choosing the defaults removes the member.");

            list.SelectedItem = window.Profiles.Single(item => item.Id == plain.Id);
            Modal<ProfileDialog>(window, commands.Get("connection.edit").Execute, dialog =>
            {
                Require(ReferenceEquals(((ComboBox)dialog.FindName("DisplayResolution")).SelectedItem, RemoteDisplayOptions.Resolutions[0]) &&
                        ReferenceEquals(((ComboBox)dialog.FindName("DisplayScale")).SelectedItem, RemoteDisplayOptions.Scales[0]) &&
                        ((CheckBox)dialog.FindName("DisplayStartFullScreen")).IsChecked == false,
                    "A profile without preferences shows the defaults.");
                ((ComboBox)dialog.FindName("DisplayScale")).SelectedItem = OneFifty;
                Invoke((Button)dialog.FindName("SaveProfileButton"));
            });
            Require(fixture.Profiles.Load().Single(item => item.Id == plain.Id).Display == new ProfileDisplay { Scale = 150 },
                "Choosing a scale saves only the scale.");
        }
        finally { window.Close(); }
    }

    /// <summary>
    /// B8: where Windows key combinations go, saved with the display preferences, chosen in both editors, and given to a new
    /// tab's session, which sets it before each connection (the hosted lab's b8 scenario reads it back from the control).
    /// </summary>
    public static void WindowsKeys()
    {
        var fit = RemoteDisplayOptions.Resolutions[0];
        var hundred = RemoteDisplayOptions.Scales[0];
        Require(ProfileDisplay.From(fit, hundred, false, WindowsKeyTarget.FullScreen) is null, "Only in full screen is the default and isn't saved.");
        var localOnly = new ConnectionProfile { Name = "Keys", Host = "keys.example.invalid", Display = ProfileDisplay.From(fit, hundred, false, WindowsKeyTarget.Local) };
        var json = Member(localOnly);
        Require(Names(json).SequenceEqual(["WindowsKeys"]) && json.GetProperty("WindowsKeys").GetInt32() == 2, $"Only the choice is written ({json}).");
        Require(RemoteDisplayOptions.KeyboardHookMode(WindowsKeyTarget.FullScreen) == 2 && RemoteDisplayOptions.KeyboardHookMode(WindowsKeyTarget.Remote) == 1 &&
                RemoteDisplayOptions.KeyboardHookMode(WindowsKeyTarget.Local) == 0 && RemoteDisplayOptions.KeyboardHookMode((WindowsKeyTarget)7) == 2,
            "Each choice is the control's keyboard mode; one this version doesn't offer uses the default.");
        var format = typeof(ProfileChangePlan).GetMethod("FormatDisplay", NonPublicStatic)!;
        Require((string)format.Invoke(null, [localOnly.Display])! == "Windows key combinations on this computer" &&
                (string)format.Invoke(null, [new ProfileDisplay { WindowsKeys = (WindowsKeyTarget)7 }])! == "Windows key combinations set by a later version",
            "A restore preview names the choice.");

        // A reserved loopback port, in case anything connects: nothing listens there. The tabs close before they start.
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reserved.LocalEndPoint!).Port;
        using var fixture = new Fixture();
        var local = new ConnectionProfile { Name = "Local keys", Host = "127.0.0.1", Port = port, Display = new ProfileDisplay { WindowsKeys = WindowsKeyTarget.Local } };
        var future = new ConnectionProfile { Name = "Future keys", Host = "127.0.0.1", Port = port, Display = new ProfileDisplay { WindowsKeys = (WindowsKeyTarget)7 } };
        var plain = new ConnectionProfile { Name = "Plain keys", Host = "127.0.0.1", Port = port };
        fixture.Profiles.Save([local, future, plain]);
        var window = fixture.Open();
        try
        {
            var list = (ListBox)window.FindName("ConnectionsList");
            var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;
            var close = typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!;
            var open = typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!;
            WindowsKeyTarget OpenAndClose(ConnectionProfile profile)
            {
                open.Invoke(window, [window.Profiles.Single(item => item.Id == profile.Id)]);
                var tab = window.Tabs.Single();
                var target = tab.Session.WindowsKeys;
                close.Invoke(window, [tab, false]);
                return target;
            }
            Require(OpenAndClose(local) == WindowsKeyTarget.Local && OpenAndClose(plain) == WindowsKeyTarget.FullScreen &&
                    OpenAndClose(future) == (WindowsKeyTarget)7,
                "A new tab's session gets the saved choice before it connects; without one, the default.");
            typeof(MainWindow).GetMethod("OpenQuickConnect", NonPublicInstance)!.Invoke(window, [new QuickConnectEndpoint("127.0.0.1", port, "")]);
            var temporary = window.Tabs.Single();
            Require(temporary.Session.WindowsKeys == WindowsKeyTarget.FullScreen, "Quick Connect keeps the default.");
            close.Invoke(window, [temporary, false]);

            list.SelectedItem = window.Profiles.Single(item => item.Id == local.Id);
            Modal<ProfileDialog>(window, commands.Get("connection.edit").Execute, dialog =>
            {
                ((ListBox)dialog.FindName("PageList")).SelectedIndex = 2;
                Idle(dialog);
                var keys = (Selector)dialog.FindName("DisplayWindowsKeys");
                Require(UIElementAutomationPeer.CreatePeerForElement(keys).GetName() == "Windows key combinations" &&
                        AutomationProperties.GetHelpText(keys).Contains("Alt+Tab", StringComparison.Ordinal) &&
                        PageNavigator.AccessKeyTarget(dialog, 'W') == keys && keys.Focusable,
                    "The picker is named, explained, labelled with an access key and keyboard reachable.");
                Require(DialogTemplateChecks.SelectedName(keys) == "This computer", $"Screen readers hear the choice ({DialogTemplateChecks.SelectedName(keys)}).");
                Require(AutomationProperties.GetHelpText(keys).Contains("Release keyboard", StringComparison.Ordinal), "The help names the way back to RDPlex.");
                Require(keys.SelectedItem is WindowsKeyChoice { Target: WindowsKeyTarget.Local, Label: "This computer" } &&
                        keys.Items.Cast<WindowsKeyChoice>().Select(item => item.Label).SequenceEqual(["Full screen only", "Remote computer", "This computer"]),
                    "The saved choice is selected from mstsc's three.");
                keys.SelectedItem = RemoteDisplayOptions.WindowsKeyChoices.Single(item => item.Target == WindowsKeyTarget.Remote);
                Invoke((Button)dialog.FindName("SaveProfileButton"));
            });
            Require(fixture.Profiles.Load().Single(item => item.Id == local.Id).Display == new ProfileDisplay { WindowsKeys = WindowsKeyTarget.Remote },
                "Saving a choice saves only it.");

            list.SelectedItem = window.Profiles.Single(item => item.Id == future.Id);
            Modal<ProfileDialog>(window, commands.Get("connection.edit").Execute, dialog =>
            {
                Require(((Selector)dialog.FindName("DisplayWindowsKeys")).SelectedItem is WindowsKeyChoice { Target: (WindowsKeyTarget)7 } shown &&
                        shown.Label == "Other (saved)", "A choice this version doesn't offer is shown as saved.");
                ((TextBox)dialog.FindName("NotesBox")).Text = "Kept";
                Invoke((Button)dialog.FindName("SaveProfileButton"));
            });
            Require(fixture.Profiles.Load().Single(item => item.Id == future.Id).Display == future.Display, "Editing keeps a choice this version doesn't offer.");

            list.SelectedItem = window.Profiles.Single(item => item.Id == local.Id);
            Modal<ProfileDialog>(window, commands.Get("connection.edit").Execute, dialog =>
            {
                ((Selector)dialog.FindName("DisplayWindowsKeys")).SelectedItem = RemoteDisplayOptions.WindowsKeyChoices[0];
                Invoke((Button)dialog.FindName("SaveProfileButton"));
            });
            Require(fixture.Profiles.Load().Single(item => item.Id == local.Id).Display is null, "Choosing the default removes the member.");

            // The template editor offers the same choice and keeps it.
            var template = new ConnectionTemplate(Guid.NewGuid(), "Keys template", 3389, "Lab") { Display = new ProfileDisplay { WindowsKeys = WindowsKeyTarget.Remote } };
            var editor = new TemplateEditorDialog("Edit template", [template], template) { Owner = window, ShowInTaskbar = false };
            Modal<TemplateEditorDialog>(window, () => editor.ShowDialog(), dialog =>
            {
                var keys = (Selector)dialog.FindName("TemplateWindowsKeysBox");
                Require(keys.SelectedItem is WindowsKeyChoice { Target: WindowsKeyTarget.Remote } &&
                        UIElementAutomationPeer.CreatePeerForElement(keys).GetName() == "Template Windows key combinations" &&
                        PageNavigator.AccessKeyTarget(dialog, 'W') == keys,
                    "The template editor shows the saved choice, named and labelled.");
                keys.SelectedItem = RemoteDisplayOptions.WindowsKeyChoices.Single(item => item.Target == WindowsKeyTarget.Local);
                Invoke((Button)dialog.FindName("TemplateSaveButton"));
            });
            Require(editor.Result?.Display == new ProfileDisplay { WindowsKeys = WindowsKeyTarget.Local }, "The template saves the choice.");
        }
        finally { window.Close(); }
    }

    /// <summary>
    /// B3: which monitors full screen covers, saved with the display preferences like B8's choice, chosen in both editors
    /// and given to a new tab's session, which sets UseMultimon before each connection (the b3 scenario reads it back).
    /// </summary>
    public static void Monitors()
    {
        var fit = RemoteDisplayOptions.Resolutions[0];
        var hundred = RemoteDisplayOptions.Scales[0];
        Require(ProfileDisplay.From(fit, hundred, false, WindowsKeyTarget.FullScreen, FullScreenMonitors.Current) is null,
            "The monitor RDPlex is on is the default and isn't saved.");
        var spanning = new ConnectionProfile { Name = "Span", Host = "span.example.invalid",
            Display = ProfileDisplay.From(fit, hundred, false, WindowsKeyTarget.FullScreen, FullScreenMonitors.All) };
        var json = Member(spanning);
        Require(Names(json).SequenceEqual(["Monitors"]) && json.GetProperty("Monitors").GetInt32() == 1, $"Only the choice is written ({json}).");
        Require(RemoteDisplayOptions.SpansMonitors(FullScreenMonitors.All, transient: false, windowedOnly: false) &&
                !RemoteDisplayOptions.SpansMonitors(FullScreenMonitors.Current, transient: false, windowedOnly: false) &&
                !RemoteDisplayOptions.SpansMonitors((FullScreenMonitors)7, transient: false, windowedOnly: false),
            "All monitors spans; a value this version doesn't offer uses one monitor.");
        Require(!RemoteDisplayOptions.SpansMonitors(FullScreenMonitors.All, transient: true, windowedOnly: false) &&
                !RemoteDisplayOptions.SpansMonitors(FullScreenMonitors.All, transient: false, windowedOnly: true),
            "A temporary session, or a control kept in its window for privacy, never spans.");
        var format = typeof(ProfileChangePlan).GetMethod("FormatDisplay", NonPublicStatic)!;
        Require((string)format.Invoke(null, [spanning.Display])! == "full screen on all monitors" &&
                (string)format.Invoke(null, [new ProfileDisplay { Monitors = (FullScreenMonitors)7 }])! == "full screen monitors set by a later version",
            "A restore preview names the choice.");

        // A reserved loopback port, in case anything connects: nothing listens there. The tabs close before they start.
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reserved.LocalEndPoint!).Port;
        using var fixture = new Fixture();
        var all = new ConnectionProfile { Name = "All monitors", Host = "127.0.0.1", Port = port, Display = new ProfileDisplay { Monitors = FullScreenMonitors.All } };
        var future = new ConnectionProfile { Name = "Future monitors", Host = "127.0.0.1", Port = port, Display = new ProfileDisplay { Monitors = (FullScreenMonitors)7 } };
        var plain = new ConnectionProfile { Name = "Plain monitors", Host = "127.0.0.1", Port = port };
        fixture.Profiles.Save([all, future, plain]);
        var window = fixture.Open();
        try
        {
            var list = (ListBox)window.FindName("ConnectionsList");
            var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;
            var close = typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!;
            var open = typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!;
            FullScreenMonitors OpenAndClose(ConnectionProfile profile)
            {
                open.Invoke(window, [window.Profiles.Single(item => item.Id == profile.Id)]);
                var tab = window.Tabs.Single();
                var monitors = tab.Session.Monitors;
                close.Invoke(window, [tab, false]);
                return monitors;
            }
            Require(OpenAndClose(all) == FullScreenMonitors.All && OpenAndClose(plain) == FullScreenMonitors.Current &&
                    OpenAndClose(future) == (FullScreenMonitors)7,
                "A new tab's session gets the saved choice before it connects; without one, the default.");
            typeof(MainWindow).GetMethod("OpenQuickConnect", NonPublicInstance)!.Invoke(window, [new QuickConnectEndpoint("127.0.0.1", port, "")]);
            var temporary = window.Tabs.Single();
            Require(temporary.Session.Monitors == FullScreenMonitors.Current, "Quick Connect keeps the default.");
            close.Invoke(window, [temporary, false]);

            list.SelectedItem = window.Profiles.Single(item => item.Id == all.Id);
            Modal<ProfileDialog>(window, commands.Get("connection.edit").Execute, dialog =>
            {
                ((ListBox)dialog.FindName("PageList")).SelectedIndex = 2;
                Idle(dialog);
                var monitors = (Selector)dialog.FindName("DisplayMonitors");
                Require(UIElementAutomationPeer.CreatePeerForElement(monitors).GetName() == "Full screen on" &&
                        AutomationProperties.GetHelpText(monitors).Contains("every monitor", StringComparison.Ordinal) &&
                        PageNavigator.AccessKeyTarget(dialog, 'L') == monitors && monitors.Focusable,
                    "The picker is named, explained, labelled with an access key and keyboard reachable.");
                Require(DialogTemplateChecks.SelectedName(monitors) == "All monitors", $"Screen readers hear the choice ({DialogTemplateChecks.SelectedName(monitors)}).");
                Require(monitors.Items.Cast<MonitorChoice>().Select(item => item.Label).SequenceEqual(["One monitor", "All monitors"]),
                    "The two choices are offered, the default first.");
                monitors.SelectedItem = RemoteDisplayOptions.MonitorChoices[0];
                ((Selector)dialog.FindName("DisplayWindowsKeys")).SelectedItem =
                    RemoteDisplayOptions.WindowsKeyChoices.Single(item => item.Target == WindowsKeyTarget.Remote);
                Invoke((Button)dialog.FindName("SaveProfileButton"));
            });
            Require(fixture.Profiles.Load().Single(item => item.Id == all.Id).Display == new ProfileDisplay { WindowsKeys = WindowsKeyTarget.Remote },
                "Choosing the default removes only this choice.");

            list.SelectedItem = window.Profiles.Single(item => item.Id == future.Id);
            Modal<ProfileDialog>(window, commands.Get("connection.edit").Execute, dialog =>
            {
                Require(((Selector)dialog.FindName("DisplayMonitors")).SelectedItem is MonitorChoice { Monitors: (FullScreenMonitors)7 } shown &&
                        shown.Label == "Other (saved)", "A choice this version doesn't offer is shown as saved.");
                ((TextBox)dialog.FindName("NotesBox")).Text = "Kept";
                Invoke((Button)dialog.FindName("SaveProfileButton"));
            });
            Require(fixture.Profiles.Load().Single(item => item.Id == future.Id).Display == future.Display, "Editing keeps a choice this version doesn't offer.");

            list.SelectedItem = window.Profiles.Single(item => item.Id == plain.Id);
            Modal<ProfileDialog>(window, commands.Get("connection.edit").Execute, dialog =>
            {
                ((Selector)dialog.FindName("DisplayMonitors")).SelectedItem = RemoteDisplayOptions.MonitorChoices[1];
                Invoke((Button)dialog.FindName("SaveProfileButton"));
            });
            Require(fixture.Profiles.Load().Single(item => item.Id == plain.Id).Display == new ProfileDisplay { Monitors = FullScreenMonitors.All },
                "Saving All monitors saves only it.");

            // The template editor offers the same choice and keeps it.
            var template = new ConnectionTemplate(Guid.NewGuid(), "Monitors template", 3389, "Lab") { Display = new ProfileDisplay { Monitors = FullScreenMonitors.All } };
            var editor = new TemplateEditorDialog("Edit template", [template], template) { Owner = window, ShowInTaskbar = false };
            Modal<TemplateEditorDialog>(window, () => editor.ShowDialog(), dialog =>
            {
                var monitors = (Selector)dialog.FindName("TemplateMonitorsBox");
                Require(monitors.SelectedItem is MonitorChoice { Monitors: FullScreenMonitors.All } &&
                        UIElementAutomationPeer.CreatePeerForElement(monitors).GetName() == "Template full screen on" &&
                        PageNavigator.AccessKeyTarget(dialog, 'L') == monitors,
                    "The template editor shows the saved choice, named and labelled.");
                monitors.SelectedItem = RemoteDisplayOptions.MonitorChoices[0];
                // Only standard values: the template would set nothing, so the switch has to say so.
                Invoke((Button)dialog.FindName("TemplateSaveButton"));
                Require(dialog.IsVisible && dialog.Result is null, "A template that sets only standard display values isn't saved as if it set them.");
                ((System.Windows.Controls.CheckBox)dialog.FindName("TemplateSetsDisplay")).IsChecked = false;
                Invoke((Button)dialog.FindName("TemplateSaveButton"));
            });
            Require(editor.Result is { Display: null }, "A template that leaves the display settings alone omits them.");
        }
        finally { window.Close(); }
    }

    /// <summary>A saved profile's preferences reach a new tab's pickers and session; Quick Connect keeps the defaults.</summary>
    public static void NewTabs()
    {
        // A reserved loopback port, in case anything connects: nothing listens there. The tabs close before they start.
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reserved.LocalEndPoint!).Port;
        using var fixture = new Fixture();
        var profile = new ConnectionProfile { Name = "Display tab", Host = "127.0.0.1", Port = port,
            Display = ProfileDisplay.From(FullHd, OneFifty, true) };
        var plain = new ConnectionProfile { Name = "Plain tab", Host = "127.0.0.1", Port = port };
        fixture.Profiles.Save([profile, plain]);
        var window = fixture.Open();
        try
        {
            var close = typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!;
            var open = typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!;

            open.Invoke(window, [window.Profiles.Single(item => item.Id == profile.Id)]);
            var saved = window.Tabs.Single();
            Require(ReferenceEquals(saved.ResolutionPicker!.SelectedItem, FullHd) && ReferenceEquals(saved.ScalePicker!.SelectedItem, OneFifty) &&
                    saved.Session.RequestedResolution == FullHd && saved.Session.RequestedScale == OneFifty && saved.StartFullScreenPending,
                "A saved profile's preferences are the new tab's starting choices, before it connects.");
            close.Invoke(window, [saved, false]);

            open.Invoke(window, [window.Profiles.Single(item => item.Id == plain.Id)]);
            var defaults = window.Tabs.Single();
            Require(defaults.Session.RequestedResolution == RemoteDisplayOptions.Resolutions[0] &&
                    defaults.Session.RequestedScale == RemoteDisplayOptions.Scales[0] && !defaults.StartFullScreenPending,
                "A profile without preferences starts with Fit to tab, 100% and windowed.");
            close.Invoke(window, [defaults, false]);

            typeof(MainWindow).GetMethod("OpenQuickConnect", NonPublicInstance)!
                .Invoke(window, [new QuickConnectEndpoint("127.0.0.1", port, "")]);
            var temporary = window.Tabs.Single();
            Require(temporary.Identity.IsTransient && ReferenceEquals(temporary.ResolutionPicker!.SelectedItem, RemoteDisplayOptions.Resolutions[0]) &&
                    temporary.Session.RequestedResolution == RemoteDisplayOptions.Resolutions[0] &&
                    temporary.Session.RequestedScale == RemoteDisplayOptions.Scales[0] && !temporary.StartFullScreenPending,
                "Quick Connect is unchanged, even to the same computer and port.");
            close.Invoke(window, [temporary, false]);
            Require(window.Tabs.Count == 0, "Every tab closed.");
        }
        finally { window.Close(); }
    }

    /// <summary>
    /// "Start in full screen" through S6's full-screen path with synthetic sessions: once, on the tab's first connection,
    /// only while the tab is selected; never for a tab without the preference.
    /// </summary>
    public static void StartFullScreen()
    {
        using var fixture = new Fixture();
        var window = fixture.Open();
        var tabs = (TabControl)window.FindName("WorkspaceTabs");
        var status = (TextBlock)window.FindName("StatusText");
        try
        {
            var (first, firstSession) = AddTab(window, tabs, "Starts full", pending: true);
            var (background, backgroundSession) = AddTab(window, tabs, "Background", pending: true);
            var (windowed, windowedSession) = AddTab(window, tabs, "Windowed", pending: false);

            tabs.SelectedItem = first.Container;
            Idle(window);
            Apply(window, first, firstSession, 2, RdpSessionState.Connecting);
            Idle(window);
            Require(firstSession.EnterCalls == 0, "Nothing happens before the session connects.");
            Apply(window, first, firstSession, 3, RdpSessionState.Connected);
            Idle(window);
            Require(firstSession.EnterCalls == 1 && !first.StartFullScreenPending, "The first connection enters full screen once.");
            Apply(window, first, firstSession, 4, RdpSessionState.AutoReconnecting);
            Apply(window, first, firstSession, 5, RdpSessionState.Connected);
            Apply(window, first, firstSession, 6, RdpSessionState.Disconnected);
            Apply(window, first, firstSession, 7, RdpSessionState.Connected);
            Idle(window);
            Require(firstSession.EnterCalls == 1, "Auto-reconnect and later connections stay as the user left them.");

            Apply(window, background, backgroundSession, 2, RdpSessionState.Connected);
            Idle(window);
            Require(backgroundSession.EnterCalls == 0 && ReferenceEquals(tabs.SelectedItem, first.Container) &&
                    !background.StartFullScreenPending && status.Text.Contains("Background", StringComparison.Ordinal) &&
                    status.Text.Contains("full screen", StringComparison.OrdinalIgnoreCase),
                "A background tab stays in its tab, keeps the selection where it was, and says why.");

            tabs.SelectedItem = windowed.Container;
            Idle(window);
            Apply(window, windowed, windowedSession, 2, RdpSessionState.Connected);
            Idle(window);
            Require(windowedSession.EnterCalls == 0, "A tab without the preference stays windowed.");

            // The request is queued; nothing below drains the dispatcher until the selection or connection has changed.
            var (late, lateSession) = AddTab(window, tabs, "Selected late", pending: true);
            tabs.SelectedItem = first.Container;
            Idle(window);
            Apply(window, late, lateSession, 2, RdpSessionState.Connected);
            tabs.SelectedItem = late.Container;
            Idle(window);
            Require(lateSession.EnterCalls == 0 && !late.StartFullScreenPending,
                "A tab that connected in the background stays in its tab when it's selected before the request runs.");

            var (left, leftSession) = AddTab(window, tabs, "Left", pending: true);
            tabs.SelectedItem = left.Container;
            Idle(window);
            Apply(window, left, leftSession, 2, RdpSessionState.Connected);
            tabs.SelectedItem = first.Container;
            Idle(window);
            Require(leftSession.EnterCalls == 0, "A tab left before the request runs stays in its tab.");

            foreach (var (name, interruption) in new[] { ("Dropped", RdpSessionState.Disconnected), ("Interrupted", RdpSessionState.AutoReconnecting) })
            {
                var (tab, session) = AddTab(window, tabs, name, pending: true);
                tabs.SelectedItem = tab.Container;
                Idle(window);
                Apply(window, tab, session, 2, RdpSessionState.Connected);
                Apply(window, tab, session, 3, interruption);
                Apply(window, tab, session, 4, RdpSessionState.Connected);
                Idle(window);
                Require(session.EnterCalls == 0 && !tab.StartFullScreenPending && ReferenceEquals(tabs.SelectedItem, tab.Container),
                    $"A request queued for a connection that ended ({interruption}) isn't applied to the next one.");
            }

            var (prompt, promptSession) = AddTab(window, tabs, "Prompt", pending: true);
            tabs.SelectedItem = prompt.Container;
            Idle(window);
            Apply(window, prompt, promptSession, 2, RdpSessionState.Connected);
            Apply(window, prompt, promptSession, 3, RdpSessionState.Connected);
            Idle(window);
            Require(promptSession.EnterCalls == 1, "An update to the same connection keeps the request, and it runs once.");
        }
        finally
        {
            window.Tabs.Clear();
            tabs.Items.Clear();
            window.Close();
        }
    }

    private static (WorkspaceTab Tab, SyntheticTarget Session) AddTab(MainWindow owner, TabControl tabs, string name, bool pending)
    {
        var identity = new SessionIdentity(Guid.NewGuid(), Guid.NewGuid(), name, "display-start.example.invalid", 3389, "", "");
        var session = new SyntheticTarget(identity);
        var tab = new WorkspaceTab(identity, null!)
        {
            Container = new TabItem { Header = name, Content = new Border() },
            Snapshot = session.Snapshot,
            FullScreenTarget = session,
            StartFullScreenPending = pending
        };
        tab.Container.Tag = tab;
        owner.Tabs.Add(tab);
        tabs.Items.Add(tab.Container);
        return (tab, session);
    }

    private static void Apply(MainWindow owner, WorkspaceTab tab, SyntheticTarget session, long sequence, RdpSessionState state)
    {
        session.Snapshot = new(sequence, state, RdpEndReason.None, $"Synthetic {state}", null, tab.Identity, null);
        typeof(MainWindow).GetMethod("ApplySnapshot", NonPublicInstance)!.Invoke(owner, [tab, session.Snapshot]);
    }

    /// <summary>A session's full-screen seam (S6): ready whenever its snapshot is connected; counts requests.</summary>
    private sealed class SyntheticTarget(SessionIdentity identity) : IFullScreenTarget
    {
        public int EnterCalls { get; private set; }
        public RdpSessionSnapshot Snapshot { get; set; } =
            new(1, RdpSessionState.Created, RdpEndReason.None, "Synthetic created", null, identity, null);
        public bool IsFullScreen => false;
        public string? FullScreenExitReason => null;

        public string? FullScreenUnavailableReason(bool closing) =>
            SessionFullScreen.UnavailableReason(Snapshot.State, closing, controlReady: true, active: false);

        public string? EnterFullScreen(bool closing)
        {
            if (FullScreenUnavailableReason(closing) is { } reason) return reason;
            EnterCalls++;
            return null;
        }
    }

    /// <summary>The 1.6 (and, read leniently, 1.5.3) profile shape: every member except Display.</summary>
    private sealed class Release16Profile
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public string Host { get; set; } = "";
        public int Port { get; set; } = 3389;
        public string Username { get; set; } = "";
        public string Group { get; set; } = "General";
        public string Notes { get; set; } = "";
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<string>? Tags { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public RdpLocalResources? LocalResources { get; set; }
    }

    private static string Serialize(ConnectionProfile profile) =>
        JsonSerializer.Serialize(new[] { profile }, new JsonSerializerOptions { WriteIndented = true });

    private static JsonElement Member(ConnectionProfile profile) =>
        JsonDocument.Parse(Serialize(profile)).RootElement[0].GetProperty("Display");

    private static string[] Names(JsonElement element) => element.EnumerateObject().Select(item => item.Name).ToArray();

    private static string DisplayCheckpoints(string folder) => Path.Combine(folder, "profile-recovery", "before-1.7.0");

    private static JsonException? Catch(Action action)
    {
        try { action(); }
        catch (JsonException exception) { return exception; }
        return null;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void WithFolder(Action<string> action)
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-display-preferences-");
        try { action(folder.FullName); }
        finally { folder.Delete(recursive: true); }
    }

    internal static void Modal<T>(Window owner, Action open, Action<T> drive) where T : Window
    {
        ExceptionDispatchInfo? failure = null;
        var found = false;
        var interaction = owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var window = owner.OwnedWindows.OfType<T>().SingleOrDefault(item => item.IsVisible);
            if (window is null) return;
            found = true;
            try { drive(window); }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
                if (window is ProfileDialog editor)
                {
                    var type = typeof(ProfileDialog);
                    var current = type.GetMethod("CurrentValues", NonPublicInstance)!.Invoke(editor, null);
                    type.GetField("_initialValues", NonPublicInstance)!.SetValue(editor, current);
                }
                window.Close();
            }
        });
        open();
        Idle(owner);
        interaction.Abort();
        failure?.Throw();
        Require(found, $"{typeof(T).Name} opened.");
    }

    internal static void Invoke(Button button)
    {
        ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
        button.Dispatcher.Invoke(DispatcherPriority.Background, () => { });
    }

    private static void Idle(Window window) => window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Display preference check failed: {message}");
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("rdcm-display-desktop-");
        public ProfileStore Profiles => new(Path.Combine(_folder.FullName, "connections.json"));
        private AppSettingsStore Settings => new(Path.Combine(_folder.FullName, "settings.json"));

        public MainWindow Open()
        {
            var window = new MainWindow(Profiles, Settings) { ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            Idle(window);
            return window;
        }

        public void Dispose() => _folder.Delete(recursive: true);
    }
}
