using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using RDCM;

/// <summary>
/// A11: add several connections from a pasted list or a numeric range, through the same review as .rdp import.
/// Synthetic names in a temporary folder; nothing is resolved or contacted.
/// </summary>
internal static class HostListChecks
{
    public static void Pure()
    {
        var entries = HostList.Parse("web[01-03].example.com, db1;db2\n10.0.0.5:3390 [fe80::1]:3391\tdb1", out var error);
        Require(error is null && entries.Select(entry => entry.Text).SequenceEqual(new[]
            {
                "web01.example.com", "web02.example.com", "web03.example.com", "db1", "db2", "10.0.0.5:3390",
                "[fe80::1]:3391", "db1"
            }),
            $"Entries split on line breaks, commas, semicolons, spaces and tabs; a range expands in place ({string.Join(" | ", entries.Select(entry => entry.Text))}).");
        Require(entries.All(entry => entry.Problem is null && entry.Endpoint is not null) &&
                entries[0].Endpoint is { Host: "web01.example.com", Port: 3389 } &&
                entries[5].Endpoint is { Host: "10.0.0.5", Port: 3390 } &&
                entries[6].Endpoint is { Host: "fe80::1", Port: 3391 },
            "Each entry is read like Quick Connect: the default port, an inline port, and IPv6 in brackets.");

        Require(Texts("app[8-10]").SequenceEqual(new[] { "app8", "app9", "app10" }) &&
                Texts("app[08-10]").SequenceEqual(new[] { "app08", "app09", "app10" }) &&
                Texts("rack[1-2]-node[1-2]").SequenceEqual(new[] { "rack1-node1", "rack1-node2", "rack2-node1", "rack2-node2" }),
            "Leading zeros are kept, and several ranges multiply in order.");

        var backwards = HostList.Parse("web[12-01] http://bad ok", out error);
        Require(error is null && backwards.Count == 3 &&
                backwards[0] is { Text: "web[12-01]", Endpoint: null, Problem: { } countUp } && countUp.Contains("count up", StringComparison.Ordinal) &&
                backwards[1] is { Endpoint: null, Problem: not null } && backwards[2].Endpoint is { Host: "ok" },
            $"A backwards range and an invalid entry are kept with their reason; the rest still count ({string.Join(" | ", backwards.Select(entry => entry.Problem))}).");

        Require(HostList.Parse("srv[1-501]", out error).Count == 0 && error == "A list can add at most 500 connections at once.",
            $"More than 500 is refused as a whole, before anything is expanded ({error}).");
        Require(HostList.Parse("srv[1-500]", out error).Count == 500 && error is null, "Exactly 500 is allowed.");
        Require(HostList.Parse(" \n ,; ", out error).Count == 0 && error == "Enter at least one computer name or address.",
            $"An empty list says what to enter ({error}).");
        Require(HostList.Parse("srv[0-999999][0-999999]", out error).Count == 0 && error is not null,
            "A huge range product is refused without expanding it.");
        Require(HostList.Parse("h[1-65536][1-65536][1-65536][1-65536]", out error).Count == 0 && error == HostList.TooManyMessage,
            $"Four ranges whose product overflows a 64-bit number are still refused ({error}).");
        var digits = HostList.Parse("srv[\uFF11-\uFF13] srv[\u0661-\u0663]", out error);
        Require(error is null && digits.Count == 2 && digits.All(entry => entry.Endpoint is null && entry.Problem is not null),
            "Digits from other scripts aren't a range; the entries are refused, not a crash.");
        var octal = HostList.Parse("10.0.0.[008-010] 192.168.1 10.0.0.8:3390", out error);
        Require(error is null && octal.Count == 5 && octal.Take(4).All(entry => entry.Endpoint is null &&
                    entry.Problem?.StartsWith("Write an IPv4 address as four numbers", StringComparison.Ordinal) == true) &&
                octal[4].Endpoint is { Host: "10.0.0.8", Port: 3390 },
            $"An IPv4 address with leading zeros or missing parts is refused, never read as another address ({string.Join(" | ", octal.Select(entry => entry.Problem))}).");
        Require(HostList.Parse(new string('a', 100_001), out error).Count == 0 && error == HostList.TooLongMessage,
            $"Text over the size cap says so ({error}).");
        var longToken = HostList.Parse(string.Concat(Enumerable.Repeat("[1-1]", 400)), out error);
        Require(error is null && longToken is [{ Endpoint: null, Problem: "This entry is too long for a computer name." }],
            "An entry longer than any computer name is refused without expanding its ranges.");

        // The plan: the same review as .rdp import, with saved and in-list duplicates, a skipped entry and unique names.
        // Same computer, port and user name: an exact duplicate, which import skips unless you choose Add as copy.
        var saved = new ConnectionProfile { Name = "web01.example.com", Host = "web01.example.com", Group = "Lab", Username = "ops" };
        var named = new ConnectionProfile { Name = "db2", Host = "other.example.test", Group = "Lab" };
        var plan = ProfileChangePlan.AddSeveral([saved, named],
            HostList.Parse("web[01-02].example.com db2 db2 http://bad", out _), "lab", "ops");
        var added = plan.After.Skip(2).ToList();
        Require(added.Select(profile => profile.Name).SequenceEqual(new[] { "web02.example.com", "db2 (copy)" }) &&
                added.All(profile => profile is { Group: "Lab", Username: "ops", Port: 3389 }) &&
                added[1].Host == "db2",
            $"New connections get the group, written as the existing Lab, and the user name; a taken name gets a copy name ({string.Join(", ", added.Select(profile => $"{profile.Name}={profile.Host}"))}).");
        Require(plan.Rows.Count == 5 && plan.Rows.Count(row => row.Action == "Skip") == 3 &&
                plan.Rows[0].Action == "Skip" && plan.Rows[0].Options.Count > 0 &&
                plan.Rows[3].Action == "Skip" && plan.Rows[4].Action == "Skip" &&
                plan.Summary.StartsWith("2 to add · 3 to skip", StringComparison.Ordinal) &&
                plan.Summary.Contains("Nothing is resolved or contacted", StringComparison.Ordinal) &&
                !plan.Summary.Contains(".rdp", StringComparison.Ordinal),
            $"Duplicates and invalid entries are skipped with choices where import offers them ({plan.Summary}; {string.Join(" | ", plan.Rows.Select(row => row.Action))}).");
        var chosen = plan.WithChoice(0, ImportChoice.AddAsCopy);
        Require(chosen.Summary.StartsWith("3 to add", StringComparison.Ordinal) && chosen.Summary.Contains("Nothing is resolved or contacted", StringComparison.Ordinal),
            $"Choosing Add as copy in the review keeps the add-several summary ({chosen.Summary}).");
    }

