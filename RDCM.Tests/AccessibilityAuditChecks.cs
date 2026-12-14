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
            foreach (var (name, create) in DialogTemplateChecks.Dialogs(folder.FullName))
            {
                var window = create();
                window.ShowActivated = false;
                window.ShowInTaskbar = false;
                try
                {
                    window.Show();
                    Idle(window);
                    problems.AddRange(Audit(window).Select(problem => $"{name}: {problem}"));
                }
                finally
                {
                    window.Close();
                }
            }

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
