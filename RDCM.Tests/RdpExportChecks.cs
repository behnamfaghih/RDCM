using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RDCM;

/// <summary>
/// A10: Export connections… writes one Remote Desktop (.rdp) file per connection, never with a password, never over an
/// existing file, and in a form RDCM's own import reads back to the same computer, port, user name and RD Gateway.
/// Synthetic profiles in a temporary folder only.
/// </summary>
internal static class RdpExportChecks
{
    private static readonly ConnectionProfile Web = new()
        { Name = "Web 1", Host = "web1.example.test", Username = @"LAB\ana", AdminSession = true };
    private static readonly ConnectionProfile Gated = new()
    {
        Name = "Gate: east/1", Host = "app.example.test", Port = 3390,
        Gateway = new ProfileGateway { Host = "gw.example.test", BypassForLocalAddresses = true, UseGatewaySignInForComputer = true }
    };
    private static readonly ConnectionProfile Six = new()
        { Name = "CON", Host = "2001:db8::5", Port = 3391, Gateway = new ProfileGateway { Host = "2001:db8::1", Port = 8443 }, ReconnectAttempts = 0 };
    // Reconnect lines aren't imported, but a file with them still reads back.
    private static readonly ConnectionProfile Again = new()
        { Name = "Web 1", Host = "web2.example.test", Username = "ben@example.test", ReconnectAttempts = 12 };

    public static void Pure()
    {
        Require(RdpFileExport.Content(Web) ==
                "full address:s:web1.example.test\r\nusername:s:LAB\\ana\r\nadministrative session:i:1\r\n" +
                "gatewayusagemethod:i:0\r\ngatewayprofileusagemethod:i:1\r\n",
            $"A direct connection states its computer, user, administrative session and direct route: {RdpFileExport.Content(Web)}");
        Require(RdpFileExport.Content(Gated) ==
                "full address:s:app.example.test:3390\r\ngatewayhostname:s:gw.example.test\r\ngatewayusagemethod:i:2\r\n" +
                "gatewayprofileusagemethod:i:1\r\ngatewaycredentialssource:i:4\r\npromptcredentialonce:i:1\r\n",
            $"A gateway connection states its port and RD Gateway as Remote Desktop Connection saves them: {RdpFileExport.Content(Gated)}");
        Require(RdpFileExport.Content(Six).StartsWith("full address:s:[2001:db8::5]:3391\r\ngatewayhostname:s:[2001:db8::1]:8443\r\n" +
                                                      "gatewayusagemethod:i:1\r\n", StringComparison.Ordinal),
            "IPv6 addresses are written in brackets with their ports.");
        Require(RdpFileExport.Content(new ConnectionProfile { Name = "R", Host = "r.example.test", ReconnectAttempts = 12 })
                    .Contains("\r\nautoreconnection enabled:i:1\r\nautoreconnect max retries:i:12\r\n", StringComparison.Ordinal) &&
                RdpFileExport.Content(new ConnectionProfile { Name = "R", Host = "r.example.test", ReconnectAttempts = 0 }) is var never &&
                never.Contains("\r\nautoreconnection enabled:i:0\r\n", StringComparison.Ordinal) && !never.Contains("max retries", StringComparison.Ordinal) &&
                !RdpFileExport.Content(Web).Contains("autoreconnect", StringComparison.Ordinal),
            "Maximum reconnect attempts are written as Remote Desktop Connection saves them, and only when set.");
        Require(new[] { Web, Gated, Six, Again }.All(profile =>
                    !RdpFileExport.Content(profile).Contains("password", StringComparison.OrdinalIgnoreCase)),
            "No file has a password line.");
        Require(new[] { "a\r\nb", "a\tb", "a\u2028b", "a\u202Eb" }.All(user =>
                    Throws(() => RdpFileExport.Content(new ConnectionProfile { Name = "Bad", Host = "bad.example.test", Username = user }))),
            "A value with a line break, tab or invisible character isn't written, so no file adds a setting or fails RDCM's own import.");

        Require(RdpFileExport.BaseName("Gate: east/1") == "Gate_ east_1" && RdpFileExport.BaseName("CON") == "CON_" &&
                RdpFileExport.BaseName("con.backup") == "con_.backup" && RdpFileExport.BaseName("lpt1 .x") == "lpt1_ .x" &&
                RdpFileExport.BaseName("COM\u00B9") == "COM\u00B9_" && RdpFileExport.BaseName("aux.old.rdp") == "aux_.old.rdp" &&
                RdpFileExport.BaseName(new string('x', 99) + "\U0001F600") == new string('x', 99) &&
                RdpFileExport.BaseName("  name. . ") == "name" && RdpFileExport.BaseName(" ") == "Connection" &&
                RdpFileExport.BaseName("a\u202Eb") == "ab" && RdpFileExport.BaseName(new string('x', 150)).Length == 100,
            "File names drop characters Windows doesn't allow, device names and invisible characters, and are cut to 100.");

        var folder = Directory.CreateTempSubdirectory("rdcm-a10-");
        try
        {
            var kept = Path.Combine(folder.FullName, "Web 1.rdp");
            File.WriteAllText(kept, "kept");
            var bad = new ConnectionProfile { Name = "Bad", Host = "bad.example.test", Username = "a\nb" };
            var results = RdpFileExport.Export(folder.FullName, [Web, Gated, bad, Six, Again]);
            Require(File.ReadAllText(kept) == "kept", "An existing file is never replaced.");
            Require(results.Select(result => Path.GetFileName(result.Path)).SequenceEqual(
                    ["Web 1 (2).rdp", "Gate_ east_1.rdp", null, "CON_.rdp", "Web 1 (3).rdp"]) &&
                    results[2].Error is { Length: > 0 } && !File.Exists(Path.Combine(folder.FullName, "Bad.rdp")),
                $"Each connection gets its own file, a taken name gets a number, and one that can't be written is reported: " +
                string.Join(", ", results.Select(result => Path.GetFileName(result.Path) ?? result.Error)));
            var written = results.Where(result => result.Path is not null).ToArray();
            Require(written.All(result => File.ReadAllBytes(result.Path!) is [0xFF, 0xFE, ..] bytes &&
                                          Encoding.Unicode.GetString(bytes[2..]) == RdpFileExport.Content(result.Profile)),
                "Files are UTF-16 LE with a byte order mark, as Remote Desktop Connection writes them.");

            var back = RdpFileImport.ReadAll(written.Select(result => result.Path!).ToArray(), []);
            Require(back.Zip(written).All(pair => pair.First.Profile is { } profile &&
                                                  profile.Host == pair.Second.Profile.Host && profile.Port == pair.Second.Profile.Port &&
                                                  profile.Username == pair.Second.Profile.Username &&
                                                  Equals(profile.Gateway, pair.Second.Profile.Gateway)),
                "RDCM's import reads every file back to the same computer, port, user name and RD Gateway: " +
                string.Join(", ", back.Select(result => result.SkipReason ?? result.Profile!.Address)));
            Require(back[0].Profile!.Name == "Web 1 (2)" && back[1].Profile!.Name == "Gate_ east_1",
                "The import names each connection after its file.");

            var missing = RdpFileExport.Export(Path.Combine(folder.FullName, "missing"), [Web]);
            Require(missing is [{ Path: null, Error: "The file couldn't be written." }],
                "A folder that isn't there is reported, not thrown.");
            Require(Directory.GetFiles(folder.FullName).Length == 5, "Nothing else is left in the folder.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    public static void Desktop()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-a10-desktop-");
        var profiles = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
        profiles.Save([Web.Copy(), Gated.Copy(), Again.Copy(), new ConnectionProfile { Name = "Tabbed", Host = "tab.example.test", Username = "a\tb" }]);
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
            var status = (TextBlock)window.FindName("StatusText");
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });

