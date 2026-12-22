using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RDCM;
using Color = System.Windows.Media.Color;
using Drawing = System.Drawing;
using FontFamily = System.Windows.Media.FontFamily;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

/// <summary>
/// The README screenshots (opt-in: <c>RDPlex.Tests.exe --screenshots &lt;folder&gt;</c>, run by
/// .github/scripts/New-RdcmScreenshots.ps1 on the rdcm-screenshots workflow; never part of the ordinary suite). Seeds a new
/// temporary workspace from docs/screenshots/demo-profiles.json through RDCM's own JSON import, opens the real
/// <see cref="MainWindow"/> with a visible frame of exactly 1280 × 800 (1600 × 900 for the Store) on a 100% display, and saves PNG captures of RDCM's own
/// windows only: PrintWindow of each window, an owned dialog composed over its main window, never the screen around them.
/// Tabs connect for real to fictional computers, so each shows what RDCM really shows for it: still connecting to a
/// documentation address that never answers, or the failure panel for a name that doesn't resolve. No remote desktop is
/// ever shown. It never reads or writes %LOCALAPPDATA%\RDCM.
/// </summary>
internal static class ScreenshotTour
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    // README pictures: 1280 × 800. Microsoft Store pictures (--store-screenshots): 1600 × 900, above the Store's
    // 1366 × 768 minimum for desktop screenshots and still inside a 1920 × 1080 display.
    private static int _frameWidth = 1280;
    private static int _frameHeight = 800;
    private static bool _store;
    private static readonly string[] Themes = ["Dark", "Light"];
    private static string _output = "";
    private static readonly List<string> Saved = [];

    public static int Run(string outputFolder, bool store = false)
    {
        try
        {
            _store = store;
            (_frameWidth, _frameHeight) = store ? (1600, 900) : (1280, 800);
            _output = Path.GetFullPath(outputFolder);
            Directory.CreateDirectory(_output);
            var demoData = Path.Combine(RepositoryRoot(), "docs", "screenshots", "demo-profiles.json");
            SidebarLayoutChecks.RunOnDispatcher(() => Tour(demoData));
            if (Volatile.Read(ref _stalls) > 0)
                throw new InvalidOperationException("A window stalled the tour (see STALL above), so the pictures may not show what they should.");
            Console.WriteLine($"PASS screenshots: {Saved.Count} pictures in {_output}");
            return 0;
        }
        catch (Exception exception)
        {
            Console.WriteLine($"FAIL screenshots: {exception}");
            return 1;
        }
    }

    private static void Tour(string demoData)
    {
        var workspace = Directory.CreateTempSubdirectory("rdcm-screenshots-");
        MainWindow? window = null;
        try
        {
            RequireStandardColours();
            Seed(workspace.FullName, demoData);
            window = new MainWindow(new ProfileStore(Path.Combine(workspace.FullName, "connections.json")),
                new AppSettingsStore(Path.Combine(workspace.FullName, "settings.json")))
            {
                Width = _frameWidth, Height = _frameHeight, WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            // Tabs open without the Production question; the question itself has its own picture.
            window.ProductionPrompt = _ => true;
            window.Show();
            window.Activate();
            Pump(TimeSpan.FromSeconds(2));
            RequireStandardScale(window);
            FitFrame(window);
            MoveCursorAway();
            StartStallGuard(new WindowInteropHelper(window).Handle);

            Begin("capturing the dialogs", TimeSpan.FromMinutes(4));
            foreach (var theme in Themes) { SetTheme(window, theme); Probe(window, "theme " + theme); }
            WithTabs(window);
        }
        finally
        {
            if (window is not null) Close(window);
            try { workspace.Delete(recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>The demo data set through RDCM's own JSON import, then the saved views, pins, favourites and recents.</summary>
    internal static void Seed(string folder, string demoData)
    {
        var store = new ProfileStore(Path.Combine(folder, "connections.json"));
        // As RDCM does: the import is reviewed against the inventory it loaded (here an empty one).
        var plan = store.PreviewImport(store.Load(), demoData);
        if (!plan.CanApply) throw new InvalidOperationException("The demo data set can't be imported.");
        store.Apply(plan);
        var expected = ProfileStore.Deserialize(File.ReadAllText(demoData));
        var imported = store.Load();
        if (imported.Count != expected.Count)
            throw new InvalidOperationException($"The import added {imported.Count} of the {expected.Count} demo connections.");

        Guid Id(string name) => imported.Single(profile => profile.Name == name).Id;
        SavedView[] views =
        [
            new(Guid.Parse("919e6403-a9f8-4913-a076-00198b3a80cd"), "Payments", "tag:payments", ConnectionListMode.All),
            new(Guid.Parse("b112807e-034e-4ad8-9b0e-d341409ab5ae"), "Sydney production", "group:\"Sydney/Production\"", ConnectionListMode.All),
            new(Guid.Parse("d6a0ad28-bb06-44ca-8639-65f13b5f94ca"), "SQL servers", "tag:sql", ConnectionListMode.All)
        ];
        new SavedViewStore(Path.Combine(folder, "savedviews.json")).Save(views);
        var now = DateTimeOffset.Now;
        new AppSettingsStore(Path.Combine(folder, "settings.json")).Save(new AppSettings
        {
            Appearance = "Dark",
            FavoriteProfileIds = [Id("Perth branch server"), Id("SQL 01"), Id("Web 01"), Id("Payments API")],
            RecentConnections =
            [
                new() { ProfileId = Id("Perth branch server"), LastConnected = now.AddMinutes(-12) },
                new() { ProfileId = Id("SQL 01"), LastConnected = now.AddHours(-2) },
                new() { ProfileId = Id("Web 01"), LastConnected = now.AddHours(-5) },
                new() { ProfileId = Id("Build agent 01"), LastConnected = now.AddDays(-1) },
                new() { ProfileId = Id("File server"), LastConnected = now.AddDays(-3) }
            ],
            LastAttempts =
            [
                new() { ProfileId = Id("Perth branch server"), At = now.AddMinutes(-12), Outcome = ConnectionAttempt.Connected },
                new() { ProfileId = Id("SQL 01"), At = now.AddHours(-2), Outcome = ConnectionAttempt.Connected },
                new() { ProfileId = Id("Web 01"), At = now.AddHours(-5), Outcome = ConnectionAttempt.Connected },
                new() { ProfileId = Id("Build agent 01"), At = now.AddDays(-1), Outcome = ConnectionAttempt.Connected },
                new() { ProfileId = Id("File server"), At = now.AddDays(-3), Outcome = ConnectionAttempt.Connected },
                new() { ProfileId = Id("SQL 02 (replica)"), At = now.AddDays(-4), Outcome = ConnectionAttempt.Failed, Failure = nameof(RdpFailureCategory.Unreachable) }
            ],
            PinnedViews = [.. views.Select(view => view.Id)],
            CollapsedGroups = ["Development", "Infrastructure", "Lab", "Melbourne"]
        });
    }

    // ------------------------------------------------------------------------------------------------------------
    // Dialogs over the empty workspace: the editor, an .rdp import, Add several connections and the Production question.
    // ------------------------------------------------------------------------------------------------------------

    private static void WithoutTabs(MainWindow window)
    {
        var importFolder = Directory.CreateTempSubdirectory("rdcm-screenshots-rdp-");
        try
        {
            var files = WriteRdpFiles(importFolder.FullName);
            foreach (var theme in Themes)
            {
                SetTheme(window, theme);
                var suffix = theme.ToLowerInvariant();
                var sql = Profile(window, "SQL 01");
                Select(window, sql);

                Modal<ProfileDialog>(() => Invoke(window, "EditProfile", [typeof(ConnectionProfile), typeof(WorkspaceTab)], sql, null),
                    dialog =>
                    {
                        Pump(TimeSpan.FromSeconds(0.5));
                        FitOver(window, dialog);
                        Pump(TimeSpan.FromSeconds(1));
                        Shot($"connection-editor-{suffix}", window, dialog);
                    });

                Modal<ProfileReviewDialog>(() => window.ImportFiles(files), review =>
                {
                    // The exact duplicate, so the picture shows the choice there is for it.
                    var rows = (System.Windows.Controls.ListBox)review.FindName("ChangeRows");
                    rows.SelectedIndex = 2;
                    rows.ScrollIntoView(rows.SelectedItem);
                    Pump(TimeSpan.FromSeconds(1));
                    Shot($"import-review-{suffix}", window, review);
                });

                var addSeveral = new ModalWatch<AddSeveralDialog>(dialog =>
                {
                    dialog.ComputersBox.Text = "kiosk[01-08].wh.example.net";
                    dialog.GroupBox.Text = "Branch offices/Brisbane";
                    dialog.UserBox.Text = @"CORP\ops.sam";
                    Pump(TimeSpan.FromSeconds(1));
                    Shot($"add-several-{suffix}", window, dialog);
                    dialog.ReviewButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, dialog.ReviewButton));
                    // Review closes the dialog when the list is usable; otherwise the watch closes it and the review never opens.
                    return !dialog.IsVisible;
                });
                var addReview = new ModalWatch<ProfileReviewDialog>(review =>
                {
                    Pump(TimeSpan.FromSeconds(1));
                    Shot($"add-several-review-{suffix}", window, review);
                    return false;
                });
                try { Invoke(window, "AddSeveral", []); }
                finally
                {
                    addSeveral.Finish("Add several connections");
                    addReview.Finish("The Add several review");
                }

                var search = (TextBox)window.FindName("SearchBox");
                search.Text = "tag:web syd";
                Pump(TimeSpan.FromSeconds(1));
                Shot($"search-{suffix}", window);
                search.Clear();
                Pump(TimeSpan.FromSeconds(1));

                Select(window, sql);
                Palette(window, sessions: false, $"go-to-{suffix}");
            }

            // Last, because declining leaves "Didn't connect" in the status bar.
            foreach (var theme in Themes)
            {
                SetTheme(window, theme);
                var suffix = theme.ToLowerInvariant();
                var sql = Profile(window, "SQL 01");
                window.ProductionPrompt = null;
                try
                {
                    Modal<ChoiceDialog>(() => Invoke(window, "OpenTab", [typeof(ConnectionProfile)], sql), question =>
                    {
                        Pump(TimeSpan.FromSeconds(1));
                        Shot($"production-confirmation-{suffix}", window, question);
                    });
                }
                finally
                {
                    window.ProductionPrompt = _ => true;
                }
                if (window.Tabs.Count != 0) throw new InvalidOperationException("Closing the Production question opened a tab.");
            }
        }
        finally
        {
            try { importFolder.Delete(recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>Fictional .rdp files: two new, one already saved, one similar to a saved one and one through a gateway.</summary>
    private static string[] WriteRdpFiles(string folder)
    {
        (string Name, string Text)[] files =
        [
            ("Finance reporting.rdp", "full address:s:fin-rpt01.mel.example.com\r\nusername:s:CORP\\ops.amelia\r\nscreen mode id:i:2\r\nredirectprinters:i:0\r\n"),
            ("Warehouse kiosk 02.rdp", "full address:s:192.0.2.42\r\nusername:s:CORP\\ops.sam\r\n"),
            ("SQL 01.rdp", "full address:s:sql01.syd.example.com\r\nusername:s:CORP\\dba.priya\r\n"),
            ("Web 02 admin.rdp", "full address:s:web02.syd.example.com\r\nusername:s:CORP\\adm.jordan\r\n"),
            ("Payroll.rdp", "full address:s:payroll01.corp.example.com\r\nusername:s:CORP\\ops.amelia\r\ngatewayhostname:s:gateway.example.com\r\ngatewayusagemethod:i:1\r\n")
        ];
        return [.. files.Select(file =>
        {
            var path = Path.Combine(folder, file.Name);
            File.WriteAllText(path, file.Text);
            return path;
        })];
    }

    // ------------------------------------------------------------------------------------------------------------
    // Session tabs: the overview, search, Go to…, a failed tab's recovery panel and Sessions.
    // ------------------------------------------------------------------------------------------------------------

    private static void WithTabs(MainWindow window)
    {
        // Branch computers whose addresses are documentation ones (RFC 5737): nothing answers, so Remote Desktop is honestly
        // still connecting when the overview is taken, and no remote desktop is shown.
        Probe(window, "before dark");
        SetTheme(window, "Dark");
        Probe(window, "after dark");
        Begin("opening the branch tabs", TimeSpan.FromMinutes(1));
        var tabs = new[] { "Brisbane branch server", "Warehouse kiosk 01", "Perth front desk", "Perth branch server" }
            .Select(name => { var tab = OpenTab(window, name); Probe(window, "opened " + name); return tab; }).ToList();
        // Home with the four sessions in the title bar shows more of RDPlex than a session that is still connecting.
        ((TabControl)window.FindName("WorkspaceTabs")).SelectedItem = window.FindName("HomeTab");
        Pump(TimeSpan.FromSeconds(0.5)); Probe(window, "home");
        ((ListBox)window.FindName("ConnectionsList")).ScrollIntoView(Profile(window, "Backup server"));
        Select(window, Profile(window, "Build agent 01"));
        Pump(TimeSpan.FromSeconds(1));
        Console.WriteLine($"Overview tabs: {Describe(window)}");
        void RequireConnecting()
        {
            if (tabs.Any(tab => tab.Session.Snapshot.State != RdpSessionState.Connecting))
                throw new InvalidOperationException($"The overview shows four connecting tabs, but the tabs are: {Describe(window)}.");
        }
        foreach (var theme in Themes)
        {
            SetTheme(window, theme);
            RequireConnecting();
            Probe(window, "before overview " + theme);
            Shot($"overview-{theme.ToLowerInvariant()}", window);
            Probe(window, "after overview " + theme);
            // A tab here only goes from connecting to failed, so connecting after the capture means connecting during it.
            RequireConnecting();
        }
        if (!_store) SocialPreview(Path.Combine(_output, "overview-dark.png"));

        // Five tabs would scroll the tab strip; the failure picture keeps three.
        foreach (var tab in tabs.Where(tab => tab.Identity.Name is "Warehouse kiosk 01" or "Perth front desk"))
        {
            Invoke(window, "CloseTab", [typeof(WorkspaceTab), typeof(bool)], tab, false);
        }
        Pump(TimeSpan.FromSeconds(1));

        // A fictional computer: Remote Desktop can't find it, Check connection says why, and Reconnect when available waits.
        Begin("showing a failed tab's recovery", TimeSpan.FromMinutes(2.5));
        var failed = OpenTab(window, "Print server");
        WaitForEnd(window, [failed], TimeSpan.FromSeconds(90));
        Select(window, Profile(window, "Print server"));
        if (failed.Session.Snapshot.State != RdpSessionState.Failed || failed.View is not { } view)
            throw new InvalidOperationException($"Print server is {failed.Session.Snapshot.State}, not failed.");
        Press(view.CheckConnectionButton);
        LiveLabChecks.PumpUntil(() => failed.Recovery.Check is null, TimeSpan.FromSeconds(10));
        Pump(TimeSpan.FromSeconds(1));
        Press(view.WaitSwitch);
        Pump(TimeSpan.FromSeconds(7));
        foreach (var theme in Themes)
        {
            Probe(window, "before recovery " + theme);
            SetTheme(window, theme);
            Probe(window, "recovery " + theme);
            Shot($"failure-recovery-{theme.ToLowerInvariant()}", window);
        }

        Begin("capturing Sessions", TimeSpan.FromMinutes(1));
        foreach (var theme in Themes)
        {
            SetTheme(window, theme);
            Palette(window, sessions: true, $"sessions-{theme.ToLowerInvariant()}");
        }
        Console.WriteLine($"Final tabs: {Describe(window)}");
    }

    private static void Palette(MainWindow window, bool sessions, string name)
    {
        window.Activate();
        Invoke(window, "ShowCommandPalette", [typeof(string), typeof(bool)], "", sessions);
        var palette = window.OwnedWindows.OfType<CommandPalette>().Single();
        Pump(TimeSpan.FromSeconds(1.5));
        Shot(name, window, palette);
        palette.Close();
        Pump(TimeSpan.FromSeconds(0.5));
    }

    private static WorkspaceTab OpenTab(MainWindow window, string name)
    {
        var before = window.Tabs.Count;
        Invoke(window, "OpenTab", [typeof(ConnectionProfile)], Profile(window, name));
        if (window.Tabs.Count != before + 1) throw new InvalidOperationException($"No tab opened for {name}.");
        var tab = window.Tabs[^1];
        LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State != RdpSessionState.Created, TimeSpan.FromSeconds(10));
        return tab;
    }

    private static void WaitForEnd(MainWindow window, IReadOnlyList<WorkspaceTab> tabs, TimeSpan timeout)
    {
        LiveLabChecks.PumpUntil(() => tabs.All(tab => tab.Session.Snapshot.State is RdpSessionState.Connected
            or RdpSessionState.Failed or RdpSessionState.Disconnected), timeout);
        Console.WriteLine($"Tabs: {Describe(window)}");
    }

    private static string Describe(MainWindow window) =>
        string.Join(", ", window.Tabs.Select(tab => $"{tab.Identity.Name} {tab.Session.Snapshot.State}"));

    private static void Close(MainWindow window)
    {
        Begin("closing RDPlex", TimeSpan.FromSeconds(75));
        foreach (var tab in window.Tabs.ToList())
        {
            tab.Session.DisconnectSession();
        }
        LiveLabChecks.PumpUntil(() => window.Tabs.All(tab => !tab.Session.HasActiveSession), TimeSpan.FromSeconds(30));
        window.PrepareForFatalExit();
        window.Close();
        Pump(TimeSpan.FromSeconds(1));
    }

    // ------------------------------------------------------------------------------------------------------------
    // Window, theme and dialog helpers
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Keeps a dialog taller than the main window inside its picture: centred over it, with a margin.</summary>
    private static void FitOver(Window owner, Window dialog)
    {
        const double margin = 24;
        var height = Math.Min(dialog.ActualHeight, owner.ActualHeight - 2 * margin);
        dialog.SizeToContent = SizeToContent.Manual;
        dialog.Height = height;
        dialog.Top = owner.Top + (owner.ActualHeight - height) / 2;
        dialog.Left = owner.Left + (owner.ActualWidth - dialog.ActualWidth) / 2;
    }

    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr state);
    private delegate bool EnumProc(IntPtr window, IntPtr state);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, System.Text.StringBuilder text, int size);
    private static int _probe;

    private static void Probe(MainWindow window, string step)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var (outer, frame) = Bounds(handle);
        using var printed = Capture(handle);
        using var screen = new Drawing.Bitmap(frame.Width, frame.Height);
        using (var graphics = Drawing.Graphics.FromImage(screen)) graphics.CopyFromScreen(frame.Location, Drawing.Point.Empty, frame.Size);
        string Edge(Drawing.Bitmap picture) => string.Join(" ", new[] { 100, 400, 700, 890 }.Select(y =>
        {
            var width = picture.Width; var last = picture.GetPixel(width - 2, y); var inner = picture.GetPixel(width - 20, y);
            var strip = 0;
            while (strip < 60 && Math.Abs(picture.GetPixel(width - 2 - strip, y).R - last.R) < 6) strip++;
            return $"{y}:{inner.R}/{last.R}/{strip}";
        }));
        Console.WriteLine($"PROBE {++_probe} {step}: outer {outer} frame {frame} content {((FrameworkElement)window.Content).ActualWidth} print [{Edge(printed)}] screen [{Edge(screen)}]");
        printed.Save(Path.Combine(_output, $"probe-{_probe:00}-print.png")); screen.Save(Path.Combine(_output, $"probe-{_probe:00}-screen.png"));
        if (_probe is 1 or 6 or 12)
            EnumChildWindows(handle, (child, _) =>
            {
                var name = new System.Text.StringBuilder(200); GetClassName(child, name, 200); GetWindowRect(child, out var r);
                Console.WriteLine($"  child {name} visible {IsWindowVisible(child)} {r.ToRectangle()}"); return true;
            }, IntPtr.Zero);
    }

    private static void RequireStandardColours()
    {
        if (SystemParameters.HighContrast)
            throw new InvalidOperationException(
                "Windows High Contrast is on. The screenshots show RDPlex's dark and light themes, so turn High Contrast off first.");
    }

    private static void RequireStandardScale(Window window)
    {
        var dpi = VisualTreeHelper.GetDpi(window);
        if (Math.Abs(dpi.PixelsPerInchX - 96) > 0.01 || Math.Abs(dpi.PixelsPerInchY - 96) > 0.01)
            throw new InvalidOperationException(
                $"RDPlex's window is on a monitor at {dpi.PixelsPerInchX:0} DPI; screenshots are taken at 100% (96 DPI) only.");
    }

    /// <summary>Sizes the window so its visible frame (without the invisible resize borders) is exactly the tour's frame size.</summary>
    private static void FitFrame(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var (outer, frame) = Bounds(handle);
        window.Width = _frameWidth + (outer.Width - frame.Width);
        window.Height = _frameHeight + (outer.Height - frame.Height);
        Pump(TimeSpan.FromSeconds(1));
        (_, frame) = Bounds(handle);
        if (frame.Width != _frameWidth || frame.Height != _frameHeight)
            throw new InvalidOperationException($"RDPlex's window is {frame.Width} × {frame.Height}, not {_frameWidth} × {_frameHeight}.");
    }

    private static void SetTheme(MainWindow window, string appearance)
    {
        Invoke(window, "SetAppearance", [typeof(string)], appearance);
        Pump(TimeSpan.FromSeconds(1));
    }

    private static ConnectionProfile Profile(MainWindow window, string name) => window.Profiles.Single(profile => profile.Name == name);

    private static void Select(MainWindow window, ConnectionProfile profile)
    {
        var list = (ListBox)window.FindName("ConnectionsList");
        list.SelectedItem = profile;
        list.ScrollIntoView(profile);
        Pump(TimeSpan.FromSeconds(0.5));
        // From the top, so no picture starts halfway through a row; the tour's selections are near it or in a dialog anyway.
        Descendant<ScrollViewer>(list)?.ScrollToTop();
        Pump(TimeSpan.FromSeconds(0.5));
    }

    private static T? Descendant<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) return match;
            if (Descendant<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private static void SelectTab(MainWindow window, WorkspaceTab tab)
    {
        ((TabControl)window.FindName("WorkspaceTabs")).SelectedItem = tab.Container;
        Pump(TimeSpan.FromSeconds(1));
    }

    private static void Press(System.Windows.Controls.Primitives.ButtonBase button)
    {
        if (!button.IsEnabled || !button.IsVisible) return;
        if (button is ToggleButton toggle) toggle.IsChecked = toggle.IsChecked != true;
        else button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
    }

    private static void Invoke(MainWindow window, string method, Type[] parameters, params object?[] arguments)
    {
        var info = typeof(MainWindow).GetMethod(method, NonPublicInstance, parameters)
            ?? throw new MissingMethodException(nameof(MainWindow), method);
        try { info.Invoke(window, arguments); }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
        }
    }

    private static void Pump(TimeSpan duration) => LiveLabChecks.Pump(duration);

    /// <summary>Runs <paramref name="act"/> on the modal window of type T that <paramref name="open"/> shows, then closes it.</summary>
    private static void Modal<T>(Action open, Action<T> act) where T : Window
    {
        var watch = new ModalWatch<T>(modal =>
        {
            act(modal);
            return false;
        });
        try { open(); }
        finally { watch.Finish(typeof(T).Name); }
    }

    /// <summary>Waits for a visible window of type T and runs the action on it once; closes it unless the action did.</summary>
    private sealed class ModalWatch<T> where T : Window
    {
        private readonly DispatcherTimer _timer;
        private bool _seen;
        private Exception? _failure;

        /// <param name="act">Returns true when it closed the window itself (for example through its default button).</param>
        public ModalWatch(Func<T, bool> act)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
            _timer.Tick += (_, _) =>
            {
                var modal = Application.Current.Windows.OfType<T>().FirstOrDefault(window => window.IsVisible && window.IsLoaded);
                if (modal is null) return;
                _timer.Stop();
                _seen = true;
                var closedByAction = false;
                try
                {
                    closedByAction = act(modal);
                }
                catch (Exception exception)
                {
                    _failure = exception;
                }
                if (!closedByAction && modal.IsVisible) modal.Close();
            };
            _timer.Start();
        }

        public void Finish(string what)
        {
            _timer.Stop();
            if (_failure is not null) throw new InvalidOperationException($"{what}: the screenshot step failed.", _failure);
            if (!_seen) throw new InvalidOperationException($"{what} didn't open.");
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Capture: PrintWindow of RDCM's own windows (PW_RENDERFULLCONTENT), cropped to the visible frame, dialogs composed
    // over the main window at their real positions.
    // ------------------------------------------------------------------------------------------------------------

    private static void Shot(string name, params Window[] windows)
    {
        // The runner's mouse pointer may rest over a window, and would light up what is under it.
        foreach (var window in windows) window.IsHitTestVisible = false;
        windows[0].UpdateLayout();
        Pump(TimeSpan.FromSeconds(0.4));
        var captures = windows.Select(window =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            return (Bitmap: Capture(handle), Bounds(handle).Frame);
        }).ToList();
        try
        {
            RequireCaptionMatchesTheme(name, captures[0].Bitmap);
            var left = captures.Min(capture => capture.Frame.Left);
            var top = captures.Min(capture => capture.Frame.Top);
            var right = captures.Max(capture => capture.Frame.Right);
            var bottom = captures.Max(capture => capture.Frame.Bottom);
            using var canvas = new Drawing.Bitmap(right - left, bottom - top, Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var graphics = Drawing.Graphics.FromImage(canvas))
            {
                graphics.Clear(Drawing.Color.Transparent);
                for (var index = 0; index < captures.Count; index++)
                {
                    var (bitmap, frame) = captures[index];
                    var at = new Drawing.Rectangle(new Drawing.Point(frame.Left - left, frame.Top - top), frame.Size);
                    if (index > 0 && windows[index].WindowStyle != WindowStyle.None) DrawFramed(graphics, bitmap, at);
                    else graphics.DrawImageUnscaled(bitmap, at.Location);
                }
            }
            var path = Path.Combine(_output, name + ".png");
            canvas.Save(path, Drawing.Imaging.ImageFormat.Png);
            Saved.Add(name);
            Console.WriteLine($"SHOT {name}.png {canvas.Width} x {canvas.Height}");
        }
        finally
        {
            foreach (var (bitmap, _) in captures) bitmap.Dispose();
        }
    }

    /// <summary>Windows draws a window's shadow, thin border and round corners on the screen itself, so PrintWindow leaves them out and
    /// a dialog would run into the window behind it. They are drawn here as Windows 11 shows them.</summary>
    private static void DrawFramed(Drawing.Graphics graphics, Drawing.Bitmap picture, Drawing.Rectangle at)
    {
        const int radius = 8, spread = 28, drop = 10, darkest = 46;
        var bounds = graphics.VisibleClipBounds;
        using (var shadow = new Drawing.Bitmap((int)bounds.Width, (int)bounds.Height, Drawing.Imaging.PixelFormat.Format32bppPArgb))
        {
            using (var shade = Drawing.Graphics.FromImage(shadow))
            {
                // Each ring replaces the one around it, so the shadow gets darker towards the window without adding up.
                shade.CompositingMode = Drawing.Drawing2D.CompositingMode.SourceCopy;
                for (var ring = spread; ring >= 0; ring--)
                {
                    var nearness = 1 - ring / (spread + 1.0);
                    using var brush = new Drawing.SolidBrush(Drawing.Color.FromArgb((int)Math.Round(darkest * nearness * nearness), 0, 0, 0));
                    var around = Drawing.Rectangle.Inflate(at, ring, ring);
                    around.Offset(0, drop);
                    using var path = Rounded(around, radius + ring);
                    shade.FillPath(brush, path);
                }
            }
            graphics.DrawImageUnscaled(shadow, 0, 0);
        }
        graphics.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
        // So that whole pixels stay whole: the window's own picture is copied exactly.
        graphics.PixelOffsetMode = Drawing.Drawing2D.PixelOffsetMode.Half;
        using (var inside = Rounded(at, radius))
        using (var brush = new Drawing.TextureBrush(picture))
        {
            brush.TranslateTransform(at.X, at.Y);
            graphics.FillPath(brush, inside);
        }
        using var border = new Drawing.Pen(Drawing.Color.FromArgb(110, 0x75, 0x75, 0x75));
        using var edge = Rounded(new Drawing.RectangleF(at.X + 0.5f, at.Y + 0.5f, at.Width - 1, at.Height - 1), radius);
        graphics.DrawPath(border, edge);
        graphics.SmoothingMode = Drawing.Drawing2D.SmoothingMode.Default;
        graphics.PixelOffsetMode = Drawing.Drawing2D.PixelOffsetMode.Default;

        static Drawing.Drawing2D.GraphicsPath Rounded(Drawing.RectangleF area, int corner)
        {
            var path = new Drawing.Drawing2D.GraphicsPath();
            var size = 2 * corner;
            path.AddArc(area.Left, area.Top, size, size, 180, 90);
            path.AddArc(area.Right - size, area.Top, size, size, 270, 90);
            path.AddArc(area.Right - size, area.Bottom - size, size, size, 0, 90);
            path.AddArc(area.Left, area.Bottom - size, size, size, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    internal static bool SamePixels(Drawing.Bitmap first, Drawing.Bitmap second)
    {
        if (first.Size != second.Size) return false;
        return Bytes(first).AsSpan().SequenceEqual(Bytes(second));

        static byte[] Bytes(Drawing.Bitmap picture)
        {
            var data = picture.LockBits(new Drawing.Rectangle(Drawing.Point.Empty, picture.Size), Drawing.Imaging.ImageLockMode.ReadOnly, Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                var bytes = new byte[data.Stride * data.Height];
                Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
                return bytes;
            }
            finally { picture.UnlockBits(data); }
        }
    }

    internal static Drawing.Bitmap Capture(IntPtr handle)
    {
        var (outer, frame) = Bounds(handle);
        using var whole = new Drawing.Bitmap(outer.Width, outer.Height, Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var graphics = Drawing.Graphics.FromImage(whole))
        {
            var context = graphics.GetHdc();
            try
            {
                if (!PrintWindow(handle, context, RenderFullContent))
                    throw new InvalidOperationException($"PrintWindow failed (error {Marshal.GetLastWin32Error()}).");
            }
            finally
            {
                graphics.ReleaseHdc(context);
            }
        }
        var visible = new Drawing.Rectangle(frame.Left - outer.Left, frame.Top - outer.Top, frame.Width, frame.Height);
        var picture = whole.Clone(visible, Drawing.Imaging.PixelFormat.Format32bppArgb);
        if (outer != frame) FillBorder(picture);
        return picture;
    }

    /// <summary>Windows paints a window's one-pixel border on the screen itself; PrintWindow leaves it black. It gets the colour beside it.</summary>
    private static void FillBorder(Drawing.Bitmap picture)
    {
        var (right, bottom) = (picture.Width - 1, picture.Height - 1);
        void Fill(int x, int y, int fromX, int fromY)
        {
            if (picture.GetPixel(x, y) is { R: 0, G: 0, B: 0 }) picture.SetPixel(x, y, picture.GetPixel(fromX, fromY));
        }
        for (var x = 1; x < right; x++)
        {
            Fill(x, 0, x, 1);
            Fill(x, bottom, x, bottom - 1);
        }
        for (var y = 0; y <= bottom; y++)
        {
            Fill(0, y, 1, y);
            Fill(right, y, right - 1, y);
        }
    }

    private static (Drawing.Rectangle Outer, Drawing.Rectangle Frame) Bounds(IntPtr handle)
    {
        if (!GetWindowRect(handle, out var outer)) throw new InvalidOperationException("GetWindowRect failed.");
        if (DwmGetWindowAttribute(handle, ExtendedFrameBounds, out var frame, Marshal.SizeOf<NativeRect>()) != 0)
            throw new InvalidOperationException("DwmGetWindowAttribute failed.");
        return (outer.ToRectangle(), frame.ToRectangle());
    }

    private static void MoveCursorAway() => SetCursorPos(0, 0);

    // C14: a dark picture must have a dark title bar and a light picture a light one, active or not.
    private static void RequireCaptionMatchesTheme(string name, Drawing.Bitmap main)
    {
        var dark = name.EndsWith("-dark", StringComparison.Ordinal);
        if (!dark && !name.EndsWith("-light", StringComparison.Ordinal)) return;
        double sum = 0;
        var count = 0;
        for (var y = 6; y < 24; y += 2)
            for (var x = 80; x < 580; x += 4)
            {
                var pixel = main.GetPixel(x, y);
                sum += (pixel.R + pixel.G + pixel.B) / 3.0;
                count++;
            }
        var mean = sum / count;
        if (dark != mean < 128)
            throw new InvalidOperationException($"{name}: the title bar is {(mean < 128 ? "dark" : "light")} (mean {mean:F0}), not {(dark ? "dark" : "light")}.");
    }

    // ------------------------------------------------------------------------------------------------------------
    // docs/social-preview.png: 1280 × 640, the name, one line and the dark overview.
    // ------------------------------------------------------------------------------------------------------------

    private static void SocialPreview(string overview)
    {
        const double width = 1280, height = 640;
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.UriSource = new Uri(overview);
        picture.EndInit();

        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x14, 0x18, 0x22), Color.FromRgb(0x1E, 0x2B, 0x40), 35), null,
                new Rect(0, 0, width, height));
            var culture = CultureInfo.GetCultureInfo("en-AU");
            FormattedText Text(string text, double size, FontWeight weight, Color colour, double maxWidth)
            {
                var formatted = new FormattedText(text, culture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal), size,
                    new SolidColorBrush(colour), 1.0) { MaxTextWidth = maxWidth };
                return formatted;
            }
            // The overview, scaled to 58% and shown with a soft shadow, as a window on the right; the text fills the left.
            const double scale = 0.58, left = 64;
            var shown = new Rect(width - 56 - picture.PixelWidth * scale, (height - picture.PixelHeight * scale) / 2,
                picture.PixelWidth * scale, picture.PixelHeight * scale);
            var column = shown.X - left - 40;
            var title = Text("RDPlex", 76, FontWeights.Bold, Colors.White, column);
            context.DrawText(title, new Point(left - 2, 92));
            var subtitle = Text("Remote Desktop sessions in tabs", 24, FontWeights.SemiBold, Color.FromRgb(0x9C, 0xC8, 0xFF), column);
            context.DrawText(subtitle, new Point(left, 92 + title.Height + 4));
            var pitch = Text("Saved Remote Desktop connections and their sessions in one window, every session in a tab. " +
                             "Windows signs you in; RDPlex never stores passwords.", 21, FontWeights.Normal, Color.FromRgb(0xDD, 0xE3, 0xEC), column);
            context.DrawText(pitch, new Point(left, 92 + title.Height + subtitle.Height + 30));
            var footer = Text("Free and open source · Windows 10 and 11", 17, FontWeights.Normal, Color.FromRgb(0x9A, 0xA5, 0xB5), column);
            context.DrawText(footer, new Point(left, height - 64 - footer.Height));

            for (var ring = 12; ring >= 1; ring--)
            {
                var spread = new Rect(shown.X - ring, shown.Y - ring + 6, shown.Width + 2 * ring, shown.Height + 2 * ring);
                context.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(10, 0, 0, 0)), null, spread, 8 + ring, 8 + ring);
            }
            context.PushClip(new RectangleGeometry(shown, 6, 6));
            context.DrawImage(picture, shown);
            context.Pop();
            context.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)), 1), shown, 6, 6);
        }
        var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(Path.Combine(_output, "social-preview.png")))
        {
            encoder.Save(stream);
        }
        Saved.Add("social-preview");
        Console.WriteLine("SHOT social-preview.png 1280 x 640");
    }

    internal static string RepositoryRoot()
    {
        // The High Contrast workflow builds the runner outside the checkout and starts it from there.
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "RDPlex.sln")) &&
                    File.Exists(Path.Combine(directory.FullName, "docs", "screenshots", "demo-profiles.json")))
                    return directory.FullName;
            }
        }
        throw new InvalidOperationException("The RDPlex source folder (RDPlex.sln with docs\\screenshots\\demo-profiles.json) wasn't found above the test runner or the current folder.");
    }

    // ------------------------------------------------------------------------------------------------------------
    // Stall guard: a modal window nobody expects (a Windows or Remote Desktop prompt) blocks the UI thread.
    // ------------------------------------------------------------------------------------------------------------

    private sealed record TourStep(string Text, DateTime DeadlineUtc);

    private static TourStep _step = new("starting", DateTime.MaxValue);
    private static int _stalls;
    private const int MaxStalls = 4;

    private static void Begin(string text, TimeSpan budget)
    {
        Volatile.Write(ref _step, new TourStep(text, DateTime.UtcNow + budget));
        Console.WriteLine($"STEP {text}");
    }

    /// <summary>
    /// Past the current step's deadline, prints this process's other visible windows (class, title and dialog text; never
    /// its console) and Windows' sign-in prompts, then asks those windows to close so the tour can finish; a tour that
    /// stalled fails. After <see cref="MaxStalls"/> stalls it ends with exit code 3. Nothing is captured.
    /// </summary>
    private static void StartStallGuard(IntPtr mainWindow)
    {
        var thread = new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(1000);
                var step = Volatile.Read(ref _step);
                if (DateTime.UtcNow < step.DeadlineUtc) continue;
                var console = GetConsoleWindow();
                var windows = LiveLabChecks.VisibleProcessWindows().Where(handle => handle != mainWindow && handle != console).ToList();
                Console.WriteLine($"STALL while {step.Text}. Other windows of this process: " +
                    (windows.Count == 0 ? "none" : string.Join("; ", windows.Select(DescribeWindow))) +
                    $". Sign-in windows of other processes: {LiveLabChecks.OtherProcessPrompts()}");
                Console.Out.Flush();
                if (Interlocked.Increment(ref _stalls) >= MaxStalls) Environment.Exit(3);
                foreach (var handle in windows) PostMessage(handle, CloseMessage, IntPtr.Zero, IntPtr.Zero);
                Interlocked.CompareExchange(ref _step, step with { DeadlineUtc = DateTime.UtcNow.AddSeconds(30) }, step);
            }
        }) { IsBackground = true, Name = "Screenshot stall guard" };
        thread.Start();
    }

    private static string DescribeWindow(IntPtr handle)
    {
        var texts = new List<string>();
        EnumChildWindows(handle, (child, _) =>
        {
            if (LiveLabChecks.WindowClass(child) == "Static" && WindowText(child) is { Length: > 0 } text) texts.Add(text);
            return true;
        }, IntPtr.Zero);
        return $"'{WindowText(handle)}' class {LiveLabChecks.WindowClass(handle)}" +
               (texts.Count == 0 ? "" : $" saying \"{string.Join(" ", texts)}\"");
    }

    /// <summary>A window's text without sending it WM_GETTEXT, which would wait on the UI thread the guard is reporting on.</summary>
    private static string WindowText(IntPtr handle)
    {
        var text = new System.Text.StringBuilder(512);
        InternalGetWindowText(handle, text, text.Capacity);
        return text.ToString();
    }

    private const uint CloseMessage = 0x0010; // WM_CLOSE

    private delegate bool ChildWindowProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr parent, ChildWindowProc callback, IntPtr parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int InternalGetWindowText(IntPtr window, System.Text.StringBuilder text, int capacity);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly Drawing.Rectangle ToRectangle() => Drawing.Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    private const int ExtendedFrameBounds = 9; // DWMWA_EXTENDED_FRAME_BOUNDS
    private const uint RenderFullContent = 2; // PW_RENDERFULLCONTENT

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr window, IntPtr deviceContext, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out NativeRect rect, int size);
}
