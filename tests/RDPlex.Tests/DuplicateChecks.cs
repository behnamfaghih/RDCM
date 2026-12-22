using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using RDCM;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Label = System.Windows.Controls.Label;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;

/// <summary>TD-02 / S3 (A2): duplicate identity, comparison and choices. Every host is fictional.</summary>
internal static class DuplicateChecks
{
    public static void RunAll(Action<string, Action> run)
    {
        run("duplicates: one identity for import and editor: trimmed, lower-cased hosts without a trailing dot, canonical IPv6, case-insensitive usernames; UPN and DOMAIN\\user differ",
            Identity);
        run("duplicates: an exact .rdp duplicate defaults to Skip — already saved as …; Add as copy makes a unique name; saved profiles are never changed",
            ExactRdp);
        run("duplicates: similar .rdp rows default to Add, repeats within one import are exact duplicates, and the comparison lists each differing allowlisted field",
            SimilarAndBatch);
        run("duplicates: a JSON name-only collision with a different configuration offers Add as copy; the same name and configuration, and identifier matches, are skipped",
            JsonNameCollision);
        run("duplicates: chosen plans keep the reviewed revision, refuse stale data and choices a row doesn't offer, and apply after a recovery point",
            ChoicesKeepSafeguards);
        run("duplicates: comparisons of long values show where they differ, beyond character 80, in the row and its Narrator name",
            LongValuesStayDistinct);
        run("duplicates: an explicit Skip survives other rows' choices in JSON and .rdp reviews, and the applied inventory has only what was chosen",
            ExplicitSkipSurvives);
    }

    private static void LongValuesStayDistinct()
    {
        var prefix = $"{new string('a', 60)}.{new string('b', 40)}.";
        var saved = new ConnectionProfile { Name = "Long", Host = $"{prefix}one.example.test" };
        var incoming = new ConnectionProfile { Name = "Long", Host = $"{prefix}two.example.test" };
        var b19 = new string('b', 19);
        var expected = $"Computer: saved “…{b19}.one.example.test”, imported “…{b19}.two.example.test” — first difference at character 103";
        Check(ProfileIdentity.Differences(saved, incoming).SequenceEqual([expected]),
            $"Unexpected long comparison: {string.Join(" | ", ProfileIdentity.Differences(saved, incoming))}");
        var row = ProfileChangePlan.Import([saved], [incoming]).Rows.Single();
        Check(row.Comparison.SequenceEqual([expected]) && row.AccessibleName.Contains(expected),
            "The review row and its Narrator name show the excerpt where the computers differ.");

        var name = new string('x', 100);
        var x20 = new string('x', 20);
        var prefixOnly = ProfileIdentity.Differences(new ConnectionProfile { Name = name, Host = "h.example.test" },
            new ConnectionProfile { Name = $"{name} 2", Host = "h.example.test" });
        Check(prefixOnly.SequenceEqual([$"Name: saved “…{x20}”, imported “…{x20} 2” — first difference at character 101"]),
            $"A value that extends another long value should show its extra text: {string.Join(" | ", prefixOnly)}");
        var early = ProfileIdentity.Differences(new ConnectionProfile { Name = $"A{name}", Host = "h.example.test" },
            new ConnectionProfile { Name = $"B{name}", Host = "h.example.test" }).Single();
        Check(early == $"Name: saved “A{name[..78]}…”, imported “B{name[..78]}…”",
            $"An early difference keeps the existing truncated value: {early}");
    }

