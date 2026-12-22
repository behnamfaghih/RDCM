using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;

/// <summary>
/// S14 (C4): an offline accessibility audit of every dialog, the main window and Go to…, through WPF's own UI Automation
/// peers. It finds unnamed focusable controls, names that are CLR type names, and buttons left out of the Tab order.
/// It doesn't replace the manual Narrator, keyboard-only and High Contrast passes recorded in ACCESSIBILITY.md.
/// Synthetic data in temporary folders only; no Remote Desktop control or host is involved.
/// </summary>
internal static class AccessibilityAuditChecks
{
    // Buttons kept out of the Tab order on purpose, each with the keyboard route that replaces it.
    private static readonly Dictionary<string, string> TabOrderExceptions = new(StringComparer.Ordinal)
    {
        ["SearchClearButton"] = "Esc in the connection search box clears the search"
    };

    // A record's default ToString: "TypeName { Member = value, … }".
    private static readonly Regex RecordText = new(@"^[A-Za-z_]\w* \{ \w+ = ", RegexOptions.CultureInvariant);

    /// <summary>The audit itself: it reports each kind of defect on a synthetic window and nothing on a clean one.</summary>
    public static void Auditor()
    {
        Check(LooksLikeTypeName("RDCM.ConnectionProfile") && LooksLikeTypeName("System.Object") &&
              LooksLikeTypeName("SyntheticRow { Label = Synthetic }"),
            "type names and record text are recognised");
        Check(!LooksLikeTypeName("Synthetic web") && !LooksLikeTypeName("System") && !LooksLikeTypeName("Settings…") &&
              !LooksLikeTypeName("Appearance: System"),
            "ordinary names aren't mistaken for type names");
        // A security detail row is announced by its heading, never as record text.
        var syntheticRow = new SecurityDetailRow("Synthetic row", "Synthetic description");
        Check(syntheticRow.ToString() == "Synthetic row" && !LooksLikeTypeName(syntheticRow.ToString()),
            $"a security detail row's text is its name: {syntheticRow}");

        var unnamed = new Button { Name = "UnnamedButton" };
        var skipped = new Button { Name = "SkippedButton", Content = "Skipped", IsTabStop = false };
        var excepted = new Button { Name = "SearchClearButton", Content = "Clear", IsTabStop = false };
        var leaked = new Button { Name = "LeakedButton" };
        AutomationProperties.SetName(leaked, "RDCM.ConnectionProfile");
        var faulty = Host(new StackPanel { Children = { unnamed, skipped, excepted, leaked } });
        try
        {
            var problems = Audit(faulty);
            Check(problems.Any(problem => problem.Contains("UnnamedButton") && problem.Contains("no name")),
                $"an unnamed focusable button is reported: {string.Join("; ", problems)}");
            Check(problems.Any(problem => problem.Contains("SkippedButton") && problem.Contains("Tab order")),
                $"a button left out of the Tab order is reported: {string.Join("; ", problems)}");
            Check(problems.Any(problem => problem.Contains("LeakedButton") && problem.Contains("type name")),
                $"a type name used as a name is reported: {string.Join("; ", problems)}");
            Check(!problems.Any(problem => problem.Contains("SearchClearButton")),
                $"a recorded Tab order exception isn't reported: {string.Join("; ", problems)}");
            Check(problems.Length == 3, $"nothing else is reported: {string.Join("; ", problems)}");
        }
        finally
        {
            faulty.Close();
        }

        var clean = Host(new StackPanel { Children = { new Button { Content = "Synthetic action" }, new CheckBox { Content = "Synthetic option" } } });
        try
        {
            var problems = Audit(clean);
            Check(problems.Length == 0, $"a clean window has no problems: {string.Join("; ", problems)}");
        }
        finally
        {
            clean.Close();
        }
    }

