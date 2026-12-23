using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;
using MenuItem = System.Windows.Controls.MenuItem;
using Size = System.Windows.Size;
using TabControl = System.Windows.Controls.TabControl;
using TextBox = System.Windows.Controls.TextBox;

/// <summary>
/// Pictures of every RDPlex window for looking at its layout (opt-in: <c>RDPlex.Tests.exe --surfaces &lt;folder&gt; [scales] [name filter]</c>).
/// Each surface is taken in Light and Dark at each scale, from the fictional demo data. Only RDPlex's own windows are
/// captured, one at a time, never the screen, and no session has a remote desktop: the addresses are this computer's own
/// closed port or documentation addresses. These pictures are for review; docs/screenshots come from the screenshot tour.
/// </summary>
internal static class SurfaceCaptures
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static string _output = "";
    private static string _only = "";
    private static int[] _scales = [100, 175];
    private static int _count;

    /// <summary>Windows' contrast theme takes the place of Light and Dark while it's on.</summary>
    private static string[] Appearances => SystemParameters.HighContrast ? ["High Contrast"] : ["Light", "Dark"];

    public static int Run(string folder, string scales, string only)
    {
        (_output, _only, _scales) = (Path.GetFullPath(folder), only, [.. scales.Split(',').Select(int.Parse)]);
        Directory.CreateDirectory(_output);
        // Without the graphics card, which stops drawing while the screen is off.
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        var workspace = Directory.CreateTempSubdirectory("rdplex-surfaces-");
        try
        {
            SidebarLayoutChecks.RunOnDispatcher(() =>
            {
                Dialogs(workspace.FullName);
                MainWindows(workspace.FullName);
            });
            Console.WriteLine($"PASS surfaces: {_count} pictures in {_output}");
            return 0;
        }
        catch (Exception exception)
        {
            Console.WriteLine($"FAIL surfaces: {exception}");
            return 1;
        }
        finally
        {
            try { workspace.Delete(recursive: true); } catch (IOException) { }
        }
    }

    private static bool Wanted(string name) => _only.Length == 0 || _only.Split('|').Any(part => name.Contains(part, StringComparison.OrdinalIgnoreCase));

    // ----- Dialogs -----

    private static void Dialogs(string folder)
    {
        foreach (var (name, create) in Surfaces(folder))
        {
            if (!Wanted(name)) continue;
            foreach (var appearance in Appearances)
            {
                ThemeManager.Apply(appearance);
                foreach (var scale in _scales)
                {
                    var window = create();
                    ThemeManager.Apply(appearance); // a main window made for a dialog applies its own settings
                    Place(window);
                    try
                    {
                        window.Show();
                        Settle(window);
                        FitOneScreen(window, new Size(window.Width, window.Height), 96 * scale / 100);
                        Pages(window, page => Save(window, page.Length == 0 ? name : $"{name} - {page}", appearance, scale));
                    }
                    finally
                    {
                        MonitorLayout.Simulated = null;
                        window.Close();
                    }
                }
            }
        }
        ThemeManager.Apply("System");
    }

    /// <summary>The size a dialog has on a 1920 x 1080 screen at a scale, with its taskbar and title bar, when it asks for <paramref name="wanted"/>.</summary>
    private static void FitOneScreen(Window window, Size wanted, int dpi)
    {
        MonitorLayout.Simulated = new(LayoutAuditChecks.OneScreen(dpi), _ => { });
        for (var attempt = 0; attempt < 5; attempt++)
        {
            LayoutAuditWindows.SetDpi(window, dpi);
            LayoutAuditWindows.WorkAreaChanged(window);
            var frame = LayoutAuditWindows.MissingFrame(window, dpi);
            var highest = LayoutAuditChecks.OneScreen(dpi)[0].WorkArea.Height * 96d / dpi - Math.Max(0, frame);
            window.MaxHeight = highest;
            if (window.SizeToContent is SizeToContent.Manual or SizeToContent.Height) window.Width = wanted.Width;
            if (window.SizeToContent == SizeToContent.Manual) window.Height = Math.Min(wanted.Height - frame, highest);
            Settle(window);
            // This PC's own monitor under the window may have sent its scale.
            if ((int)Math.Round(System.Windows.Media.VisualTreeHelper.GetDpi(window).PixelsPerInchX) == dpi) return;
        }
        throw new InvalidOperationException($"{window.Title} doesn't keep a scale of {dpi * 100 / 96}%.");
    }

    /// <summary>A dialog with pages is taken once for each of them.</summary>
    private static void Pages(Window window, Action<string> save)
    {
        if (LayoutAuditWindows.PageList(window) is not { } pages)
        {
            save("");
            return;
        }
        for (var index = 0; index < pages.Items.Count; index++)
        {
            pages.SelectedIndex = index;
            Settle(window);
            save(System.Windows.Automation.AutomationProperties.GetName((DependencyObject)pages.Items[index]!) is { Length: > 0 } text ? text.Split(',')[0] : $"page {index + 1}");
        }
    }

    internal static readonly string[] BackupStates = ["", "with a passphrase", "cancelled", "created"];

    private static string BackupName(string state) => state.Length == 0 ? "Workspace backup" : $"Workspace backup - {state}";

    /// <summary>The backup window for one of its states, which <see cref="Prepare"/> brings it to once it's shown. Nothing is written.</summary>
    private static WorkspaceBackupDialog Backup(Func<CancellationToken, WorkspaceBackupSnapshot> capture, string state) => new(capture,
        _ => @"D:\Backups\RDPlex workspace.rdcmbackup",
        (_, _, _, _, _, _, _) => { if (state == "cancelled") throw new OperationCanceledException(); }) { Tag = state };

    /// <summary>The same windows for the audit, about the demo connections and without a main window.</summary>
    private static (string Name, Func<Window> Create)[] Backups(string folder)
    {
        var seeded = Directory.CreateDirectory(Path.Combine(folder, "backup")).FullName;
        ScreenshotTour.Seed(seeded, Path.Combine(ScreenshotTour.RepositoryRoot(), "docs", "screenshots", "demo-profiles.json"));
        var store = new ProfileStore(Path.Combine(seeded, "connections.json"));
        var views = new SavedViewStore(Path.Combine(seeded, "savedviews.json"));
        var settings = new AppSettingsStore(Path.Combine(seeded, "settings.json"));
        // A backup is refused when a file isn't the one that was read.
        settings.Load();
        WorkspaceBackupSnapshot Capture(CancellationToken cancellation) => WorkspaceBackupCapture.Take(store, settings,
            new TemplateStore(Path.Combine(seeded, "templates.json")), views, [.. store.Load()], [.. views.Load()], "Dark", false, false, [], [], [], true, false, false, cancellation);
        return [.. BackupStates.Select(state => (BackupName(state), (Func<Window>)(() => Backup(Capture, state))))];
    }

    /// <summary>Brings a window that was just shown to the state it's made for: a backup window reads the workspace first.</summary>
    internal static void Prepare(Window window)
    {
        if (window is not WorkspaceBackupDialog { Tag: string state } dialog) return;
        void Until(string what, Func<bool> reached)
        {
            for (var wait = 0; wait < 100 && !reached(); wait++) LiveLabChecks.Pump(TimeSpan.FromMilliseconds(50));
            if (!reached()) throw new InvalidOperationException($"The backup window never showed {what}: {((TextBlock)dialog.FindName("BackupStatus")).Text}");
        }
        Until("its review", () => ((UIElement)dialog.FindName("Review")).Visibility == Visibility.Visible);
        if (state == "with a passphrase") ((CheckBox)dialog.FindName("ProtectWithPassphrase")).IsChecked = true;
        if (state is not ("cancelled" or "created")) return;
        // From the message loop, as a click does, so that the dialog comes back to this thread after its work.
        dialog.Dispatcher.BeginInvoke(() => Raise((Button)dialog.FindName("ChooseLocation")));
        Until($"that it's {state}", () => ((TextBlock)dialog.FindName("BackupStatus")).Text.Contains(state, StringComparison.Ordinal) ||
            ((TextBlock)dialog.FindName("BackupHeading")).Text.EndsWith(state, StringComparison.Ordinal));
    }

    /// <summary>Every window that has a picture. The audit measures the same ones, in the same state.</summary>
    internal static (string Name, Func<Window> Create)[] AllDialogs(string folder) => [.. Surfaces(folder), .. Backups(folder)];

    private static (string Name, Func<Window> Create)[] Surfaces(string folder)
    {
        var profiles = DemoProfiles();
        var groups = profiles.Select(profile => profile.Group).Distinct().ToArray();
        var tags = ProfileTags.Catalog(profiles).ToArray();
        var sql = profiles.Single(profile => profile.Name == "SQL 01");
        var templates = DemoTemplates();
        SavedView[] views =
        [
            new(Guid.NewGuid(), "Payments", "tag:payments", ConnectionListMode.All),
            new(Guid.NewGuid(), "Sydney production", "group:\"Sydney/Production\"", ConnectionListMode.All),
            new(Guid.NewGuid(), "SQL servers", "tag:sql", ConnectionListMode.All)
        ];
        ConnectionProfile[] some = [.. profiles.Take(4)];
        var typical = DialogTemplateChecks.Dialogs(folder).ToDictionary(item => item.Name, item => item.Create);
        return
        [
            ("Message", () => ChoiceDialog.CreateMessage("Couldn't save connections", "Your change wasn't saved because the connections file couldn't be written. Check that the file isn't open elsewhere and that the disk has space.",
                ChoiceDialogKind.Warning, "connections.json is open in another program.")),
            ("Confirmation", () => new ChoiceDialog("Save changes to “SQL 01”?", "It has an open session to sql01.syd.example.com. Save keeps that session as it is; Save and reconnect uses the new settings now.",
                [new("Save", "Save, and keep the open session unchanged", true), new("Save and reconnect", "Save and reconnect with the new settings"), new("Cancel", "Cancel the change")], ChoiceDialogKind.Information)),
            ("Keyboard shortcuts", () => Shortcuts(folder)),
            ("Settings", () => new SettingsDialog("System", false, _ => { }, _ => { }, _ => { }, setConfirmProduction: _ => { }, setReopenSessions: _ => { }, setArrowKeysLeave: _ => { })),
            ("Quick Connect", typical["Quick Connect"]),
            ("Connection editor", () => new ProfileDialog(sql, profiles)),
            ("New connection", () => new ProfileDialog(existingProfiles: profiles, templates: templates)),
            ("Edit selected connections", () => new BulkEditDialog(some, groups)),
            ("Move to group", () => new MoveToGroupDialog(some, GroupPath.Tree(groups))),
            ("Check connections", () => new ConnectionCheckDialog([.. some, .. profiles.Skip(8).Take(3)], new DemoProbe())),
            ("Add several connections", () => new AddSeveralDialog(GroupPath.Tree(groups))),
            ("Export connections", () => new ExportDialog(profiles, some)),
            ("Review import", () => new ProfileReviewDialog(ProfileChangePlan.Import([], profiles))),
            ("Restore connections", () => new ProfileReviewDialog(
                [.. Enumerable.Range(0, 3).Select(index => new ProfileRecoveryPoint("demo", new DateTimeOffset(2026, 12, 18 - 3 * index, 16, 42 - 11 * index, 7, TimeSpan.Zero)))],
                _ => ProfileChangePlan.Restore(profiles, Earlier()))),
            ("Saved views", () => new SavedViewsDialog(new SavedViewStore(Path.Combine(folder, "views.json")), views, "", ConnectionListMode.All, views[0].Id, groups, tags, [])),
            ("Saved view editor", () => new SavedViewEditorDialog("Edit saved view", views[1], views, groups, tags)),
            ("Filters", () => new SearchFiltersDialog(groups, tags)),
            ("Connection security", () => new SecurityDetailsDialog(SecurityChecks.Usual(SessionIdentity.Capture(sql)))),
            ("Connection security, nothing reported", () => new SecurityDetailsDialog(new RdpSessionSnapshot(1, RdpSessionState.Connected, RdpEndReason.None, "Connected", null, SessionIdentity.Capture(sql), null))),
            ("Manage tags", () => new TagManagerDialog(profiles, (_, _) => false)),
            ("Template editor", () => new TemplateEditorDialog("Edit template", templates, templates[0], profiles)),
            ("Template editor, Development", () => new TemplateEditorDialog("Edit template", templates, templates.Single(item => item.Environment == "Development"), profiles)),
            ("Templates", () => new TemplateManagerDialog(new TemplateStore(Path.Combine(folder, "templates.json")), templates, [sql.Name]))
        ];
    }

    /// <summary>The demo connections as an earlier recovery point has them: two not added yet, one with its old name.</summary>
    private static ConnectionProfile[] Earlier()
    {
        var profiles = DemoProfiles();
        profiles.Single(profile => profile.Name == "File server").Name = "File server (old)";
        return profiles[2..];
    }

    /// <summary>Answers at once as a branch with one computer off would; nothing is sent to any address.</summary>
    private sealed class DemoProbe : IReachabilityProbe
    {
        public Task<ReachabilityResult> CheckAsync(string host, int port, TimeSpan timeout, CancellationToken cancellation) => Task.FromResult(
            host.Contains("02", StringComparison.Ordinal) ? new ReachabilityResult(NameCheck.Resolved, PortCheck.TimedOut)
            : host.Contains("app", StringComparison.Ordinal) ? new ReachabilityResult(NameCheck.NotFound, PortCheck.NotChecked)
            : new ReachabilityResult(char.IsDigit(host[0]) ? NameCheck.Literal : NameCheck.Resolved, PortCheck.Open));
    }

    private static IReadOnlyList<AppCommand>? _realCommands;

    /// <summary>The shortcut reference with every command that the app really has: only then does its size mean anything.</summary>
    internal static Window Shortcuts(string folder) => new ShortcutReferenceDialog(_realCommands ??= RealCommands(folder));

    private static IReadOnlyList<AppCommand> RealCommands(string folder)
    {
        var data = Directory.CreateDirectory(Path.Combine(folder, Guid.NewGuid().ToString("N"))).FullName;
        var settings = new AppSettingsStore(Path.Combine(data, "settings.json"));
        // A main window applies its own theme when it's made. It gets the one in use now, and then every colour is put back,
        // because a check may have set the application's colours itself.
        var dark = ((System.Windows.Media.SolidColorBrush)Application.Current.Resources["WindowBackground"]).Color == ThemeManager.GetPalette("Dark")["WindowBackground"];
        settings.Save(new AppSettings { Appearance = dark ? "Dark" : "Light" });
        ResourceDictionary[] dictionaries = [Application.Current.Resources, ThemeManager.SelectionColors];
        var before = dictionaries.Select(dictionary => dictionary.Keys.Cast<object>().ToDictionary(key => key, key => dictionary[key])).ToArray();
        var main = new MainWindow(new ProfileStore(Path.Combine(data, "connections.json")), settings);
        // It was never shown, so it can't be closed as a window is: without this it would follow Windows' settings for the rest of the run.
        SystemParameters.StaticPropertyChanged -= typeof(MainWindow).GetMethod("SystemParameters_StaticPropertyChanged", NonPublicInstance)!
            .CreateDelegate<System.ComponentModel.PropertyChangedEventHandler>(main);
        for (var index = 0; index < dictionaries.Length; index++)
            foreach (var (key, value) in before[index]) dictionaries[index][key] = value;
        return [.. ((CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(main)!).Commands];
    }

    private static ConnectionTemplate[] DemoTemplates() =>
    [
        new(Guid.NewGuid(), "Production server", 3389, "Sydney/Production") { Username = @"CORP\ops.amelia", Environment = "Production", Tags = ["production"] },
        new(Guid.NewGuid(), "Branch kiosk", 3389, "Branch offices") { Username = @"CORP\ops.sam" },
        new(Guid.NewGuid(), "Lab machine", 3390, "Lab") { Environment = "Development", Display = new() { Width = 1920, Height = 1080, Scale = 125 } }
    ];

    internal static ConnectionProfile[] DemoProfiles() =>
        [.. ProfileStore.Deserialize(File.ReadAllText(Path.Combine(ScreenshotTour.RepositoryRoot(), "docs", "screenshots", "demo-profiles.json")))];

    // ----- The main window and everything that belongs to a session -----

    private static void MainWindows(string folder)
    {
        if (_only.Length > 0 && !new[] { "main", "session window", "go to", "workspace backup" }.Any(_only.ToLowerInvariant().Contains)) return;
        var empty = Directory.CreateDirectory(Path.Combine(folder, "empty")).FullName;
        Shoot(empty, "Main window - no connections", 1280, 800, _ => null);

        var seeded = Directory.CreateDirectory(Path.Combine(folder, "seeded")).FullName;
        ScreenshotTour.Seed(seeded, Path.Combine(ScreenshotTour.RepositoryRoot(), "docs", "screenshots", "demo-profiles.json"));
        new TemplateStore(Path.Combine(seeded, "templates.json")).Save(DemoTemplates());
        Shoot(seeded, "Main window - connections", 1280, 800, window => { Select(window, "Build agent 01"); return null; });
        Shoot(seeded, "Main window - largest", 1920, 1040, window => { Select(window, "Build agent 01"); return null; });
        Shoot(seeded, "Main window - smallest", 1, 1, window => { Select(window, "SQL 01"); return null; });
        Shoot(seeded, "Main window - several selected", 1280, 800, window => { Select(window, "Build agent 01", "Build agent 02", "Domain controller 01"); return null; });
        Shoot(seeded, "Main window - several selected beside a session", 1280, 800, window => { Fail(window); Select(window, "Build agent 01", "Build agent 02", "Domain controller 01"); return null; });
        // A 1920 x 1080 laptop at 175%.
        Shoot(seeded, "Main window - laptop", 1097, 617, window => { Select(window, "Build agent 01"); return null; });
        Shoot(seeded, "Main window - search", 1280, 800, window => { ((TextBox)window.FindName("SearchBox")).Text = "tag:web syd"; return null; });
        foreach (var state in BackupStates)
        {
            Shoot(seeded, BackupName(state), 1280, 800, window =>
            {
                var dialog = Backup(window.CaptureWorkspaceBackup, state);
                dialog.Owner = window;
                dialog.ShowActivated = false;
                dialog.Show();
                Prepare(dialog);
                return dialog;
            });
        }
        Shoot(seeded, "Go to", 1280, 800, window =>
        {
            Invoke(window, "ShowCommandPalette", [typeof(string), typeof(bool)], "", false);
            return window.OwnedWindows.OfType<CommandPalette>().Single();
        });
        Shoot(seeded, "Main window - connecting", 1280, 800, window => { Open(window, "Perth branch server", "192.0.2.10", 3389); return null; });
        Shoot(seeded, "Main window - failed session", 1280, 800, window => { Fail(window); return null; });
        Shoot(seeded, "Main window - failed session, smallest", 1, 1, window => { Fail(window); return null; });
        Shoot(seeded, "Main window - name not found", 1280, 800, window =>
        {
            window.ReachabilityProbe = new Probe(new(NameCheck.NotFound, PortCheck.NotChecked));
            Fail(window);
            Raise(window.Tabs[^1].View!.CheckConnectionButton);
            return null;
        });
        Shoot(seeded, "Main window - waiting to reconnect", 1280, 800, window =>
        {
            window.ReachabilityProbe = new Probe(new(NameCheck.Resolved, PortCheck.TimedOut));
            Fail(window);
            window.Tabs[^1].View!.WaitSwitch.IsChecked = true;
            return null;
        });
        Shoot(seeded, "Main window - many tabs", 1, 1, window =>
        {
            for (var number = 1; number <= 9; number++) Open(window, $"Payments application server {number}", "192.0.2.10", 3389);
            return null;
        });
        Shoot(seeded, "Main window - remote display", 1280, 800, window =>
        {
            Fail(window);
            window.Tabs[^1].View!.DisplayButton.IsChecked = true;
            return window.Tabs[^1].View!.DisplayPopup;
        });
        Shoot(seeded, "Main window - session menu", 1280, 800, window =>
        {
            Fail(window);
            Raise(window.Tabs[^1].View!.MoreButton);
            return window.Tabs[^1].Container.ContextMenu;
        });
        Shoot(seeded, "Main window - more menu", 1280, 800, window =>
        {
            var more = (Button)window.FindName("MoreButton");
            Raise(more);
            return more.ContextMenu;
        });
        Shoot(seeded, "Main window - connection menu", 1280, 800, window =>
        {
            Select(window, "SQL 01");
            var list = (ListBox)window.FindName("ConnectionsList");
            list.ContextMenu!.PlacementTarget = list;
            list.ContextMenu.IsOpen = true;
            return list.ContextMenu;
        });
        foreach (var (name, width, height) in new[] { ("Session window", 0d, 0d), ("Session window - smallest", 1, 1), ("Session window - largest", 1920, 1040) })
        {
            Shoot(seeded, name, 1280, 800, window =>
            {
                Fail(window);
                ((CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!).Get("session.newwindow").Execute();
                Settle(window);
                var separate = window.Tabs[^1].SeparateWindow!;
                // A part outside the screen isn't always drawn, so the largest starts in the corner.
                if (width > separate.MinWidth) ToCorner(separate);
                if (width > 0) (separate.Width, separate.Height) = (Math.Max(width, separate.MinWidth), Math.Max(height, separate.MinHeight));
                return separate;
            });
        }
        Shoot(seeded, "Main window - session in its own window", 1280, 800, window =>
        {
            Fail(window);
            ((CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!).Get("session.newwindow").Execute();
            return null;
        });
    }

    /// <summary>One window state in both themes at each scale; <paramref name="arrange"/> may return another window, a menu or a popup to take instead.</summary>
    private static void Shoot(string data, string name, double width, double height, Func<MainWindow, object?> arrange)
    {
        if (!Wanted(name)) return;
        var window = new MainWindow(new ProfileStore(Path.Combine(data, "connections.json")), new AppSettingsStore(Path.Combine(data, "settings.json")))
            { Width = width, Height = height, ProductionPrompt = _ => true };
        Place(window);
        try
        {
            window.Show();
            Settle(window);
            Invoke(window, "SetAppearance", [typeof(string)], "Light");
            if (width >= 1900) ToCorner(window);
            (window.Width, window.Height) = (Math.Max(width, window.MinWidth), Math.Max(height, window.MinHeight));
            Settle(window);
            var arranged = arrange(window);
            var subject = arranged as Window ?? window;
            Settle(subject);
            var wanted = new Size(subject.Width, subject.Height);
            foreach (var appearance in Appearances)
            {
                Invoke(window, "SetAppearance", [typeof(string)], appearance);
                foreach (var scale in _scales)
                {
                    if (subject is WorkspaceBackupDialog) FitOneScreen(subject, wanted, 96 * scale / 100);
                    else LayoutAuditWindows.SetDpi(subject, 96 * scale / 100);
                    Settle(subject);
                    var shown = arranged switch
                    {
                        ContextMenu menu => (HwndSource?)PresentationSource.FromVisual(menu),
                        Popup popup => (HwndSource?)PresentationSource.FromVisual(popup.Child),
                        _ => (HwndSource?)PresentationSource.FromVisual(subject)
                    };
                    if (shown is null) throw new InvalidOperationException($"{name} closed before its picture.");
                    Save(shown.Handle, name, appearance, scale);
                }
            }
        }
        finally
        {
            MonitorLayout.Simulated = null;
            foreach (var tab in window.Tabs.ToArray()) Invoke(window, "CloseTab", [typeof(WorkspaceTab), typeof(bool)], tab, false);
            window.Close();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
        }
    }

    /// <summary>The same answer every time, without looking anything up.</summary>
    private sealed class Probe(ReachabilityResult result) : IReachabilityProbe
    {
        public Task<ReachabilityResult> CheckAsync(string host, int port, TimeSpan timeout, CancellationToken cancellation) => Task.FromResult(result);
    }

    private static void Raise(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));

    private static void Select(MainWindow window, params string[] names)
    {
        var list = (ListBox)window.FindName("ConnectionsList");
        list.SelectedItems.Clear();
        foreach (var name in names) list.SelectedItems.Add(window.Profiles.Single(profile => profile.Name == name));
        Settle(window);
    }

    private static void Fail(MainWindow window)
    {
        // Nothing listens on a port that is bound but not listening, so the failure is immediate and honest.
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var saved = window.Profiles.Single(profile => profile.Name == "Print server");
        var (host, port) = (saved.Host, saved.Port);
        var tab = Open(window, saved.Name, "127.0.0.1", ((IPEndPoint)reserved.LocalEndPoint!).Port);
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (tab.Session.HasActiveSession && DateTime.UtcNow < deadline) LiveLabChecks.Pump(TimeSpan.FromMilliseconds(200));
        // The failure is real; the page then shows it for the computer in the demo data, which has a name.
        (saved.Host, saved.Port) = (host, port);
        Invoke(window, "ApplySnapshot", [typeof(WorkspaceTab), typeof(RdpSessionSnapshot)], tab,
            tab.Snapshot! with { Sequence = tab.Snapshot!.Sequence + 1, Identity = tab.Identity with { Host = host, Port = port } });
    }

    /// <summary>A saved connection from the demo data, at another address, so what a session offers for it is all there.</summary>
    private static WorkspaceTab Open(MainWindow window, string name, string host, int port)
    {
        var saved = window.Profiles.FirstOrDefault(profile => profile.Name == name);
        if (saved is not null) (saved.Host, saved.Port) = (host, port);
        Invoke(window, "OpenTab", [typeof(ConnectionProfile)], saved ?? new ConnectionProfile { Name = name, Host = host, Port = port, Environment = "Staging" });
        LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
        return window.Tabs[^1];
    }

    // ----- Helpers -----

    /// <summary>On a monitor at 100% when there is one, so the title bar is drawn at that scale.</summary>
    private static void Place(Window window)
    {
        var monitor = MonitorLayout.GetMonitors().OrderBy(item => item.Dpi.Value).First();
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.IsHitTestVisible = false; // the mouse pointer may rest where the window opens, and would light up what is under it
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        LayoutAuditWindows.AllowAnySize(window);
        window.SourceInitialized += (_, _) =>
        {
            var bounds = LayoutAuditWindows.Bounds(window);
            LayoutAuditWindows.SetBounds(window, bounds with { X = monitor.WorkArea.X + 20, Y = monitor.WorkArea.Y + 20 });
        };
    }

    /// <summary>The corner of the monitor that <see cref="Place"/> uses, for a window as large as the screen.</summary>
    private static void ToCorner(Window window)
    {
        var area = MonitorLayout.GetMonitors().OrderBy(item => item.Dpi.Value).First().WorkArea;
        LayoutAuditWindows.SetBounds(window, LayoutAuditWindows.Bounds(window) with { X = area.X, Y = area.Y });
    }

    private static void Settle(Window window)
    {
        LayoutAuditWindows.Idle(window);
        LiveLabChecks.Pump(TimeSpan.FromMilliseconds(120));
        LayoutAuditWindows.Idle(window);
    }

    private static void Save(Window window, string name, string appearance, int scale) =>
        Save(new WindowInteropHelper(window).Handle, name, appearance, scale);

    private static void Save(IntPtr window, string name, string appearance, int scale)
    {
        LiveLabChecks.Pump(TimeSpan.FromMilliseconds(120));
        // Windows can draw a window that has just changed size a moment later than WPF lays it out: taken when two in a row are the same.
        var picture = ScreenshotTour.Capture(window);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            LiveLabChecks.Pump(TimeSpan.FromMilliseconds(120));
            var next = ScreenshotTour.Capture(window);
            var same = ScreenshotTour.SamePixels(picture, next);
            picture.Dispose();
            picture = next;
            if (same) break;
        }
        using var final = picture;
        if (!IsDrawn(picture, scale)) throw new InvalidOperationException($"The picture of {name} ({appearance}, {scale}%) has nothing in it: Windows didn't draw the window.");
        picture.Save(Path.Combine(_output, $"{name} - {appearance} {scale}.png"), System.Drawing.Imaging.ImageFormat.Png);
        _count++;
        Console.WriteLine($"SURFACE {name} - {appearance} {scale}: {picture.Width} x {picture.Height}");
    }

    /// <summary>
    /// Whether anything shows below the title bar. With the screen off, WPF can leave a window empty while Windows still draws
    /// its frame. Any text has dozens of shades at its edges; an empty window has two or three colours.
    /// </summary>
    internal static bool IsDrawn(System.Drawing.Bitmap picture, int scale)
    {
        var colours = new HashSet<int>();
        for (var y = Math.Min(48 * scale / 100, picture.Height / 3); y < picture.Height; y += 2)
            for (var x = 2; x < picture.Width - 2; x++)
                if (colours.Add(picture.GetPixel(x, y).ToArgb()) && colours.Count >= 16) return true;
        return false;
    }

    private static void Invoke(MainWindow window, string method, Type[] types, params object?[] arguments) =>
        typeof(MainWindow).GetMethod(method, NonPublicInstance, types)!.Invoke(window, arguments);
}