    public static void Desktop()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-a11-desktop-");
        var profiles = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
        profiles.Save([new ConnectionProfile { Name = "Existing", Host = "existing.example.test", Group = "Lab", Username = "ops" }]);
        var window = new MainWindow(profiles, new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")))
            { ShowInTaskbar = false };
        window.Show();
        try
        {
            var registry = (CommandRegistry)typeof(MainWindow).GetField("_commands", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(window)!;
            var command = registry.Get("connection.addseveral");
            Require(command is { Title: "Add several connections…", ShowInPalette: true } && command.CanExecute(),
                "Add several connections… is a command in Go to….");
            var list = (ListBox)window.FindName("ConnectionsList");
            Require(list.ContextMenu!.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Add several connections…") &&
                    AutomationProperties.GetName(item) == "Add several connections"),
                "The list's menu offers it next to New connection….");

            var pointsBefore = profiles.GetRecoveryPoints().Count;
            GroupTreeChecks.Drive(window, command.Execute,
                dialog =>
                {
                    var add = GroupTreeChecks.Expect<AddSeveralDialog>(dialog);
                    var computers = (TextBox)add.FindName("ComputersBox");
                    var problem = (TextBlock)add.FindName("ProblemText");
                    var count = (TextBlock)add.FindName("CountText");
                    Require(computers.IsKeyboardFocused && computers.AcceptsReturn &&
                            AutomationProperties.GetName(computers) == "Computers" &&
                            AutomationProperties.GetHelpText(computers).Contains("web[01-12].example.com", StringComparison.Ordinal) &&
                            ((ComboBox)add.FindName("GroupBox")).Text == "General",
                        "The list box has focus, a name and help that shows the pattern; the group starts as General.");
                    Require(AccessibilityAuditChecks.Audit(add) is { Length: 0 }, "The dialog passes the audit.");
                    GroupTreeChecks.Click(add, "ReviewButton");
                    Idle(add);
                    Require(add.IsVisible && problem.Text == "Enter at least one computer name or address." &&
                            AutomationProperties.GetLiveSetting(problem) == AutomationLiveSetting.Assertive,
                        $"An empty list stays open and says why ({problem.Text}).");
                    ((TextBox)add.FindName("UserBox")).Text = "bad\u0001user";
                    computers.Text = "web[01-03].example.test";
                    Idle(add);
                    Require(count.Text == "3 connections", $"The count follows the list as you type ({count.Text}).");
                    computers.Text = "web[01-03].example.test http://bad";
                    Idle(add);
                    Require(count.Text == "3 connections, 1 that can't be added", $"The count separates entries that can't be added ({count.Text}).");
                    GroupTreeChecks.Click(add, "ReviewButton");
                    Idle(add);
                    Require(add.IsVisible && problem.Text.StartsWith("Enter a username", StringComparison.Ordinal) &&
                            ((TextBox)add.FindName("UserBox")).IsKeyboardFocused,
                        $"A bad user name is caught before the review ({problem.Text}).");
                    ((TextBox)add.FindName("UserBox")).Text = "ops";
                    ((ComboBox)add.FindName("GroupBox")).Text = "Lab/Web";
                    computers.Text = "web[01-03].example.test\nexisting.example.test";
                    GroupTreeChecks.Click(add, "ReviewButton");
                },
                dialog =>
                {
                    var review = GroupTreeChecks.Expect<ProfileReviewDialog>(dialog);
                    Require(review.Plan is { CanApply: true } plan && plan.Rows.Count == 4 &&
                            plan.Rows.Count(row => row.Action == "Add") == 3 && plan.Rows[3].Action == "Skip",
                        "The review lists three to add and the saved duplicate as Skip.");
                    Require(window.Profiles.Count == 1, "Nothing is saved before Apply.");
                    GroupTreeChecks.Click(review, "ApplyButton");
                });
            Idle(window);
            var added = window.Profiles.Where(profile => profile.Name.StartsWith("web0", StringComparison.Ordinal)).ToList();
            Require(window.Profiles.Count == 4 && added.Count == 3 &&
                    added.All(profile => profile is { Group: "Lab/Web", Username: "ops", Port: 3389 }) &&
                    new ProfileStore(Path.Combine(folder.FullName, "connections.json")).Load().Count == 4 &&
                    profiles.GetRecoveryPoints().Count > pointsBefore,
                $"Apply saves the three new connections after a recovery point ({window.Profiles.Count} profiles).");

            // Cancel saves nothing.
            GroupTreeChecks.Drive(window, command.Execute, dialog =>
            {
                ((TextBox)dialog.FindName("ComputersBox")).Text = "never.example.test";
                GroupTreeChecks.Click(dialog, "CancelButton");
            });
            Idle(window);
            Require(window.Profiles.Count == 4, "Cancel adds nothing.");
        }
        finally
        {
            window.Close();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            folder.Delete(recursive: true);
        }
    }

    private static string[] Texts(string text) => HostList.Parse(text, out _).Select(entry => entry.Text).ToArray();

    private static void Idle(FrameworkElement element) =>
        element.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, element.UpdateLayout);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Add several check failed: {message}");
    }
}