    /// <summary>Every dialog, the main window with a synthetic profile, and the Go to… palette.</summary>
    public static void Windows()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-s14-");
        MainWindow? owner = null;
        var problems = new List<string>();
        try
        {
            problems.AddRange(AuditDialogs(folder.FullName, null));

            var store = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
            store.Save([new ConnectionProfile { Name = "Synthetic audit", Host = "synthetic-audit.example.invalid", Group = "Synthetic" }]);
            owner = new MainWindow(store, new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")))
                { ShowActivated = false, ShowInTaskbar = false };
            owner.Show();
            Idle(owner);
            Check(owner.Profiles.Count == 1, "the synthetic main window loads one profile");
            problems.AddRange(Audit(owner).Select(problem => $"Main window: {problem}"));

            typeof(MainWindow).GetMethod("ShowCommandPalette", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(owner, ["", false]);
            var palette = owner.OwnedWindows.OfType<CommandPalette>().Single();
            Idle(palette);
            problems.AddRange(Audit(palette).Select(problem => $"Go to…: {problem}"));
            palette.Close();
        }
        finally
        {
            owner?.Close();
            folder.Delete(recursive: true);
        }
        Check(problems.Count == 0, $"accessibility audit found {problems.Count} problem(s): {string.Join("; ", problems)}");
    }

    /// <summary>
    /// The same audit of every dialog with RDCM's real High Contrast palette applied as application brushes. It doesn't
    /// switch the Windows contrast setting, so it doesn't replace the manual High Contrast pass in ACCESSIBILITY.md.
    /// The main window and Go to… are left out: MainWindow's constructor reapplies the palette for the current Windows setting.
    /// Every application resource the palette touches is restored afterwards, including keys that weren't there before.
    /// </summary>
    public static void HighContrastDialogs()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-s14-contrast-");
        var problems = new List<string>();
        try
        {
            WithHighContrastColours(() => problems.AddRange(AuditDialogs(folder.FullName, (name, window) =>
            {
                // The palette must still be the one in effect while the dialog is shown, or this audit proves nothing.
                var changed = HighContrastColours().Where(pair => (Application.Current.Resources[pair.Key] as SolidColorBrush)?.Color != pair.Value)
                    .Select(pair => pair.Key).ToArray();
                return changed.Length == 0 ? [] : [$"the High Contrast palette was replaced while shown ({string.Join(", ", changed)})"];
            })));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
        Check(problems.Count == 0, $"High Contrast accessibility audit found {problems.Count} problem(s): {string.Join("; ", problems)}");
    }

    private static IReadOnlyDictionary<string, System.Windows.Media.Color> HighContrastColours() =>
        (IReadOnlyDictionary<string, System.Windows.Media.Color>)typeof(ThemeManager)
            .GetMethod("HighContrastPalette", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null)!;

    /// <summary>Runs a check with RDPlex's High Contrast palette in the application's resources, and puts the colours back.</summary>
    internal static void WithHighContrastColours(Action action)
    {
        var contrast = HighContrastColours();
        Check(contrast.Count > 0, "the High Contrast palette has colours");
        var resources = Application.Current.Resources;
        var prior = contrast.Keys.ToDictionary(key => key, key => resources.Contains(key) ? (true, resources[key]) : (false, (object?)null));
        try
        {
            foreach (var (key, colour) in contrast) resources[key] = new SolidColorBrush(colour);
            action();
        }
        finally
        {
            foreach (var (key, (existed, value)) in prior)
            {
                if (existed) resources[key] = value!;
                else resources.Remove(key);
            }
        }
        Check(prior.All(pair => pair.Value.Item1
                ? ReferenceEquals(resources[pair.Key], pair.Value.Item2)
                : !resources.Contains(pair.Key)),
            "the application resources are restored after the High Contrast audit");
    }

    /// <summary>
    /// Hosted genuine High Contrast only (Program.cs --high-contrast-dialogs, run by Test-RdcmHighContrast.ps1 while Windows
    /// High Contrast is on), first in each phase's fresh process. Unlike <see cref="HighContrastDialogs"/>, nothing is
    /// substituted: Windows must report the script's colours, and ThemeManager builds its palette from them.
    /// </summary>
    public static void RequireLiveHighContrast(string expectedColours)
    {
        var expected = expectedColours.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(pair => pair.Split('=', 2))
            .ToDictionary(pair => pair[0], pair => pair[1], StringComparer.Ordinal);
        static string Hex(System.Windows.Media.Color colour) => $"{colour.R:X2}{colour.G:X2}{colour.B:X2}";
        var (window, text) = (Hex(System.Windows.SystemColors.WindowColor), Hex(System.Windows.SystemColors.WindowTextColor));
        Check(SystemParameters.HighContrast && expected.GetValueOrDefault("Window") == window && expected.GetValueOrDefault("WindowText") == text,
            $"Windows High Contrast is on in this process with the runner's scheme: HighContrast={SystemParameters.HighContrast}, Window {window}, WindowText {text}; expected {expectedColours}");
        ThemeManager.Apply("System");
        _livePalette = ThemeManager.GetPalette("HighContrast");
        RequireLivePalette("after it was applied");
    }

    /// <summary>The application resources are still the High Contrast palette captured from the live Windows colours.</summary>
    public static void RequireLivePalette(string when)
    {
        var stale = StaleLivePalette();
        Check(stale.Length == 0, $"the live High Contrast palette is in effect {when}; differing: {string.Join(", ", stale)}");
    }

    private static IReadOnlyDictionary<string, System.Windows.Media.Color>? _livePalette;

    private static string[] StaleLivePalette() => (_livePalette ?? throw new InvalidOperationException("The live High Contrast gate has not run."))
        .Where(pair => (Application.Current.Resources[pair.Key] as SolidColorBrush)?.Color != pair.Value)
        .Select(pair => pair.Key).ToArray();

    /// <summary>
    /// The audit phase: every dialog passes the same UI Automation audit with the live palette in effect while it is shown.
    /// It reads WPF's peers in this process. It is not a Narrator pass and says nothing about what is spoken.
    /// </summary>
    public static void LiveHighContrastDialogs()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-s14-live-contrast-");
        try
        {
            var problems = AuditDialogs(folder.FullName, (_, _) => StaleLivePalette() is { Length: > 0 } stale
                ? [$"the live High Contrast palette was not in effect while shown ({string.Join(", ", stale)})"]
                : []);
            Check(problems.Count == 0, $"live High Contrast accessibility audit found {problems.Count} problem(s): {string.Join("; ", problems)}");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Hosted High Contrast only (L4): with RDCM_HC_SCREENSHOTS set, saves the window as rendered by WPF (no other window can
    /// appear in it) for the screenshot review. Does nothing otherwise, so the ordinary suite writes no files.
    /// </summary>
    internal static void SaveScreenshot(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("RDCM_HC_SCREENSHOTS") is not { Length: > 0 } folder) return;
        Directory.CreateDirectory(folder);
        window.UpdateLayout();
        var root = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        var dpi = VisualTreeHelper.GetDpi(window);
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        var file = string.Concat(name.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-')) + ".png";
        using var stream = File.Create(Path.Combine(folder, file));
        encoder.Save(stream);
    }

    /// <summary>Shows and audits every dialog in turn; <paramref name="extra"/> adds checks while each one is shown.</summary>
    private static List<string> AuditDialogs(string folder, Func<string, Window, string[]>? extra)
    {
        var problems = new List<string>();
        foreach (var (name, create) in DialogTemplateChecks.Dialogs(folder))
        {
            HcProgress.Mark($"audit {name}: create");
            var window = create();
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            try
            {
                HcProgress.Mark($"audit {name}: show");
                window.Show();
                HcProgress.Mark($"audit {name}: idle");
                Idle(window);
                SaveScreenshot(window, $"dialog-{name}");
                HcProgress.Mark($"audit {name}: UI Automation peers");
                problems.AddRange(Audit(window).Select(problem => $"{name}: {problem}"));
                HcProgress.Mark($"audit {name}: palette");
                if (extra is not null) problems.AddRange(extra(name, window).Select(problem => $"{name}: {problem}"));
            }
            finally
            {
                HcProgress.Mark($"audit {name}: close");
                window.Close();
                HcProgress.Mark($"audit {name}: closed");
            }
        }
        return problems;
    }

    /// <summary>The audit's findings for one shown window; empty when it passes.</summary>
    internal static string[] Audit(Window window)
    {
        var problems = new List<string>();
        var root = UIElementAutomationPeer.CreatePeerForElement(window);
        foreach (var peer in Descendants(root).Prepend(root))
        {
            if (TryBool(peer.IsControlElement) != true) continue;
            var name = TryText(peer.GetName) ?? "";
            if (LooksLikeTypeName(name)) problems.Add($"{Describe(peer)} is named '{name}', a type name");
            if (string.IsNullOrWhiteSpace(name) && TryBool(peer.IsKeyboardFocusable) == true &&
                TryBool(peer.IsEnabled) == true && TryBool(peer.IsOffscreen) == false)
            {
                problems.Add($"{Describe(peer)} is keyboard focusable with no name");
            }
        }

        // Buttons placed by RDCM itself (not parts of a control or item template) are reached with Tab.
        foreach (var button in VisualDescendants(window).OfType<ButtonBase>()
                     .Where(button => button.IsVisible && button.IsEnabled && button.TemplatedParent is null))
        {
            if (button.Focusable && System.Windows.Input.KeyboardNavigation.GetIsTabStop(button)) continue;
            if (TabOrderExceptions.ContainsKey(button.Name)) continue;
            problems.Add($"{button.GetType().Name} '{button.Name}' ({button.Content}) is outside the Tab order");
        }

        // What people see is what they say to reach it: a control's name includes its visible label.
        var labels = VisualDescendants(window).OfType<System.Windows.Controls.Label>().Where(label => label.Target is not null).Select(label => (Text: label.Content as string, Target: (UIElement?)label.Target))
            .Concat(VisualDescendants(window).OfType<SettingRow>().Select(row => (Text: row.Title, Target: row.Content as UIElement)));
        foreach (var (text, target) in labels)
        {
            if (text is null || target is null || AutomationProperties.GetName(target) is not { Length: > 0 } name) continue;
            // A page of the template editor says "Template" first, so its fields differ from the connection editor's.
            var label = text.Replace("_", "", StringComparison.Ordinal);
            if (!name.Contains(label, StringComparison.OrdinalIgnoreCase)) problems.Add($"the control labelled '{label}' is named '{name}'");
        }
        return problems.ToArray();
    }

    internal static bool LooksLikeTypeName(string name) =>
        name.StartsWith("RDCM.", StringComparison.Ordinal) || name.StartsWith("System.", StringComparison.Ordinal) ||
        name.StartsWith("MS.", StringComparison.Ordinal) || RecordText.IsMatch(name);

    private static IEnumerable<AutomationPeer> Descendants(AutomationPeer peer)
    {
        foreach (var child in Children(peer))
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static List<AutomationPeer> Children(AutomationPeer peer)
    {
        try
        {
            return peer.GetChildren() ?? [];
        }
        catch (ElementNotAvailableException)
        {
            // A virtualized item without a container has no live children.
            return [];
        }
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in VisualDescendants(child)) yield return descendant;
        }
    }

    private static string Describe(AutomationPeer peer)
    {
        var owner = (peer as UIElementAutomationPeer)?.Owner as FrameworkElement;
        var id = TryText(peer.GetAutomationId);
        return $"{TryText(peer.GetClassName) ?? peer.GetType().Name} '{(string.IsNullOrEmpty(id) ? owner?.Name : id)}'";
    }

    private static bool? TryBool(Func<bool> read)
    {
        try
        {
            return read();
        }
        catch (ElementNotAvailableException)
        {
            return null;
        }
    }

    private static string? TryText(Func<string> read)
    {
        try
        {
            return read();
        }
        catch (ElementNotAvailableException)
        {
            return null;
        }
    }

    private static Window Host(UIElement content)
    {
        var window = new Window
        {
            Title = "Synthetic audit", Content = content, Width = 320, Height = 240,
            ShowActivated = false, ShowInTaskbar = false
        };
        window.Show();
        Idle(window);
        return window;
    }

    private static void Idle(FrameworkElement window) =>
        window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);

    private static void Check(bool okay, string scenario)
    {
        if (!okay) throw new InvalidOperationException(scenario);
    }
}

/// <summary>
/// Stage markers for the hosted --high-contrast-dialogs run; silent in the normal suite. A pool-thread timer reports a
/// stage that hasn't moved for 15 s without touching WPF objects: it posts to the dispatcher at several priorities and
/// lists which ran. None: the UI thread is blocked inside the stage. Not ApplicationIdle: idle starvation.
/// All: the thread is pumping a nested loop, so look for a modal in the window list.
/// </summary>
internal static class HcProgress
{
    private static readonly DispatcherPriority[] Probes =
        [DispatcherPriority.Send, DispatcherPriority.Normal, DispatcherPriority.Background, DispatcherPriority.ContextIdle, DispatcherPriority.ApplicationIdle];
    private static volatile string _stage = "not started";
    private static long _since;
    private static Dispatcher? _dispatcher;

