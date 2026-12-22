using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;

/// <summary>
/// S16 (A17, A9): Move to group… and nested Parent/Child groups. Synthetic profiles in temporary folders only; no
/// Remote Desktop host is contacted.
/// </summary>
internal static class GroupTreeChecks
{
    public static void RunAll(Action<string, Action> run)
    {
        run("S16 group paths: Parent/Child parts, flat names kept exactly, tree counts include children, and case or spacing variants resolve to the existing group",
            Paths);
        run("S16 group filter: group: matches a group and its children, not a sibling that shares a prefix, and flat names match as before",
            Filter);
        run("S16 move plan: one or many profiles move through the review and a recovery point, the path stays one string 1.5.3 reads as a flat name, and invalid targets are refused",
            MovePlan);
    }

    private static void Paths()
    {
        Check(GroupPath.Segments("Prod/Web").SequenceEqual(["Prod", "Web"]) && GroupPath.Segments(" Prod / Web /").SequenceEqual(["Prod", "Web"]),
            "a path splits on / and ignores blank parts and spaces around them");
        Check(GroupPath.Segments(" Legacy ").SequenceEqual([" Legacy "]) && GroupPath.Normalize(" Legacy ") == " Legacy " &&
              GroupPath.Segments("/").SequenceEqual(["/"]),
            "a flat group is one part exactly as saved, so existing groups look and match as before");
        Check(GroupPath.Depth("A/B/C") == 3 && GroupPath.Depth("A") == 1 && GroupPath.Prefix("A/B/C", 2) == "A/B" &&
              GroupPath.Prefix("A", 2) is null && GroupPath.Prefix(" A / B ", 2) == "A/B" && GroupPath.Leaf("A/B/C") == "C",
            "prefixes name each level and a shallower group has no deeper level");

        var tree = GroupPath.Tree(["Prod/Web", "Prod/Web", "Prod", "Prod/Db", "Test", "Prod/Web/Edge"]);
        Check(tree.Select(node => node.Path).SequenceEqual(["Prod", "Prod/Db", "Prod/Web", "Prod/Web/Edge", "Test"]),
            $"the tree lists parents before children in order: {string.Join(", ", tree.Select(node => node.Path))}");
        Check(tree.Select(node => node.Count).SequenceEqual([5, 1, 3, 1, 1]) && tree.Select(node => node.Depth).SequenceEqual([1, 2, 2, 3, 1]) &&
              tree.Single(node => node.Path == "Prod/Web/Edge").Name == "Edge",
            $"each count includes the group's children: {string.Join(", ", tree.Select(node => node.Count))}");
        Check(GroupPath.Tree(["Parent/Child"]).Select(node => (node.Path, node.Count)).SequenceEqual([("Parent", 1), ("Parent/Child", 1)]),
            "a parent with no connection of its own still appears, counting its children");

        string[] existing = ["Prod/Web", "Test"];
        Check(GroupPath.Canonical("prod / WEB", existing) == "Prod/Web" && GroupPath.Canonical("PROD/Api", existing) == "Prod/Api" &&
              GroupPath.Canonical("Staging/Web", existing) == "Staging/Web" && GroupPath.Canonical("test", existing) == "Test",
            "a case or spacing variant of an existing group or parent joins it instead of making a near duplicate");

        // Existing groups that differ only by case are distinct groups (the tree compares paths exactly), so an exact
        // match always wins and a variant never redirects a move to a different existing group or parent.
        string[] variants = ["Prod", "prod", "Prod/Web", "prod/Web", "prod/Db"];
        Check(GroupPath.Canonical("prod", variants) == "prod" && GroupPath.Canonical("Prod", variants) == "Prod",
            "an exact flat group is kept when another group differs only by case");
        Check(GroupPath.Canonical("prod/Web", variants) == "prod/Web" && GroupPath.Canonical("Prod/Web", variants) == "Prod/Web",
            "an exact nested path is kept when another path differs only by case");
        Check(GroupPath.Canonical("prod / WEB", variants) == "prod/Web" && GroupPath.Canonical("prod/db", variants) == "prod/Db",
            "a child variant resolves under the exactly matched parent, not under a case variant of it");
        Check(GroupPath.Canonical("Prod/db", variants) == "Prod/db",
            "a new child of an exact parent keeps its typed spelling instead of joining a child of a different parent");
        Check(GroupPath.Canonical("PROD", variants) == "Prod" && GroupPath.Canonical("PROD/WEB", variants) == "Prod/Web",
            "with no exact match, a variant joins one existing spelling deterministically");
        Check(GroupPath.TryParseTarget(" Prod // Web ", out var path, out _) && path == "Prod/Web", "a typed path is tidied");
        Check(!GroupPath.TryParseTarget("  ", out _, out var blank) && blank!.Contains("Enter a group", StringComparison.Ordinal) &&
              !GroupPath.TryParseTarget("/ /", out _, out var slashes) && slashes!.Contains("name", StringComparison.Ordinal) &&
              !GroupPath.TryParseTarget("A\nB", out _, out var lines) && lines!.Contains("line breaks", StringComparison.Ordinal),
            "blank targets, targets with only slashes and line breaks are refused with a reason");
    }