            var target = Directory.CreateDirectory(Path.Combine(folder.FullName, "files")).FullName;
            next = target;
            GroupTreeChecks.Drive(window, command.Execute, dialog =>
            {
                var export = GroupTreeChecks.Expect<ExportDialog>(dialog);
                var option = (RadioButton)export.FindName("RdpOption");
                Require(Equals(option.Content, "_Remote Desktop files (.rdp)") &&
                        System.Windows.Automation.AutomationProperties.GetHelpText(option).Contains("Never a password", StringComparison.Ordinal),
                    "The .rdp format is offered with its access key and says it never has a password.");
                option.IsChecked = true;
                Require(AccessibilityAuditChecks.Audit(export) is { Length: 0 }, "The dialog passes the audit with the new format.");
                GroupTreeChecks.Click(export, "ExportButton");
            }, dialog =>
            {
                // A user name with a tab is allowed in a connection, but not in an .rdp file: that connection is named.
                var message = GroupTreeChecks.Expect<ChoiceDialog>(dialog);
                var text = string.Join(" ", Texts(message));
                Require(message.Title == "Some files weren't written" && text.Contains("Tabbed: ", StringComparison.Ordinal),
                    $"A partial export names each connection without a file ({message.Title}: {text}).");
                message.Close();
            });
            var files = Directory.GetFiles(target).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray();
            Require(asked.SequenceEqual([ExportFormat.Rdp]) &&
                    files.SequenceEqual(["Gate_ east_1.rdp", "Web 1 (2).rdp", "Web 1.rdp"]) &&
                    status.Text == $"Exported 3 of 4 connections as .rdp files to {target}",
                $"The other connections become .rdp files in the chosen folder ({string.Join(", ", files)}; {status.Text}).");

            // RDCM's recovery points are its own data: no export goes there.
            next = Path.Combine(profiles.RecoveryFolder, "export");
            GroupTreeChecks.Drive(window, command.Execute,
                dialog =>
                {
                    var export = GroupTreeChecks.Expect<ExportDialog>(dialog);
                    ((RadioButton)export.FindName("RdpOption")).IsChecked = true;
                    GroupTreeChecks.Click(export, "ExportButton");
                },
                dialog =>
                {
                    var message = GroupTreeChecks.Expect<ChoiceDialog>(dialog);
                    Require(message.Title == "Export unavailable", $"RDCM's own folder is refused, not '{message.Title}'.");
                    message.Close();
                });
            Require(!Directory.Exists(next), "Nothing is written into RDCM's own folders.");
        }
        finally
        {
            window.Close();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            folder.Delete(recursive: true);
        }
    }

    private static IEnumerable<string> Texts(DependencyObject root)
    {
        if (root is TextBlock block) yield return block.Text;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var text in Texts(child)) yield return text;
    }

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (InvalidDataException)
        {
            return true;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"RDP export check failed: {message}");
    }
}