    private static System.Threading.Timer? StallTimer { get; set; }

    public static void Start(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        Interlocked.Exchange(ref _since, Environment.TickCount64);
        StallTimer = new System.Threading.Timer(_ => Report(), null, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(20));
    }

    public static void Mark(string stage)
    {
        if (_dispatcher is null) return;
        _stage = stage;
        Interlocked.Exchange(ref _since, Environment.TickCount64);
        Console.WriteLine($"PROGRESS {DateTime.UtcNow:HH:mm:ss.fff} {stage}");
    }

    private static void Report()
    {
        var stuck = (Environment.TickCount64 - Interlocked.Read(ref _since)) / 1000;
        if (stuck < 15 || _dispatcher is not { } dispatcher) return;
        var ran = new System.Collections.Concurrent.ConcurrentQueue<DispatcherPriority>();
        var windows = "(no answer at Send)";
        var input = "(no answer at Send)";
        var layouts = 0;
        EventHandler counter = (_, _) => Interlocked.Increment(ref layouts);
        foreach (var priority in Probes) dispatcher.BeginInvoke(priority, () => ran.Enqueue(priority));
        dispatcher.BeginInvoke(DispatcherPriority.Send, () =>
        {
            // On the UI thread: the input types its queue holds (WPF defers Background and lower while input is pending),
            // and a layout pass counter for the next 3 s (a layout loop keeps Render-priority work queued instead).
            input = $"0x{GetQueueStatus(QsInput) >> 16:X}";
            var open = Application.Current.Windows.Cast<Window>().ToArray();
            foreach (var window in open) window.LayoutUpdated += counter;
            windows = string.Join(" | ", open.Select(window =>
                $"{window.GetType().Name} '{window.Title}' visible={window.IsVisible} owner={window.Owner?.GetType().Name ?? "none"}"));
        });
        Thread.Sleep(3000);
        dispatcher.BeginInvoke(DispatcherPriority.Send, () =>
        {
            foreach (var window in Application.Current.Windows.Cast<Window>()) window.LayoutUpdated -= counter;
        });
        Console.WriteLine($"STALL {stuck}s at '{_stage}': dispatcher ran [{string.Join(", ", ran)}] of [{string.Join(", ", Probes)}]; " +
            $"input queued {input}; layout passes in 3 s, per open window {Volatile.Read(ref layouts)}; " +
            $"UIA clients listening={System.Windows.Automation.Provider.AutomationInteropProvider.ClientsAreListening}; windows: {windows}");
    }

    private const uint QsInput = 0x1C07; // QS_KEY | QS_MOUSE | QS_RAWINPUT | QS_TOUCH | QS_POINTER

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetQueueStatus(uint flags);
}