    private static void ExplicitSkipSurvives()
    {
        // Adding "Web" as a copy names it "Web (copy)", which then collides with the later incoming "Web (copy)".
        var saved = new ConnectionProfile { Name = "Web", Host = "web.example.test" };
        var differs = new ConnectionProfile { Name = "Web", Host = "other.example.test" };
        var later = new ConnectionProfile { Name = "Web (copy)", Host = "third.example.test" };
        var db = new ConnectionProfile { Name = "Db", Host = "db.example.test" };
        var plan = ProfileChangePlan.Import([saved], [differs, later, db]);
        Check(plan.Rows[1] is { Action: "Add", HasChoices: false }, "The later row starts without a conflict.");
        var copied = plan.WithChoice(0, ImportChoice.AddAsCopy);
        Check(copied.Rows[1] is { Action: "Skip", Choice: ImportChoice.Skip } && copied.Rows[1].Reason.Contains("in this import"),
            "Adding the first row as a copy makes the later row a name collision.");
        var back = copied.WithChoice(1, ImportChoice.Skip).WithChoice(0, ImportChoice.Skip);
        Check(back.Rows[1] is { Action: "Skip", Choice: ImportChoice.Skip } &&
              back.Rows[1].Options.Select(option => option.Choice).SequenceEqual([ImportChoice.Add, ImportChoice.Skip]) &&
              back.Rows[1].Reason.StartsWith("Skipped as you chose.", StringComparison.Ordinal) &&
              back.Rows[1].AccessibleName.Contains("Skipped as you chose."),
            $"An explicit Skip must survive the first row returning to Skip: {back.Rows[1].Action}: {back.Rows[1].Reason}");
        Check(back.After.Select(profile => profile.Name).SequenceEqual(["Web", "Db"]) &&
              back.Summary.StartsWith("1 to add · 2 to skip", StringComparison.Ordinal),
            $"Only the unconflicted row is added: {string.Join(", ", back.After.Select(profile => profile.Name))} | {back.Summary}");
        Check(plan.WithChoice(0, ImportChoice.Skip).Rows[1] is { Action: "Add", HasChoices: false },
            "A row the reviewer never chose for keeps its default.");
        var undone = back.WithChoice(1, ImportChoice.Add);
        Check(undone.Rows[1] is { Action: "Add" } && undone.After.Select(profile => profile.Name).SequenceEqual(["Web", "Web (copy)", "Db"]),
            "The kept Skip can be changed back to Add.");

        // .rdp: skipping the original of an explicitly skipped repeat turns the repeat into a similar row; it stays skipped.
        var app = new ConnectionProfile { Name = "App", Host = "app.example.test", Username = "admin" };
        var rdp = ProfileChangePlan.ImportRdp([app],
        [
            Rdp("app-ops.rdp", "full address:s:app.example.test\r\nusername:s:ops\r\n"),
            Rdp("app-again.rdp", "full address:s:app.example.test\r\nusername:s:ops\r\n")
        ]);
        Check(rdp.Rows[1] is { Action: "Skip", Choice: ImportChoice.Skip } && rdp.WithChoice(0, ImportChoice.Skip).Rows[1].Action == "Add",
            "Without an explicit choice the repeat follows its new default.");
        var rdpBack = rdp.WithChoice(1, ImportChoice.Skip).WithChoice(0, ImportChoice.Skip);
        Check(rdpBack.Rows[1] is { Action: "Skip", Choice: ImportChoice.Skip } && rdpBack.After.Single().Id == app.Id,
            $"An explicit .rdp Skip must survive: {string.Join(" | ", rdpBack.Rows.Select(item => $"{item.Action}: {item.Reason}"))}");

        var directory = Directory.CreateTempSubdirectory("rdcm-duplicates-kept-");
        try
        {
            var store = new ProfileStore(Path.Combine(directory.FullName, "connections.json"));
            store.Load();
            store.Save([saved]);
            var export = Path.Combine(directory.FullName, "export.json");
            ProfileStore.Export(export, [differs, later, db]);
            var reviewed = store.PreviewImport(store.Load(), export)
                .WithChoice(0, ImportChoice.AddAsCopy).WithChoice(1, ImportChoice.Skip).WithChoice(0, ImportChoice.Skip);
            var point = store.Apply(reviewed);
            var loaded = store.Load();
            Check(loaded.Select(profile => profile.Name).SequenceEqual(["Web", "Db"]) && loaded[0].Id == saved.Id &&
                  loaded[0].Host == "web.example.test" && loaded.All(profile => profile.Id != later.Id) &&
                  store.ReadRecoveryPoint(point).Single().Id == saved.Id,
                $"The applied inventory must hold only the saved profile and Db: {string.Join(", ", loaded.Select(profile => profile.Name))}");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static ConnectionProfile P(string host, int port = 3389, string user = "", string? name = null) =>
        new() { Name = name ?? host, Host = host, Port = port, Username = user };

    private static void Identity()
    {
        Check(ProfileIdentity.Compare(P("Web01.Example.Test"), P(" web01.example.test. ")) == DuplicateKind.Exact,
            "Hosts are trimmed, lower-cased and lose a trailing dot.");
        Check(ProfileIdentity.Compare(P("[FD00:0:0::5]", 3390), P("fd00::5", 3390)) == DuplicateKind.Exact,
            "IPv6 addresses compare in canonical form, with or without brackets.");
        Check(ProfileIdentity.Compare(P("h.example.test", user: @"LAB\Ops"), P("h.example.test", user: @"lab\ops")) == DuplicateKind.Exact,
            "Usernames compare case-insensitively.");
        Check(ProfileIdentity.Compare(P("h.example.test", user: "ops@lab.example.test"), P("h.example.test", user: @"LAB\ops")) == DuplicateKind.Similar,
            "user@domain and DOMAIN\\user are different usernames on the same computer and port.");
        Check(ProfileIdentity.Compare(P("h.example.test", 3390), P("h.example.test")) == DuplicateKind.None,
            "A different port is a different connection.");
        Check(ProfileIdentity.Compare(P("10.0.0.5"), P("10.0.0.6")) == DuplicateKind.None, "Different addresses don't match.");

        var self = P("self.example.test");
        Check(ProfileIdentity.Find(self, [self]) is null, "A profile never matches itself.");
        var similar = P("s.example.test", user: "admin");
        var exact = P("s.example.test", user: "ops");
        Check(ProfileIdentity.Find(P("s.example.test", user: "OPS"), [similar, exact]) is { Kind: DuplicateKind.Exact } found &&
              ReferenceEquals(found.Existing, exact), "An exact match wins over an earlier similar one.");

        var saved = new ConnectionProfile { Name = "Old", Host = "a.example.test", Port = 3389, Username = "ops", Group = "Production" };
        var incoming = new ConnectionProfile { Name = "New", Host = "b.example.test", Port = 3390, Username = "", Group = "" };
        Check(ProfileIdentity.Differences(saved, incoming).SequenceEqual(
            [
                "Name: saved “Old”, imported “New”", "Computer: saved “a.example.test”, imported “b.example.test”",
                "Port: saved “3389”, imported “3390”", "Username: saved “ops”, imported (none)",
                "Group: saved “Production”, imported “General”"
            ]), $"Unexpected comparison: {string.Join(" | ", ProfileIdentity.Differences(saved, incoming))}");
        Check(ProfileIdentity.Differences(saved, saved).Count == 0, "Identical profiles have no differences.");
    }

    private static void ExactRdp()
    {
        var saved = new ConnectionProfile { Name = "Web", Host = "web.example.test", Username = @"LAB\ops", Group = "Production", Tags = ["Live"] };
        var savedJson = JsonSerializer.Serialize(saved);
        const string body = "full address:s:web.example.test\r\nusername:s:ops\r\ndomain:s:lab\r\n";
        var plan = ProfileChangePlan.ImportRdp([saved], [Rdp("web-from-mstsc.rdp", body)]);
        var row = plan.Rows.Single();
        Check(row is { Action: "Skip", Choice: ImportChoice.Skip } && row.Reason.StartsWith("Already saved as “Web”", StringComparison.Ordinal),
            $"An exact duplicate should default to Skip, found {row.Action}: {row.Reason}");
        Check(row.Options.Select(option => option.Choice).SequenceEqual([ImportChoice.Skip, ImportChoice.AddAsCopy]) &&
              row.Options[0].Label == "Skip — already saved as “Web”" && row.Options[1].Label == "Add as copy with a unique name",
            "An exact duplicate offers Skip — already saved as … and Add as copy.");
        Check(row.Comparison.SequenceEqual(
            [
                "Name: saved “Web”, imported “web-from-mstsc”", @"Username: saved “LAB\ops”, imported “lab\ops”",
                "Group: saved “Production”, imported “General”"
            ]), $"Unexpected comparison: {string.Join(" | ", row.Comparison)}");
        Check(row.Reason.Contains("Tags, favourites and local resources of “Web” are not changed.") &&
              row.AccessibleName.Contains(row.Comparison[1]), "The row notes untouched RDPlex-only data, and Narrator reads the comparison.");
        Check(!plan.CanApply && plan.HasChoices && plan.After.Count == 1 && plan.Summary.Contains("1 exact duplicate, 0 similar"),
            "Nothing is added by default; the summary counts the duplicate.");

        var copy = plan.WithChoice(0, ImportChoice.AddAsCopy);
        Check(copy.Rows.Single() is { Action: "Add as copy", Choice: ImportChoice.AddAsCopy } && copy.CanApply && copy.After.Count == 2 &&
              copy.After[1] is { Name: "web-from-mstsc", Host: "web.example.test" } && copy.After[1].Id != saved.Id,
            "Add as copy adds a separate profile.");
        Check(JsonSerializer.Serialize(saved) == savedJson && JsonSerializer.Serialize(copy.After[0]) == savedJson &&
              JsonSerializer.Serialize(copy.Before[0]) == savedJson, "The saved profile is never overwritten or merged.");
        var back = copy.WithChoice(0, ImportChoice.Skip);
        Check(!back.CanApply && back.After.Count == 1 && back.Rows.Single().Choice == ImportChoice.Skip, "Skip can be chosen again.");

        var sameName = ProfileChangePlan.ImportRdp([saved], [Rdp("Web.rdp", body)]).WithChoice(0, ImportChoice.AddAsCopy);
        Check(sameName.After[1].Name == "Web (copy)" && sameName.Rows[0].Reason.Contains("because “Web” is already in use"),
            "Add as copy makes a unique name when the file name is already in use.");

        var v6 = ProfileChangePlan.ImportRdp([new ConnectionProfile { Name = "V6", Host = "fd00::5", Port = 3390 }],
            [Rdp("v6.rdp", "full address:s:[FD00:0:0::5]:3390\r\n")]);
        Check(v6.Rows.Single() is { Action: "Skip", Choice: ImportChoice.Skip }, "A non-canonical IPv6 address is still an exact duplicate.");
    }

    private static void SimilarAndBatch()
    {
        var saved = new ConnectionProfile { Name = "Db", Host = "db.example.test", Username = "ops" };
        var plan = ProfileChangePlan.ImportRdp([saved],
        [
            Rdp("db-admin.rdp", "full address:s:db.example.test\r\nusername:s:admin\r\n"),
            Rdp("app.rdp", "full address:s:app.example.test:3390\r\nusername:s:ops\r\n"),
            Rdp("app-again.rdp", "full address:s:app.example.test:3390\r\nusername:s:OPS\r\n")
        ]);
        var similar = plan.Rows[0];
        Check(similar is { Action: "Add", Choice: ImportChoice.Add } &&
              similar.Options.Select(option => option.Choice).SequenceEqual([ImportChoice.Add, ImportChoice.Skip]) &&
              similar.Reason.StartsWith("Similar to “Db” saved: same computer and port, different username.", StringComparison.Ordinal),
            $"A similar row should default to Add, found {similar.Action}: {similar.Reason}");
        Check(similar.Comparison.SequenceEqual(["Name: saved “Db”, imported “db-admin”", "Username: saved “ops”, imported “admin”"]),
            $"Unexpected similar comparison: {string.Join(" | ", similar.Comparison)}");
        Check(plan.Rows[1] is { Action: "Add", Choice: null, HasChoices: false, HasComparison: false }, "A new connection has nothing to choose.");
        var repeat = plan.Rows[2];
        Check(repeat is { Action: "Skip", Choice: ImportChoice.Skip } &&
              repeat.Reason.StartsWith("Already in this import as “app”", StringComparison.Ordinal) &&
              repeat.Options[0].Label == "Skip — already in this import as “app”" &&
              repeat.Comparison.SequenceEqual(["Name: earlier row “app”, this row “app-again”", "Username: earlier row “ops”, this row “OPS”"]) &&
              !repeat.Reason.Contains("are not changed"),
            $"A repeat within the import is an exact duplicate of the earlier row: {repeat.Reason} | {string.Join(" | ", repeat.Comparison)}");
        Check(plan.After.Count == 3 && plan.Summary.StartsWith("2 to add · 1 to skip · 1 exact duplicate, 1 similar", StringComparison.Ordinal),
            $"Unexpected summary: {plan.Summary}");

        var skipSimilar = plan.WithChoice(0, ImportChoice.Skip);
        Check(skipSimilar.Rows[0] is { Action: "Skip", Choice: ImportChoice.Skip } && skipSimilar.After.Count == 2, "A similar row can be skipped.");
        var both = plan.WithChoice(2, ImportChoice.AddAsCopy);
        Check(both.After.Count == 4 && both.After.Select(profile => profile.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 4 &&
              both.Rows[2].Action == "Add as copy", "Adding the repeat as a copy keeps every name unique.");
        Check(both.Rows[0].Choice == ImportChoice.Add && skipSimilar.WithChoice(2, ImportChoice.AddAsCopy).Rows[0].Choice == ImportChoice.Skip,
            "Each row keeps its own choice when another row changes.");

        var thousand = Enumerable.Range(0, RdpFileImport.MaxFiles)
            .Select(index => Rdp($"same-{index}.rdp", "full address:s:same.example.test\r\n")).ToArray();
        var started = System.Diagnostics.Stopwatch.StartNew();
        var large = ProfileChangePlan.ImportRdp([], thousand);
        Check(large.After.Count == 1 && large.Rows.Skip(1).All(item => item.Choice == ImportChoice.Skip) &&
              large.WithChoice(RdpFileImport.MaxFiles - 1, ImportChoice.AddAsCopy).After.Count == 2 &&
              started.Elapsed < TimeSpan.FromSeconds(1), $"1,000 repeats should be reviewed quickly; took {started.ElapsedMilliseconds} ms.");
    }

    private static void JsonNameCollision()
    {
        var saved = new ConnectionProfile { Name = "Web", Host = "web.example.test" };
        var savedJson = JsonSerializer.Serialize(saved);
        var differs = new ConnectionProfile { Name = " web ", Host = "other.example.test" };
        var same = new ConnectionProfile { Name = "WEB", Host = "Web.Example.Test" };
        var secondName = new ConnectionProfile { Name = "Web secondary", Host = "web.example.test" };
        var sameId = new ConnectionProfile { Id = saved.Id, Name = "Different", Host = "x.example.test" };
        var plan = ProfileChangePlan.Import([saved], [differs, same, secondName, sameId]);

        Check(plan.Rows[0] is { Action: "Skip", Choice: ImportChoice.Skip } &&
              plan.Rows[0].Options.Select(option => option.Choice).SequenceEqual([ImportChoice.Skip, ImportChoice.AddAsCopy]) &&
              plan.Rows[0].Reason.Contains("name but a different configuration") &&
              plan.Rows[0].Comparison.SequenceEqual(["Name: saved “Web”, imported “web”", "Computer: saved “web.example.test”, imported “other.example.test”"]),
            $"A name-only collision should offer Add as copy: {plan.Rows[0].Reason} | {string.Join(" | ", plan.Rows[0].Comparison)}");
        Check(plan.Rows[1] is { Action: "Skip", HasChoices: false } && plan.Rows[1].Reason.Contains("name and the same computer, port and username"),
            "The same name and configuration stays skipped.");
        Check(plan.Rows[2] is { Action: "Add", HasChoices: false }, "A different name for the same server is added, as in 1.5.3.");
        Check(plan.Rows[3] is { Action: "Skip", HasChoices: false } && plan.Rows[3].Reason.Contains("identifier"),
            "An identifier already present stays skip-only.");
        Check(plan.After.Count == 2 && plan.Summary.Contains("Choose Skip or Add as copy"), $"Unexpected summary: {plan.Summary}");

        var copy = plan.WithChoice(0, ImportChoice.AddAsCopy);
        Check(copy.Rows[0].Action == "Add as copy" && copy.After.Count == 3 &&
              copy.After[1] is { Name: "web (copy)", Host: "other.example.test" } && copy.After[1].Id == differs.Id &&
              differs.Name == " web " && JsonSerializer.Serialize(copy.After[0]) == savedJson,
            "Add as copy adds the second profile under a unique name without changing the saved one or the input.");
        Throws<ArgumentException>(() => plan.WithChoice(1, ImportChoice.AddAsCopy));
        Throws<ArgumentException>(() => plan.WithChoice(2, ImportChoice.Skip));
        Throws<ArgumentException>(() => plan.WithChoice(9, ImportChoice.Skip));
        Throws<ArgumentException>(() => ProfileChangePlan.Import([], [P("n.example.test")]).WithChoice(0, ImportChoice.Skip));
    }

    private static void ChoicesKeepSafeguards()
    {
        var directory = Directory.CreateTempSubdirectory("rdcm-duplicates-");
        try
        {
            var store = new ProfileStore(Path.Combine(directory.FullName, "connections.json"));
            store.Load();
            var saved = new ConnectionProfile { Name = "Web", Host = "web.example.test", Username = "ops", Notes = "Keep me" };
            store.Save([saved]);
            var path = Path.Combine(directory.FullName, "Web.rdp");
            File.WriteAllBytes(path, Encoding.Unicode.GetPreamble()
                .Concat(Encoding.Unicode.GetBytes("full address:s:web.example.test\r\nusername:s:ops\r\n")).ToArray());
            var fileBytes = File.ReadAllBytes(path);
            var storeBytes = File.ReadAllBytes(store.FilePath);

            var plan = store.PreviewRdpImport(store.Load(), [path]);
            Throws<InvalidOperationException>(() => store.Apply(plan));
            Check(File.ReadAllBytes(store.FilePath).SequenceEqual(storeBytes) && store.GetRecoveryPoints().Count == 0,
                "Skipping every duplicate leaves nothing to apply and writes nothing.");

            var chosen = plan.WithChoice(0, ImportChoice.AddAsCopy);
            var point = store.Apply(chosen);
            var loaded = store.Load();
            Check(store.ReadRecoveryPoint(point).Single().Id == saved.Id, "Apply saves a recovery point of the previous inventory first.");
            Check(loaded.Count == 2 && loaded[0] is { Name: "Web", Notes: "Keep me", Username: "ops" } && loaded[0].Id == saved.Id &&
                  loaded[1].Name == "Web (copy)" && loaded[1].Id != saved.Id && File.ReadAllBytes(path).SequenceEqual(fileBytes),
                "Add as copy keeps the saved profile and the selected file unchanged.");

            var stale = store.PreviewRdpImport(store.Load(), [path]).WithChoice(0, ImportChoice.AddAsCopy);
            var changed = store.Load();
            changed[0].Notes = "Changed elsewhere";
            store.Save(changed);
            Throws<ProfileSourceChangedException>(() => store.Apply(stale));
            Check(store.Load().Count == 2, "A chosen plan whose source changed is refused.");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Desktop check: the review's action picker is labelled, keyboard reachable and named, and keeps the row.</summary>
    public static void ReviewChoices()
    {
        var saved = new ConnectionProfile { Name = "Web", Host = "web.example.test" };
        var plan = ProfileChangePlan.ImportRdp([saved],
        [
            Rdp("exact.rdp", "full address:s:web.example.test\r\n"),
            Rdp("plain.rdp", "full address:s:plain.example.test\r\n"),
            Rdp("similar.rdp", "full address:s:web.example.test\r\nusername:s:admin\r\n")
        ]);
        var plain = new ProfileReviewDialog(ProfileChangePlan.Import([], [P("n.example.test")]));
        try
        {
            Check(((FrameworkElement)plain.FindName("ChoicePanel")).Visibility == Visibility.Collapsed,
                "A review without choices doesn't show the action picker.");
        }
        finally
        {
            plain.Close();
        }

        var dialog = new ProfileReviewDialog(plan);
        ExceptionDispatchInfo? failure = null;
        dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            try
            {
                dialog.Activate();
                var list = (ListBox)dialog.FindName("ChangeRows");
                var box = (ComboBox)dialog.FindName("ChoiceBox");
                var label = (Label)dialog.FindName("ChoiceLabel");
                var apply = (Button)dialog.FindName("ApplyButton");
                Check(((FrameworkElement)dialog.FindName("ChoicePanel")).IsVisible && !box.IsEnabled,
                    "The picker is shown and disabled until a flagged row is selected.");
                Check(label.Target == box && (string)label.Content == "Action for the _selected connection" &&
                      AutomationProperties.GetLabeledBy(box) == label && box.IsTabStop && box.Focusable,
                    "The picker has a label with an access key and is a tab stop.");

                list.SelectedIndex = 0;
                list.UpdateLayout();
                var first = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                Check(AutomationProperties.GetName(first) == plan.Rows[0].AccessibleName &&
                      plan.Rows[0].AccessibleName.Contains("Name: saved “Web”, imported “exact”"),
                    "Narrator reads the row with its comparison.");
                // L7: Axe.Windows reported the comparison list of a row without differences (BoundingRectangleNotNull):
                // visible, empty, zero-size and unnamed, so UI Automation exposed an empty list on screen in every such row.
                var withDifferences = Comparisons(first);
                var withoutDifferences = Comparisons(list.ItemContainerGenerator.ContainerFromIndex(1));
                Check(withDifferences is { IsVisible: true, HasItems: true } && withoutDifferences is { IsVisible: false, HasItems: false } &&
                      UIElementAutomationPeer.CreatePeerForElement(withoutDifferences).IsOffscreen(),
                    "Only a row with differences shows its comparison list; an empty one isn't on screen for UI Automation.");
                Check(box.IsEnabled && box.Items.Count == 2 && box.SelectedItem is ImportChoiceOption { Choice: ImportChoice.Skip } &&
                      AutomationProperties.GetName(box) == "Action for exact.rdp" &&
                      UIElementAutomationPeer.CreatePeerForElement(box).GetName() == "Action for exact.rdp" &&
                      box.Items.Cast<ImportChoiceOption>().Select(option => option.ToString())
                          .SequenceEqual(["Skip — already saved as “Web”", "Add as copy with a unique name"]),
                    "Selecting the duplicate names the picker after the row and offers both actions.");
                Check(box.Focus() && box.IsKeyboardFocusWithin, "The picker takes keyboard focus.");

                box.SelectedIndex = 1;
                Check(dialog.Plan!.Rows[0] is { Action: "Add as copy", Choice: ImportChoice.AddAsCopy } && list.SelectedIndex == 0 &&
                      box.SelectedItem is ImportChoiceOption { Choice: ImportChoice.AddAsCopy } && box.IsKeyboardFocusWithin &&
                      apply.IsEnabled && ((TextBlock)dialog.FindName("SummaryText")).Text.StartsWith("3 to add · 0 to skip", StringComparison.Ordinal),
                    "Choosing Add as copy updates the row, the summary and Apply, and keeps the row and focus.");

                list.SelectedIndex = 1;
                Check(!box.IsEnabled && box.Items.Count == 0 && AutomationProperties.GetName(box) == "Action for the selected connection",
                    "A row with one outcome disables the picker.");
                list.SelectedIndex = 2;
                Check(box.IsEnabled && box.SelectedItem is ImportChoiceOption { Choice: ImportChoice.Add }, "A similar row shows Add selected.");
                ((IInvokeProvider)new ButtonAutomationPeer((Button)dialog.FindName("CancelButton"))).Invoke();
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
                dialog.Close();
            }
        });
        var result = dialog.ShowDialog();
        failure?.Throw();
        Check(result != true, "Cancel closes the review without applying.");
    }

    /// <summary>Desktop check: the editor warns about an exact duplicate, and Open it opens the saved profile instead.</summary>
    public static void EditorOpenIt()
    {
        var saved = new ConnectionProfile { Name = "Web", Host = "web.example.test", Username = @"LAB\ops" };
        var editor = new ProfileDialog(existingProfiles: [saved]);
        try
        {
            var warning = (FrameworkElement)editor.FindName("DuplicateWarning");
            var open = (Button)editor.FindName("OpenDuplicateButton");
            Check(warning.Visibility == Visibility.Collapsed, "A new empty form shows no duplicate warning.");
            ((TextBox)editor.FindName("HostBox")).Text = "WEB.example.test";
            ((TextBox)editor.FindName("UsernameBox")).Text = @"lab\OPS";
            Check(warning.Visibility == Visibility.Visible &&
                  ((TextBlock)editor.FindName("DuplicateText")).Text == "Already saved as “Web”, with the same computer, port and username." &&
                  AutomationProperties.GetName(open) == "Open it: edit the saved connection Web" && (string)open.Content == "_Open it",
                "The editor warns with a named Open it button.");
            ((TextBox)editor.FindName("PortBox")).Text = "3390";
            Check(warning.Visibility == Visibility.Collapsed, "Another port is not a duplicate.");
        }
        finally
        {
            editor.Close();
        }
        var own = new ProfileDialog(saved, [saved]);
        try
        {
            Check(((FrameworkElement)own.FindName("DuplicateWarning")).Visibility == Visibility.Collapsed,
                "Editing a profile never warns about itself.");
        }
        finally
        {
            own.Close();
        }

        var directory = Directory.CreateTempSubdirectory("rdcm-duplicates-ui-");
        MainWindow? window = null;
        try
        {
            var store = new ProfileStore(Path.Combine(directory.FullName, "connections.json"));
            store.Load();
            store.Save([saved]);
            var storeBytes = File.ReadAllBytes(store.FilePath);
            window = new MainWindow(store, new AppSettingsStore(Path.Combine(directory.FullName, "settings.json")))
                { ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            var existing = window.Profiles.Single();
            ((Selector)window.FindName("ConnectionsList")).SelectedItem = existing;

            var reopened = false;
            ExceptionDispatchInfo? failure = null;
            var owner = window;
            owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                var duplicate = Modal(owner) as ProfileDialog;
                try
                {
                    Check(duplicate is { Title: "Duplicate connection" } &&
                          ((FrameworkElement)duplicate.FindName("DuplicateWarning")).IsVisible,
                        "Duplicating a connection shows the warning.");
                    // Open it closes this unchanged form; the saved profile then opens in the editor.
                    owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
                    {
                        var edit = Modal(owner) as ProfileDialog;
                        try
                        {
                            Check(edit is { Title: "Edit connection" } && edit.Profile.Id == existing.Id, "Open it opens the saved profile.");
                            reopened = true;
                        }
                        catch (Exception exception)
                        {
                            failure ??= ExceptionDispatchInfo.Capture(exception);
                        }
                        finally
                        {
                            edit?.Close();
                        }
                    });
                    ((IInvokeProvider)new ButtonAutomationPeer((Button)duplicate!.FindName("OpenDuplicateButton"))).Invoke();
                }
                catch (Exception exception)
                {
                    failure ??= ExceptionDispatchInfo.Capture(exception);
                    duplicate?.Close();
                }
            });
            typeof(MainWindow).GetMethod("DuplicateSelected", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.SystemIdle);
            failure?.Throw();
            Check(reopened, "Open it should open the saved profile in the editor.");
            Check(window.Profiles.Count == 1 && File.ReadAllBytes(store.FilePath).SequenceEqual(storeBytes),
                "Open it saves nothing.");
        }
        finally
        {
            window?.Close();
            directory.Delete(recursive: true);
        }
    }

    private static Window? Modal(Window owner) =>
        Application.Current.Windows.OfType<Window>().LastOrDefault(window => window.Owner == owner && window.IsVisible);

    /// <summary>The comparison list in a review row's template, its only ItemsControl.</summary>
    private static ItemsControl? Comparisons(DependencyObject parent)
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, index);
            if ((child as ItemsControl ?? Comparisons(child)) is { } found) return found;
        }
        return null;
    }

    private static RdpFileResult Rdp(string fileName, string text) =>
        RdpFileImport.Parse(fileName, Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray());

    private static void Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
