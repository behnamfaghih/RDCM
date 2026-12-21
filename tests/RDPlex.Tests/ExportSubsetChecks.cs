using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RDCM;

/// <summary>
/// D3: export all, the selected or one group's connections, as importable RDCM JSON or as a CSV inventory without notes
/// whose formula-like cells are neutralised. Synthetic profiles in a temporary folder only.
/// </summary>
internal static class ExportSubsetChecks
{
    public static void Pure()
    {
        Require(ProfileCsv.Cell("=1+1") == "'=1+1" && ProfileCsv.Cell("+1") == "'+1" && ProfileCsv.Cell("-1") == "'-1" &&
                ProfileCsv.Cell("@SUM(A1)") == "'@SUM(A1)" && ProfileCsv.Cell("\t=1") == "\"'\t=1\"" &&
                ProfileCsv.Cell("\uFF1D1") == "'\uFF1D1" && ProfileCsv.Cell("\uFF0B1") == "'\uFF0B1" &&
                ProfileCsv.Cell("\uFF0D1") == "'\uFF0D1" && ProfileCsv.Cell("\uFF201") == "'\uFF201" &&
                ProfileCsv.Cell("  =1") == "'  =1",
            "A cell a spreadsheet would run as a formula, even after leading spaces or in full-width form, starts with an apostrophe.");
        Require(ProfileCsv.Cell("\r=1") == "\"'\r=1\"" && ProfileCsv.Cell("a,b") == "\"a,b\"" &&
                ProfileCsv.Cell("say \"hi\"") == "\"say \"\"hi\"\"\"" && ProfileCsv.Cell("a\nb") == "\"a\nb\"",
            "Cells with commas, quotes, tabs or line breaks are quoted, and quotes are doubled.");
        Require(ProfileCsv.Cell("x;=1+1;") == "x;'=1+1;" && ProfileCsv.Cell("a; -b") == "a;' -b" && ProfileCsv.Cell("blue; web") == "blue; web" &&
                ProfileCsv.Cell("x;\"=1+1;") == "\"x;'\"\"=1+1;\"",
            "Each piece after a semicolon is checked too, because Excel with ; as its list separator splits a cell there.");
        Require(ProfileCsv.Cell("web-1.example.test") == "web-1.example.test" && ProfileCsv.Cell("a=b") == "a=b" &&
                ProfileCsv.Cell("") == "" && ProfileCsv.Cell(@"LAB\ops") == @"LAB\ops",
            "Ordinary text, including a dash or equals sign inside it, is written as it is.");

        var profiles = new[]
        {
            new ConnectionProfile
            {
                Name = "=cmd|' /C calc'!A0", Host = "web1.example.test", Port = 3390, Group = "Lab/Web", Username = @"LAB\ops",
                Notes = "secret runbook", Tags = ["web", "blue"]
            },
            new ConnectionProfile
                { Name = "Plain, \"quoted\"", Host = "db1.example.test", Group = "Lab", Notes = "more notes", Environment = "Production" },
            new ConnectionProfile { Name = "Prod 1", Host = "10.0.0.5", Group = "Prod" },
        };
        var csv = ProfileCsv.Serialize(profiles);
        var expected = string.Join("\r\n",
            "Name,Group,Computer,Port,User name,Environment,Tags",
            @"'=cmd|' /C calc'!A0,Lab/Web,web1.example.test,3390,LAB\ops,,blue; web",
            "\"Plain, \"\"quoted\"\"\",Lab,db1.example.test,3389,,Production,",
            "Prod 1,Prod,10.0.0.5,3389,,,") + "\r\n";
        Require(csv == expected, $"The inventory has one row per connection and no notes ({csv.Replace("\r\n", " | ")}).");
        Require(!csv.Contains("notes", StringComparison.OrdinalIgnoreCase) && !csv.Contains("runbook", StringComparison.Ordinal),
            "Notes never reach the CSV.");

        var lab = ProfileSelection.InGroup(profiles, "lab");
        Require(lab.Select(profile => profile.Host).SequenceEqual(new[] { "web1.example.test", "db1.example.test" }) &&
                ProfileSelection.InGroup(profiles, "Lab/Web").Count == 1 && ProfileSelection.InGroup(profiles, "La").Count == 0,
            "A group includes the groups inside it, in any case, and never a group that only starts with the same letters.");

        var folder = Directory.CreateTempSubdirectory("rdcm-d3-");
        try
        {
            var csvPath = Path.Combine(folder.FullName, "inventory.csv");
            ProfileStore.ExportCsv(csvPath, profiles);
            var bytes = File.ReadAllBytes(csvPath);
            Require(bytes.AsSpan(0, 3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }) &&
                    new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3) == expected &&
                    Directory.GetFiles(folder.FullName).Length == 1,
                "The CSV file is UTF-8 with a BOM, matches the inventory and leaves no temporary file.");
            var jsonPath = Path.Combine(folder.FullName, "lab.json");
            ProfileStore.Export(jsonPath, lab);
            var back = ProfileStore.ReadImport(jsonPath);
            Require(back.Count == 2 && back[0].Notes == "secret runbook" && back[1].Environment == "Production",
                "A JSON export of a subset is complete and can be imported again.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    public static void Desktop()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-d3-desktop-");
        var profiles = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
        profiles.Save([
            new ConnectionProfile { Name = "Web 1", Host = "web1.example.test", Group = "Lab/Web", Notes = "web notes" },
            new ConnectionProfile { Name = "Lab DB", Host = "db.example.test", Group = "Lab", Notes = "db notes" },
            new ConnectionProfile { Name = "Prod 1", Host = "prod1.example.test", Group = "Prod" },
            new ConnectionProfile { Name = "Prod 2", Host = "prod2.example.test", Group = "Prod", Notes = "prod notes" },
        ]);
        var window = new MainWindow(profiles, new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")))
            { ShowInTaskbar = false };
        window.Show();
        var asked = new List<ExportFormat>();
        string? next = null;
        window.ExportPathPrompt = format =>
        {
            asked.Add(format);
            return next;
        };
        try
        {
            var registry = (CommandRegistry)typeof(MainWindow).GetField("_commands", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(window)!;
            var command = registry.Get("connection.export");
            var list = (ListBox)window.FindName("ConnectionsList");
            var status = (TextBlock)window.FindName("StatusText");
            Idle(window);
            Select(window, list, "Prod 1", "Prod 2");

            var csvPath = Path.Combine(folder.FullName, "lab.csv");
            next = csvPath;
            GroupTreeChecks.Drive(window, command.Execute,
                dialog =>
                {
                    var export = GroupTreeChecks.Expect<ExportDialog>(dialog);
                    var all = (RadioButton)export.FindName("AllOption");
                    var selected = (RadioButton)export.FindName("SelectedOption");
                    var group = (RadioButton)export.FindName("GroupOption");
                    Require(selected.IsChecked == true && selected.IsKeyboardFocused &&
                            Equals(all.Content, "_All connections (4)") && Equals(selected.Content, "_Selected connections (2)") &&
                            ((RadioButton)export.FindName("JsonOption")).IsChecked == true,
                        $"With two selected, Selected is chosen and focused, each choice shows its count, and JSON is the format ({all.Content}, {selected.Content}).");
                    Require(AccessibilityAuditChecks.Audit(export) is { Length: 0 }, "The dialog passes the audit.");
                    var groups = (ComboBox)export.FindName("GroupChoice");
                    Require(!groups.IsEnabled && groups.Items.Cast<object>().Select(item => item.ToString())
                                .SequenceEqual(new[] { "Lab (2)", "Lab/Web (1)", "Prod (2)" }),
                        "The group list shows each group with the connections it includes, and is used only with its option.");
                    group.IsChecked = true;
                    Idle(export);
                    groups.SelectedItem = groups.Items.Cast<object>().Single(item => item.ToString() == "Lab (2)");
                    Require(groups.IsEnabled, "Choosing the group option enables the group list.");
                    ((RadioButton)export.FindName("CsvOption")).IsChecked = true;
                    GroupTreeChecks.Click(export, "ExportButton");
                });
            var csv = File.ReadAllText(csvPath);
            Require(asked.SequenceEqual(new[] { ExportFormat.Csv }) &&
                    csv.Contains("Web 1,Lab/Web,web1.example.test", StringComparison.Ordinal) &&
                    csv.Contains("Lab DB,Lab,db.example.test", StringComparison.Ordinal) &&
                    !csv.Contains("Prod", StringComparison.Ordinal) && !csv.Contains("notes", StringComparison.Ordinal) &&
                    status.Text == $"Exported 2 connections to {csvPath}",
                $"The Lab group, with Lab/Web inside it, goes to the CSV without notes ({status.Text}).");

            var jsonPath = Path.Combine(folder.FullName, "selected.json");
            next = jsonPath;
            GroupTreeChecks.Drive(window, command.Execute,
                dialog => GroupTreeChecks.Click(GroupTreeChecks.Expect<ExportDialog>(dialog), "ExportButton"));
            var back = ProfileStore.ReadImport(jsonPath);
            Require(asked.Last() == ExportFormat.Json && back.Select(profile => profile.Name).SequenceEqual(new[] { "Prod 1", "Prod 2" }) &&
                    back[1].Notes == "prod notes",
                "The selected connections go to an importable JSON file with their notes.");

            var cancelled = Path.Combine(folder.FullName, "cancelled.json");
            next = cancelled;
            var askedBefore = asked.Count;
            GroupTreeChecks.Drive(window, command.Execute,
                dialog => GroupTreeChecks.Click(GroupTreeChecks.Expect<ExportDialog>(dialog), "CancelButton"));
            next = null;
            GroupTreeChecks.Drive(window, command.Execute,
                dialog => GroupTreeChecks.Click(GroupTreeChecks.Expect<ExportDialog>(dialog), "ExportButton"));
            Require(asked.Count == askedBefore + 1 && !File.Exists(cancelled) &&
                    Directory.GetFiles(folder.FullName, "*.tmp").Length == 0,
                "Cancel asks for no file, and cancelling the file choice writes nothing.");

            Select(window, list, "Lab DB");
            GroupTreeChecks.Drive(window, command.Execute,
                dialog =>
                {
                    var export = GroupTreeChecks.Expect<ExportDialog>(dialog);
                    Require(((RadioButton)export.FindName("AllOption")).IsChecked == true &&
                            ((RadioButton)export.FindName("SelectedOption")).IsEnabled,
                        "With one connection selected, All is the default and Selected is still offered.");
                    GroupTreeChecks.Click(export, "CancelButton");
                });

            ConnectionProfile[] mixed =
            [
                new() { Name = "A", Host = "a.example.test", Group = "Lab" },
                new() { Name = "B", Host = "b.example.test", Group = "lab" },
                new() { Name = "C", Host = "c.example.test", Group = "Lab/Web" },
            ];
            var cased = new ExportDialog(mixed, []);
            var choices = ((ComboBox)cased.FindName("GroupChoice")).Items.Cast<object>().Select(item => item.ToString()).ToArray();
            cased.Close();
            Require(choices.SequenceEqual(new[] { "Lab (3)", "Lab/Web (1)" }),
                $"A group written in two cases is offered once, with the count that is exported ({string.Join(", ", choices)}).");
        }
        finally
        {
            window.Close();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            folder.Delete(recursive: true);
        }
    }

    private static void Select(MainWindow window, ListBox list, params string[] names)
    {
        list.SelectedItems.Clear();
        foreach (var name in names) list.SelectedItems.Add(window.Profiles.Single(profile => profile.Name == name));
        Idle(window);
    }

    private static void Idle(FrameworkElement element) =>
        element.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, element.UpdateLayout);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Export subset check failed: {message}");
    }
}