    private static void Filter()
    {
        var web = Profile("Synthetic web", "Prod/Web");
        var prod = Profile("Synthetic prod", "Prod");
        var other = Profile("Synthetic other", "Production");
        var legacy = Profile("Synthetic legacy", "Legacy");
        bool Matches(string query, ConnectionProfile profile) => ConnectionSearch.Matches(SearchQuery.Parse(query), profile);
        Check(Matches("group:Prod", web) && Matches("group:Prod", prod) && !Matches("group:Prod", other),
            "group:Prod matches Prod and Prod/Web but not Production");
        Check(Matches("group:prod/web", web) && !Matches("group:Prod/Web", prod) && Matches("group:\"Prod / Web\"", web),
            "a child path matches its own group only, ignoring case and spaces around /");
        Check(Matches("group:legacy", legacy) && !Matches("group:Leg", legacy), "flat groups still need the whole name");
        Check(GroupPath.IsWithin("Prod/Web/Edge", "Prod/Web") && !GroupPath.IsWithin("Prod/Webby", "Prod/Web") &&
              !GroupPath.IsWithin("Prod", "Prod/Web"), "a descendant is within its ancestors only");
    }

    private static void MovePlan() => WithStore((store, _) =>
    {
        var alpha = Profile("Synthetic alpha", "Alpha");
        alpha.Username = "alice";
        alpha.Tags = ["web"];
        var beta = Profile("Synthetic beta", "Prod/Web");
        var gamma = Profile("Synthetic gamma", "Gamma");
        store.Save([alpha, beta, gamma]);
        var memberNames = Members(store.FilePath);

        var one = ProfileChangePlan.MoveToGroup(store.Load(), [alpha.Id], "prod / web");
        Check(one.Kind == ProfileChangeKind.MoveToGroup && one.CanApply && one.ChangedIds.SequenceEqual([alpha.Id]) &&
              one.After[0].Group == "Prod/Web" && one.After[0].Username == "alice" && one.After[0].Tags!.SequenceEqual(["web"]),
            "moving one profile changes only its group, using the existing group's spelling");
        Check(one.Rows.Single().Reason.Contains("Alpha", StringComparison.Ordinal) && one.Rows.Single().Reason.Contains("Prod/Web", StringComparison.Ordinal),
            "the review row names the old and new group");

        var many = store.PreviewMoveToGroup(store.Load(), [alpha.Id, beta.Id, gamma.Id], "Prod/Web");
        Check(many.ChangedIds.SequenceEqual([alpha.Id, gamma.Id]) && many.Rows.Select(row => row.Action).SequenceEqual(["Change", "Keep", "Change"]),
            "moving several changes each one not already in the group");
        Check(store.GetRecoveryPoints().Count == 0, "reviewing a move writes nothing");
        var point = store.Apply(many);
        var saved = store.Load();
        Check(saved.All(profile => profile.Group == "Prod/Web") && saved[0].Username == "alice", "Apply moves the reviewed profiles");
        Check(store.ReadRecoveryPoint(point).Select(profile => profile.Group).SequenceEqual(["Alpha", "Prod/Web", "Gamma"]),
            "a recovery point holds the groups before the move");

        using (var document = JsonDocument.Parse(File.ReadAllBytes(store.FilePath)))
        {
            var groups = document.RootElement.EnumerateArray().Select(item => item.GetProperty("Group")).ToArray();
            Check(groups.All(group => group.ValueKind == JsonValueKind.String && group.GetString() == "Prod/Web"),
                "the path is saved as one Group string, which 1.5.3 reads as a flat group name");
        }
        Check(Members(store.FilePath).SetEquals(memberNames), "a move writes no new member");

        store.Apply(store.PreviewRestore(store.Load(), point));
        Check(store.Load().Select(profile => profile.Group).SequenceEqual(["Alpha", "Prod/Web", "Gamma"]), "restoring the recovery point undoes the move");

        var gone = ProfileChangePlan.MoveToGroup(store.Load(), [Guid.NewGuid()], "Prod");
        Check(!gone.CanApply && gone.Rows.Single().Action == "Skip", "moving only profiles that are gone can't be applied");
        Fails<ArgumentException>(() => ProfileChangePlan.MoveToGroup(store.Load(), [alpha.Id], " / "));
        Fails<ArgumentException>(() => ProfileChangePlan.MoveToGroup(store.Load(), [alpha.Id], "A\r\nB"));
        Fails<ArgumentException>(() => ProfileChangePlan.MoveToGroup(store.Load(), [alpha.Id], ""));

        // Groups that differ only by case stay separate: a move goes to the exact group chosen and nothing else changes.
        var upper = Profile("Synthetic upper", "Prod");
        var lower = Profile("Synthetic lower", "prod");
        var upperWeb = Profile("Synthetic upper web", "Prod/Web");
        var lowerWeb = Profile("Synthetic lower web", "prod/Web");
        var mover = Profile("Synthetic mover", "Alpha");
        var bystander = Profile("Synthetic bystander", "Gamma");
        ConnectionProfile[] cased = [upper, lower, upperWeb, lowerWeb, mover, bystander];
        store.Save(cased);
        var before = store.Load().ToDictionary(profile => profile.Id, profile => profile.Group);
        foreach (var (typed, expected) in new[] { ("prod", "prod"), ("Prod", "Prod"), ("prod/Web", "prod/Web"), ("Prod/Web", "Prod/Web"), ("prod / web", "prod/Web") })
        {
            var exact = ProfileChangePlan.MoveToGroup(store.Load(), [mover.Id], typed);
            Check(exact.CanApply && exact.TargetGroup == expected && exact.ChangedIds.SequenceEqual([mover.Id]) &&
                  exact.After.Single(profile => profile.Id == mover.Id).Group == expected &&
                  exact.After.Where(profile => profile.Id != mover.Id).All(profile => profile.Group == before[profile.Id]),
                $"moving to '{typed}' targets the existing group '{expected}', not '{exact.TargetGroup}', and changes no other connection");
        }
        // A plan that wasn't reviewed through this store is refused and writes nothing; the app applies only bound plans.
        var unreviewedBytes = File.ReadAllBytes(store.FilePath);
        var pointsBefore = store.GetRecoveryPoints().Count;
        Fails<ProfileSourceChangedException>(() => store.Apply(ProfileChangePlan.MoveToGroup(store.Load(), [mover.Id], "prod")));
        Check(File.ReadAllBytes(store.FilePath).SequenceEqual(unreviewedBytes) && store.GetRecoveryPoints().Count == pointsBefore,
            "an unbound move plan is refused before any write or recovery point");
        store.Apply(store.PreviewMoveToGroup(store.Load(), [mover.Id], "prod"));
        var afterCased = store.Load().ToDictionary(profile => profile.Id, profile => profile.Group);
        Check(afterCased[mover.Id] == "prod" && cased.Where(profile => profile.Id != mover.Id).All(profile => afterCased[profile.Id] == before[profile.Id]) &&
              GroupPath.Tree(afterCased.Values).Single(node => node.Path == "prod").Count == 3 &&
              GroupPath.Tree(afterCased.Values).Single(node => node.Path == "Prod").Count == 2,
            "the saved move joins the exact group, and the case-variant group keeps its own connections and count");
    });

    /// <summary>The nested list, its counts and Move to group… through the real window, dialogs and store.</summary>
    public static void Desktop() => WithStore((store, directory) =>
    {
        var web1 = Profile("Synthetic web 1", "Prod/Web");
        var web2 = Profile("Synthetic web 2", "Prod/Web");
        var prod = Profile("Synthetic prod", "Prod");
        var db = Profile("Synthetic db", "Prod/Db");
        var test = Profile("Synthetic test", "Test");
        store.Save([web1, web2, prod, db, test]);
        var settings = new AppSettingsStore(Path.Combine(directory, "settings.json"));
        settings.Save(new AppSettings { CollapsedGroups = ["Prod/Db"] });
        var owner = new MainWindow(store, settings) { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            owner.Show();
            owner.ShowConnections(home: false);
            Idle(owner);
            var list = Find<ListBox>(owner, "ConnectionsList");
            var registry = Registry(owner);

            // The tree: top-level groups, then each group's own connections ahead of its child groups.
            var top = list.Items.Groups!.Cast<CollectionViewGroup>().ToArray();
            Check(top.Select(group => group.Name).SequenceEqual(["Prod", "Test"]) && top[0].ItemCount == 4 && top[1].ItemCount == 1,
                $"top level is Prod (4, with children) and Test (1): {string.Join(", ", top.Select(group => $"{group.Name} {group.ItemCount}"))}");
            var children = top[0].Items.Cast<CollectionViewGroup>().ToArray();
            Check(children.Select(group => group.Name as string).SequenceEqual([null, "Prod/Db", "Prod/Web"]) &&
                  children.Select(group => group.ItemCount).SequenceEqual([1, 1, 2]),
                "Prod's own connection comes first, then Prod/Db (1) and Prod/Web (2)");

            var headers = Descendants<Expander>(list).ToArray();
            Expander Header(string path) => headers.Single(expander => expander.DataContext is CollectionViewGroup group && Equals(group.Name, path));
            Check(Descendants<TextBlock>(Header("Prod/Web")).Any(text => text.Text == "Web") &&
                  AutomationProperties.GetName(Header("Prod/Web")) == "Web group, 2 connections",
                $"a child header shows its own name and a named count: '{AutomationProperties.GetName(Header("Prod/Web"))}'");
            Check(AutomationProperties.GetName(Header("Prod")) == "Prod group, 4 connections", "a parent's count includes its children");
            Check(headers.All(expander => expander.DataContext is CollectionViewGroup { Name: string }),
                "a group's own connections have no extra header");
            Check(!Header("Prod/Db").IsExpanded && Header("Prod").IsExpanded, "collapsed state is kept per path");

            // group: in the search box narrows to the group and its children.
            var search = Find<System.Windows.Controls.TextBox>(owner, "SearchBox");
            search.Text = "group:Prod/Web";
            Idle(owner);
            Check(list.Items.Count == 2, $"group:Prod/Web shows its 2 connections, not {list.Items.Count}");
            search.Text = "group:Prod";
            Idle(owner);
            Check(list.Items.Count == 4, $"group:Prod shows Prod and its children, not {list.Items.Count}");
            search.Text = "";
            Idle(owner);

            // Move to group… for one selected connection; Cancel in the picker or the review writes nothing.
            var move = registry.Get("connection.move");
            Check(move.MultiSelection == MultiSelectionBehaviour.AllSelected && !move.CanExecute(), "Move to group… needs a selection");
            Select(owner, list, [test]);
            Check(move.CanExecute() && Find<MenuItem>(owner, "MoveMenuItem").IsEnabled, "Move to group… works for one connection");
            var original = File.ReadAllBytes(store.FilePath);
            Drive(owner, move.Execute, window =>
            {
                var dialog = Expect<MoveToGroupDialog>(window);
                Check(Find<TextBlock>(dialog, "SelectionSummary").Text.Contains("“Synthetic test”", StringComparison.Ordinal) &&
                      dialog.GroupBox.Items.Count == 4, "the picker names the connection and lists every group and parent once");
                Click(dialog, "CancelButton");
            });
            Check(File.ReadAllBytes(store.FilePath).SequenceEqual(original) && store.GetRecoveryPoints().Count == 0, "Cancel in the picker writes nothing");
            Drive(owner, move.Execute, window =>
            {
                var dialog = Expect<MoveToGroupDialog>(window);
                dialog.GroupBox.Text = "  ";
                Click(dialog, "MoveButton");
                // The automation peer queues the click on the dispatcher; let it run before reading the outcome.
                Idle(dialog);
                Check(dialog.IsVisible && dialog.DialogResult is null && dialog.Group is null &&
                      Find<TextBlock>(dialog, "MoveProblem").Text.Length > 0, "a blank group is refused in the picker");
                dialog.GroupBox.Text = "prod/web";
                Click(dialog, "MoveButton");
            }, window =>
            {
                var review = Expect<ProfileReviewDialog>(window);
                Check(review.Plan is { Kind: ProfileChangeKind.MoveToGroup, CanApply: true } && review.Title == "Review moving connections to a group" &&
                      (string)Find<Button>(review, "ApplyButton").Content == "_Move connections", "the move opens its own review");
                Click(review, "CancelButton");
            });
            Check(File.ReadAllBytes(store.FilePath).SequenceEqual(original) && store.GetRecoveryPoints().Count == 0, "Cancel in the review writes nothing");

            // Several connections move together into a new child group; the existing parent's spelling is kept.
            Select(owner, list, [test, prod]);
            Drive(owner, move.Execute, window =>
            {
                var dialog = Expect<MoveToGroupDialog>(window);
                Check(Find<TextBlock>(dialog, "SelectionSummary").Text.StartsWith("2 connections selected.", StringComparison.Ordinal),
                    "the picker names the selection size");
                dialog.GroupBox.Text = "PROD / Api";
                Click(dialog, "MoveButton");
            }, window => Click(Expect<ProfileReviewDialog>(window), "ApplyButton"));
            var saved = new ProfileStore(store.FilePath).Load().ToDictionary(profile => profile.Id);
            Check(saved[test.Id].Group == "Prod/Api" && saved[prod.Id].Group == "Prod/Api" && saved[web1.Id].Group == "Prod/Web",
                "both selected connections moved to Prod/Api and nothing else changed");
            Check(store.GetRecoveryPoints().Count == 1, "the move saved one recovery point first");
            top = list.Items.Groups!.Cast<CollectionViewGroup>().ToArray();
            Check(top.Select(group => group.Name).SequenceEqual(["Prod"]) && top[0].ItemCount == 5 &&
                  top[0].Items.Cast<CollectionViewGroup>().Select(group => group.Name as string).Order(StringComparer.Ordinal)
                      .SequenceEqual(["Prod/Api", "Prod/Db", "Prod/Web"]),
                "the tree shows the new child group and Prod counts all five");
            Check(list.SelectedItems.Count == 2 && Find<TextBlock>(owner, "StatusText").Text.StartsWith("Moved 2 connection(s) to “Prod/Api”.", StringComparison.Ordinal),
                $"the moved connections stay selected and the status names the group: '{Find<TextBlock>(owner, "StatusText").Text}'");
        }
        finally
        {
            owner.Close();
        }
    });

    private static HashSet<string> Members(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        return document.RootElement.EnumerateArray().SelectMany(item => item.EnumerateObject().Select(member => member.Name)).ToHashSet();
    }

    private static ConnectionProfile Profile(string name, string group) =>
        new() { Name = name, Host = $"{name.ToLowerInvariant().Replace(' ', '-')}.example.invalid", Group = group };

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Select(MainWindow owner, ListBox list, IEnumerable<ConnectionProfile> profiles)
    {
        list.SelectedItems.Clear();
        var ids = profiles.Select(profile => profile.Id).ToHashSet();
        foreach (var profile in owner.Profiles.Where(profile => ids.Contains(profile.Id))) list.SelectedItems.Add(profile);
        Idle(owner);
    }

    /// <summary>Opens a modal flow and runs one step on each dialog it shows, in order.</summary>
    internal static void Drive(MainWindow owner, Action open, params Action<Window>[] steps)
    {
        var index = 0;
        var attempts = 0;
        var done = false;
        Window? last = null;
        ExceptionDispatchInfo? failure = null;
        void Next() => owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, Step);
        void Step()
        {
            if (done || failure is not null || index >= steps.Length) return;
            var modal = Application.Current.Windows.OfType<Window>().LastOrDefault(window => window.Owner == owner && window.IsVisible);
            if (modal is null || ReferenceEquals(modal, last))
            {
                if (++attempts < 500) Next();
                return;
            }
            last = modal;
            attempts = 0;
            try
            {
                steps[index++](modal);
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
                modal.Close();
                return;
            }
            if (index < steps.Length) Next();
        }
        Next();
        try
        {
            open();
            Idle(owner);
        }
        finally
        {
            done = true;
        }
        failure?.Throw();
        Check(index == steps.Length, $"the flow showed {index} of {steps.Length} expected dialogs");
    }

    internal static T Expect<T>(Window window) where T : Window =>
        window as T ?? throw new InvalidOperationException($"Expected {typeof(T).Name}, found {window.GetType().Name} '{window.Title}'.");

    internal static void Click(Window window, string name) =>
        ((IInvokeProvider)new ButtonAutomationPeer(Find<Button>(window, name))).Invoke();

    private static T Find<T>(FrameworkElement scope, string name) where T : class =>
        scope.FindName(name) as T ?? throw new InvalidOperationException($"{name} is missing or isn't a {typeof(T).Name}.");

    private static CommandRegistry Registry(MainWindow owner) =>
        (CommandRegistry)typeof(MainWindow).GetField("_commands", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    private static void Idle(FrameworkElement element) =>
        element.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, element.UpdateLayout);

    private static void WithStore(Action<ProfileStore, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("rdcm-s16-");
        try
        {
            var store = new ProfileStore(Path.Combine(directory.FullName, "connections.json"));
            store.Load();
            check(store, directory.FullName);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void Check(bool condition, string scenario)
    {
        if (!condition) throw new InvalidOperationException($"S16 check failed: {scenario}");
    }

    private static void Fails<TException>(Action action) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }
}
