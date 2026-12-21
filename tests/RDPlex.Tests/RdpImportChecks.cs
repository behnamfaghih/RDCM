using System.Diagnostics;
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
using System.Windows.Input;
using System.Windows.Threading;
using RDCM;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;

/// <summary>TD-02 / S2 (A1a): .rdp files are parsed as inert, synthetic data. No fixture names a real host.</summary>
internal static class RdpImportChecks
{
    // A synthetic stand-in for an encrypted password blob. It must never leave the parser.
    private const string PasswordBlob = "01000000D08C9DDF0115D1118C7A00C04FC297EB0100000052DC1CAFE5EC12E7A11CEB10BF00D5";
    private const string PasswordTail = "5EC12E7A11CEB10BF00D5";

    public static void RunAll(Action<string, Action> run)
    {
        run("rdp import: the TD-02 allowlist maps address, port, username and domain from UTF-16 LE/BE and UTF-8 with or without BOM",
            Allowlist);
        run("rdp import: gateway, load balancing, KDC proxy, RemoteApp, shell, conflicts, ports, encodings and sizes are skipped with their reason",
            SkippedCategories);
        run("rdp import: malformed lines and unknown settings are ignored and counted; sign-in, local resource, display and signing settings are listed, never applied",
            IgnoredAndNotApplied);
        run("rdp import: password 51 bytes never reach a profile, review row, summary, saved file, recovery point or trace", PasswordNeverLeaks);
        run("rdp import: names come from safe file names and stay unique against saved profiles and the rest of the batch", SafeUniqueNames);
        run("rdp import: folders, other files and more than 1,000 files are skipped with a reason, without reading the excess", FileSelection);
        run("rdp import: 1,000 files reach a keyboard-navigable, named review in 2 s or less; Cancel leaves every file byte-identical; Apply saves a recovery point first",
            ThousandFilesReviewCancelApply);
    }

    /// <summary>Desktop check: dropping files on the main window starts the same review and apply flow.</summary>
    public static void DropOnWindow() => WithStore((store, directory) =>
    {
        var kept = new ConnectionProfile { Name = "Existing server", Host = "existing.example.test" };
        store.Save([kept]);
        var paths = new[]
        {
            WriteRdp(directory, "drop-web.rdp", Mstsc("web.example.test:3390", @"LAB\ops"), Encoding.Unicode),
            WriteRdp(directory, "drop-gateway.rdp", Mstsc("app.example.test", "", "gatewayhostname:s:gw.example.test"), Encoding.Unicode)
        };
        var before = Snapshot(paths);
        var storeBefore = File.ReadAllBytes(store.FilePath);
        var settings = new AppSettingsStore(Path.Combine(directory, "settings.json"));
        var window = new MainWindow(store, settings) { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            var over = DragArgs(window, paths, UIElement.DragOverEvent);
            window.RaiseEvent(over);
            Check(over.Handled && over.Effects == System.Windows.DragDropEffects.Copy, "Dragging files over the window should offer Copy.");

            DropAndReview(window, paths, approve: false);
            Check(window.Profiles.Count == 1 && File.ReadAllBytes(store.FilePath).SequenceEqual(storeBefore) &&
                store.GetRecoveryPoints().Count == 0, "Cancel after a drop must not change the inventory.");
            Check(Unchanged(paths, before), "Cancel after a drop must leave the dropped files byte-identical.");

            DropAndReview(window, paths, approve: true);
            var added = window.Profiles.SingleOrDefault(profile => profile.Name == "drop-web");
            Check(window.Profiles.Count == 2 && added is { Host: "web.example.test", Port: 3390, Username: @"LAB\ops" },
                "Apply after a drop should add the reviewed profile.");
            var point = store.GetRecoveryPoints().Single();
            Check(store.ReadRecoveryPoint(point).Single().Id == kept.Id, "The recovery point should hold the inventory before the import.");
            Check(new ProfileStore(store.FilePath).Load().Count == 2 && Unchanged(paths, before),
                "Apply should save the inventory and leave the dropped files byte-identical.");
        }
        finally
        {
            window.Close();
        }
    });

    private static void Allowlist()
    {
        var mstsc = Parse("Web 01.rdp", Mstsc("web01.example.test", @"EXAMPLE\ops"), Encoding.Unicode);
        Check(mstsc.Profile is { Name: "Web 01", Host: "web01.example.test", Port: 3389, Username: @"EXAMPLE\ops", Group: "General", Notes: "" } &&
            mstsc.Profile.LocalResources is null && mstsc.SkipReason is null, "The mstsc-style UTF-16 LE file should map the allowlist.");

        var bigEndian = Parse("be.rdp", Mstsc("be.example.test:3391", "ops"), Encoding.BigEndianUnicode);
        Check(bigEndian.Profile is { Host: "be.example.test", Port: 3391, Username: "ops" }, "UTF-16 BE with a BOM should decode.");

        var ipv6 = Parse("v6.rdp", "full address:s:[fd00::5]:3390\r\nusername:s:ops\r\ndomain:s:LAB\r\n", Utf8(bom: false));
        Check(ipv6.Profile is { Host: "fd00::5", Port: 3390, Username: @"LAB\ops" }, "Bracketed IPv6 with a port and domain should map.");

        var serverPort = Parse("port.rdp", "full address:s:10.0.0.7\nserver port:i:3392\n", Utf8(bom: true));
        Check(serverPort.Profile is { Host: "10.0.0.7", Port: 3392 }, "server port should apply when full address has no port.");

        var samePort = Parse("same.rdp", "full address:s:same.example.test:3393\nserver port:i:3393\n", Utf8(bom: false));
        Check(samePort.Profile is { Port: 3393 }, "Matching ports in both settings should be accepted.");

        var bareV6 = Parse("bare.rdp", "Full Address:S:fd00::7\nUSERNAME:s:ops@lab.example.test\nDomain:s:LAB\n", Utf8(bom: false));
        Check(bareV6.Profile is { Host: "fd00::7", Port: 3389, Username: "ops@lab.example.test" },
            "Names and types should match case-insensitively; a UPN keeps its own domain.");

        var domainOnly = Parse("domain.rdp", "full address:s:d.example.test\ndomain:s:LAB\n", Utf8(bom: false));
        Check(domainOnly.Profile is { Username: "" }, "A domain without a username should not invent one.");

        var repeated = Parse("repeat.rdp", "full address:s:r.example.test\nfull address:s:r.example.test\n", Utf8(bom: false));
        Check(repeated.Profile is { Host: "r.example.test" }, "The same value repeated is not a conflict.");
    }

    private static void SkippedCategories()
    {
        void Skipped(string body, string reason, string message) =>
            Check(Parse("skip.rdp", body, Utf8(bom: false)) is { Profile: null } result && result.SkipReason == reason, message);

        Skipped(Mstsc("app.example.test", "", "gatewayhostname:s:gw.example.test"), RdpFileImport.RoutingReason, "A configured gateway host skips the file.");
        Skipped("full address:s:app.example.test\ngatewayusagemethod:i:1\n", RdpFileImport.RoutingReason, "Gateway usage method 1 skips the file.");
        Skipped("full address:s:app.example.test\ngatewayusagemethod:i:2\n", RdpFileImport.RoutingReason, "Gateway usage method 2 skips the file.");
        Skipped("full address:s:app.example.test\nloadbalanceinfo:s:tsv://MS Terminal Services Plugin.1.Example\n",
            RdpFileImport.RoutingReason, "Load-balancing information skips the file.");
        Skipped("full address:s:app.example.test\nkdcproxyname:s:kdc.example.test\n", RdpFileImport.RoutingReason, "A KDC proxy skips the file.");
        Skipped("full address:s:app.example.test\nremoteapplicationmode:i:1\nremoteapplicationprogram:s:||example\n",
            RdpFileImport.ExecutionReason, "RemoteApp skips the file.");
        // Each routing setting counts on its own, and an unknown gateway usage method is treated as a gateway.
        Skipped("full address:s:app.example.test\nalternate full address:s:other.example.test\n", RdpFileImport.RoutingReason,
            "A non-empty alternate full address skips the file.");
        Skipped("full address:s:app.example.test\nrdgiskdcproxy:i:1\n", RdpFileImport.RoutingReason, "rdgiskdcproxy:i:1 skips the file.");
        Skipped("full address:s:app.example.test\ngatewayusagemethod:i:3\n", RdpFileImport.RoutingReason, "Gateway usage method 3 skips the file.");
        Skipped("full address:s:app.example.test\ngatewayusagemethod:i:7\n", RdpFileImport.RoutingReason, "An unknown gateway usage method skips the file.");
        Skipped("full address:s:app.example.test\ngatewaybrokeringtype:i:1\n", RdpFileImport.RoutingReason, "Gateway brokering skips the file.");
        Skipped("full address:s:app.example.test\nuse redirection server name:i:1\n", RdpFileImport.RoutingReason,
            "A redirection server name skips the file.");
        Skipped("full address:s:app.example.test\ngatewayhostname:gw.example.test\n", RdpFileImport.RoutingReason,
            "A gateway line without a type is still a gateway.");
        Skipped(Mstsc("app.example.test", "ops", "alternate full address:s:other.example.test"), RdpFileImport.RoutingReason,
            "An alternate address in an mstsc-style file skips it.");
        // Each RemoteApp or shell setting counts without remoteapplicationmode, and even when the mode is 0.
        foreach (var setting in new[]
                 {
                     "remoteapplicationprogram:s:||example", "remoteapplicationname:s:Example", "remoteapplicationcmdline:s:/x",
                     "remoteapplicationfile:s:C:\\Example\\a.txt", "remoteapplicationicon:s:C:\\Example\\a.ico",
                     "remoteapplicationexpandcmdline:i:1", "remoteapplicationexpandworkingdir:i:1", "disableremoteappcapscheck:i:1",
                     "remoteapplicationfutureoption:s:value", "remoteapplicationmode:i:0\nremoteapplicationprogram:s:||example",
                     "remoteapplicationprogram:||example"
                 })
        {
            Skipped($"full address:s:app.example.test\n{setting}\n", RdpFileImport.ExecutionReason, $"'{setting}' alone skips the file.");
        }
        // A lone CR or another line or control character is ambiguous, wherever it is.
        foreach (var body in new[]
                 {
                     "full address:s:app.example.test\nscreen mode id:i:2\rgatewayhostname:s:gw.example.test\n",
                     "full address:s:app.example.test\r\nsmart sizing:i:1\rgatewayusagemethod:i:1\r\n",
                     "screen mode id:i:2\rfull address:s:app.example.test\n",
                     "full address:s:app.example.test\r",
                     "full address:s:app.example.test\nscreen mode id:i:2\u0085gatewayhostname:s:gw.example.test\n",
                     "full address:s:app.example.test\nscreen mode id:i:2\u2028gatewayhostname:s:gw.example.test\n",
                     "full address:s:app.example.test\nscreen mode id:i:2\u000Bgatewayhostname:s:gw.example.test\n"
                 })
        {
            Skipped(body, RdpFileImport.LineBreakReason, "A stray line break or control character skips the file.");
            Check(Parse("skip.rdp", body, Encoding.Unicode).SkipReason == RdpFileImport.LineBreakReason,
                "A stray line break is skipped in UTF-16 too.");
        }
        var inactive = Parse("inactive.rdp", "full address:s:app.example.test\r\nalternate full address:s:\r\nrdgiskdcproxy:i:0\r\n" +
            "gatewayusagemethod:i:0\r\ngatewayprofileusagemethod:i:1\r\ngatewaycredentialssource:i:0\r\nremoteapplicationmode:i:0\r\n" +
            "remoteapplicationprogram:s:\r\ndisableremoteappcapscheck:i:0\r\nalternate shell:s:\r\n\tusername:s:ops\r\n", Utf8(bom: false));
        Check(inactive.Profile is { Host: "app.example.test", Username: "ops" }, "Empty or zero routing and execution settings are not active.");
        Skipped("full address:s:app.example.test\nalternate shell:s:C:\\Example\\tool.exe\n", RdpFileImport.ExecutionReason, "An alternate shell skips the file.");
        Skipped("full address:s:app.example.test\nshell working directory:s:C:\\Example\n", RdpFileImport.ExecutionReason, "A shell working directory skips the file.");
        Skipped("full address:s:one.example.test\nfull address:s:two.example.test\n", "The file has conflicting values for full address.",
            "Conflicting addresses skip the file and name the setting.");
        Skipped("full address:s:u.example.test\nusername:s:a\nUsername:s:b\n", "The file has conflicting values for username.",
            "Conflicting usernames skip the file.");
        Skipped("full address:s:p.example.test:3390\nserver port:i:3391\n", RdpFileImport.PortConflictReason, "Differing ports skip the file.");
        Skipped("full address:s:p.example.test\nserver port:i:70000\n", RdpFileImport.InvalidPortReason, "An out-of-range server port skips the file.");
        Skipped("full address:s:p.example.test:0\n", RdpFileImport.InvalidAddressReason, "Port 0 in full address skips the file.");
        Skipped("full address:s:rdp://p.example.test\n", RdpFileImport.InvalidAddressReason, "A URL is not an address.");
        Skipped("full address:s:not a host\n", RdpFileImport.InvalidAddressReason, "Spaces are not valid in an address.");
        Skipped("full address:s:[fd00::5\n", RdpFileImport.InvalidAddressReason, "An unclosed IPv6 bracket is invalid.");
        Skipped("screen mode id:i:2\n", RdpFileImport.NoAddressReason, "A file without full address is skipped.");
        Skipped("full address:i:5\n", RdpFileImport.NoAddressReason, "full address with the wrong type is not an address.");
        Skipped("", RdpFileImport.NoAddressReason, "An empty file is skipped.");
        Skipped("full address:s:u.example.test\nusername:s:" + new string('u', 300) + "\n", RdpFileImport.InvalidUserReason,
            "An over-long username skips the file.");
        Skipped("full address:s:u.example.test\nusername:s:ops\u202E\n", RdpFileImport.InvalidUserReason,
            "A username with invisible formatting characters skips the file.");

        Check(RdpFileImport.Parse("bad.rdp", [0x66, 0x75, 0xC3, 0x28, 0x0A]).SkipReason == RdpFileImport.NotTextReason,
            "Invalid UTF-8 without a BOM is not text RDPlex can read.");
        Check(RdpFileImport.Parse("nobom.rdp", Encoding.Unicode.GetBytes("full address:s:x.example.test\r\n")).SkipReason == RdpFileImport.NotTextReason,
            "UTF-16 without a BOM is not text RDPlex can read.");
        Check(RdpFileImport.Parse("odd.rdp", [0xFF, 0xFE, 0x66, 0x00, 0x75]).SkipReason == RdpFileImport.NotTextReason,
            "A truncated UTF-16 file is not text RDPlex can read.");
        Check(RdpFileImport.Parse("big.rdp", new byte[RdpFileImport.MaxFileBytes + 1]).SkipReason == RdpFileImport.TooLargeReason,
            "Files over 1 MiB are skipped.");
    }

    private static void IgnoredAndNotApplied()
    {
        var body = "garbage line\r\nname only:\r\n:s:\r\nunknown setting:s:value\r\nfull address:s:m.example.test\r\n" +
                   "server port:s:3390\r\nsignature:s:AQABAAEAAAA=\r\nsignscope:s:Full Address\r\n\r\n";
        var result = Parse("Malformed.rdp", body, Utf8(bom: false));
        Check(result.Profile is { Host: "m.example.test", Port: 3389 } && result.Signed,
            "Malformed lines are ignored; a server port with the wrong type is not applied.");
        Check(result.IgnoredCount == 5, $"Expected 5 ignored lines, found {result.IgnoredCount}.");
        Check(result.NotApplied.Count == 0, "No sign-in, local resource or display setting was present.");

        var mstsc = Parse("full.rdp", Mstsc("f.example.test", "ops"), Encoding.Unicode);
        Check(mstsc.NotApplied.SequenceEqual(["sign-in and authentication", "local resources", "display"]),
            "Sign-in, local resource and display settings are listed in a fixed order.");

        var plan = ProfileChangePlan.ImportRdp([], [mstsc, result]);
        Check(plan.CanApply && plan.Rows.All(row => row.Action == "Add"), "Both files should be added.");
        Check(plan.Rows[0].Reason.Contains("Not applied, RDPlex keeps its own settings: sign-in and authentication, local resources, display.") &&
            plan.Rows[1].Reason.Contains("signature isn't checked") && plan.Rows[1].Reason.Contains("5 other setting(s) ignored."),
            "The review lists what isn't applied, the unverified signature and the ignored count.");
        Check(plan.Summary.Contains("never applied") && plan.After.All(profile => profile.LocalResources is null),
            "Imported profiles keep RDPlex's own resource defaults.");
    }

    private static void PasswordNeverLeaks() => WithStore((store, directory) =>
    {
        var trace = new StringWriter();
        var listener = new TextWriterTraceListener(trace);
        Trace.Listeners.Add(listener);
        try
        {
            var paths = new[]
            {
                WriteRdp(directory, "secret.rdp", Mstsc("s.example.test", "ops", $"password 51:b:{PasswordBlob}"), Encoding.Unicode),
                WriteRdp(directory, "secret-skipped.rdp", Mstsc("s2.example.test", "ops",
                    $"password 51:b:{PasswordBlob}\r\ngatewayhostname:s:gw.example.test"), Encoding.UTF8),
                WriteRdp(directory, "secret-malformed.rdp", $"Password 51 {PasswordBlob}\nfull address:s:s3.example.test\n", Encoding.UTF8)
            };
            var plan = store.PreviewRdpImport(store.Load(), paths);
            Check(plan.Rows.Select(row => row.Action).SequenceEqual(["Add", "Skip", "Add"]), "Unexpected password fixture rows.");
            Check(plan.Rows[0].Reason.Contains("A saved password was discarded unread.") &&
                plan.Rows[2].Reason.Contains("A saved password was discarded unread."), "The review should say the password was discarded.");
            store.Apply(plan);
            listener.Flush();

            var texts = plan.Rows.SelectMany(row => new[] { row.Profile, row.Action, row.Reason, row.AccessibleName })
                .Append(plan.Summary)
                .Append(JsonSerializer.Serialize(plan.After))
                .Append(File.ReadAllText(store.FilePath))
                .Concat(store.GetRecoveryPoints().Select(point => File.ReadAllText(point.FilePath)))
                .Concat(Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories).Select(path => File.ReadAllText(path)))
                .Append(trace.ToString())
                .ToList();
            foreach (var text in texts)
            {
                Check(!text.Contains(PasswordTail, StringComparison.OrdinalIgnoreCase) &&
                      !text.Contains("password 51", StringComparison.OrdinalIgnoreCase),
                    "Password bytes or the setting reached saved data, the review or the trace.");
            }
            var parsed = RdpFileImport.Parse("p.rdp", Encoding.UTF8.GetBytes($"full address:s:p.example.test\npassword 51:b:{PasswordBlob}\n"));
            Check(parsed.PasswordDiscarded && parsed.IgnoredCount == 0 &&
                  typeof(ConnectionProfile).GetProperties().All(property => !property.Name.Contains("pass", StringComparison.OrdinalIgnoreCase)),
                "The password line is discarded, not counted as an ignored setting, and profiles have no password member.");
        }
        finally
        {
            Trace.Listeners.Remove(listener);
            listener.Dispose();
        }
    });

    private static void SafeUniqueNames() => WithStore((store, directory) =>
    {
        store.Save([new ConnectionProfile { Name = "web", Host = "saved.example.test" }]);
        var first = Directory.CreateDirectory(Path.Combine(directory, "a")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(directory, "b")).FullName;
        var paths = new[]
        {
            WriteRdp(first, "Web.rdp", "full address:s:w1.example.test\n", Encoding.UTF8),
            WriteRdp(second, "WEB.rdp", "full address:s:w2.example.test\n", Encoding.UTF8),
            WriteRdp(directory, "inv\u202Eoice.rdp", "full address:s:w3.example.test\n", Encoding.UTF8),
            WriteRdp(directory, "  .rdp", "full address:s:w4.example.test\n", Encoding.UTF8)
        };
        var before = File.ReadAllBytes(store.FilePath);
        var plan = store.PreviewRdpImport(store.Load(), paths);
        var names = plan.After.Skip(1).Select(profile => profile.Name).ToArray();
        Check(names.SequenceEqual(["Web (copy)", "WEB (copy 2)", "invoice", "Imported connection"]),
            $"Unexpected proposed names: {string.Join(" | ", names)}");
        Check(plan.Rows[0].Reason.Contains("because “Web” is already in use") && !plan.Rows.Any(row => row.AccessibleName.Contains('\u202E')),
            "The review explains a renamed row and never shows invisible formatting characters.");
        Check(plan.After.Select(profile => profile.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == plan.After.Count,
            "Every proposed name must be unique.");
        Check(File.ReadAllBytes(store.FilePath).SequenceEqual(before) && store.GetRecoveryPoints().Count == 0, "Previewing must not write.");

        var longName = RdpFileImport.Parse(new string('n', 200) + ".rdp", Encoding.UTF8.GetBytes("full address:s:l.example.test\n"));
        Check(longName.Profile!.Name.Length == 128, "Long file names are shortened to 128 characters.");
    });

    private static void FileSelection() => WithStore((store, directory) =>
    {
        var folder = Directory.CreateDirectory(Path.Combine(directory, "folder.rdp")).FullName;
        var other = Path.Combine(directory, "notes.txt");
        File.WriteAllText(other, "full address:s:t.example.test\n");
        var missing = Path.Combine(directory, "missing.rdp");
        var results = RdpFileImport.ReadAll([folder, other, missing], []);
        Check(results.Select(result => result.SkipReason).SequenceEqual(
                [RdpFileImport.FolderReason, RdpFileImport.NotRdpReason, RdpFileImport.UnreadableReason]),
            "Folders, other files and unreadable files are skipped with their reason.");

        var valid = WriteRdp(directory, "one.rdp", "full address:s:o.example.test\n", Encoding.UTF8);
        var many = Enumerable.Repeat(valid, RdpFileImport.MaxFiles).Append(missing).ToArray();
        var read = RdpFileImport.ReadAll(many, []);
        var plan = ProfileChangePlan.ImportRdp([], read);
        Check(plan.Rows.Count == RdpFileImport.MaxFiles + 1 && plan.Rows[^1].Reason == RdpFileImport.TooManyReason,
            "File 1,001 is skipped as over the limit, not read.");
        Check(read.Select(result => result.Profile?.Name).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Count() == RdpFileImport.MaxFiles,
            "The same file chosen repeatedly gets distinct names.");
        // S3 (A2): the repeats are exact duplicates of the first row, so they default to Skip and can be added as copies.
        Check(plan.After.Count == 1 && plan.Rows.Skip(1).Take(RdpFileImport.MaxFiles - 1)
                .All(row => row is { Action: "Skip", Choice: ImportChoice.Skip } && row.Reason.StartsWith("Already in this import as “one”", StringComparison.Ordinal)),
            "Repeats of the same file default to Skip — already in this import.");

        var jsonFolder = Directory.CreateDirectory(Path.Combine(directory, "folder.json")).FullName;
        Check(RdpFileImport.IsJsonExportSelection([Path.Combine(directory, "export.json")]) &&
              RdpFileImport.IsJsonExportSelection([Path.Combine(directory, "EXPORT.JSON")]),
            "A single .json file keeps the 1.5.3 JSON import route.");
        string[][] selections =
        [
            [Path.Combine(directory, "servers.rdg")], [other], [valid], [Path.Combine(directory, "export")],
            [jsonFolder], [Path.Combine(directory, "a.json"), Path.Combine(directory, "b.json")], []
        ];
        foreach (var selection in selections)
        {
            Check(!RdpFileImport.IsJsonExportSelection(selection),
                $"Only one .json file takes the JSON route, not {string.Join(", ", selection.Select(Path.GetFileName))}.");
        }
    });

    /// <summary>
    /// Desktop check: a lone unsupported file goes through the shared entry point to the review with its reason, and a
    /// lone .rdg file (A1b) opens the same review with its servers.
    /// </summary>
    public static void LoneFilesOnWindow() => WithStore((store, directory) =>
    {
        store.Save([new ConnectionProfile { Name = "Existing server", Host = "existing.example.test" }]);
        var rdg = Path.Combine(directory, "servers.rdg");
        File.WriteAllText(rdg, "<?xml version=\"1.0\"?><RDCMan schemaVersion=\"3\"><file><server><properties>" +
            "<name>rdg.example.test</name></properties></server></file></RDCMan>");
        var text = Path.Combine(directory, "export.txt");
        File.WriteAllText(text, """[{"Name":"Text server","Host":"text.example.test"}]""");
        var stray = WriteRdp(directory, "stray.rdp", "full address:s:app.example.test\nscreen mode id:i:2\rgatewayhostname:s:gw.example.test\n",
            Encoding.UTF8);
        var json = Path.Combine(directory, "export.json");
        File.WriteAllText(json, """[{"Name":"Json server","Host":"json.example.test"}]""");
        var paths = new[] { rdg, text, stray, json };
        var before = Snapshot(paths);
        var storeBefore = File.ReadAllBytes(store.FilePath);
        var settings = new AppSettingsStore(Path.Combine(directory, "settings.json"));
        var window = new MainWindow(store, settings) { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            var rdgPlan = ReviewFromWindow(window, () => window.ImportFiles([rdg]));
            Check(rdgPlan.CanApply && rdgPlan.Rows is [{ Action: "Add" } added] && added.Profile == "rdg.example.test" &&
                  rdgPlan.After.Any(profile => profile is { Host: "rdg.example.test", Group: "servers", Port: 3389 }),
                "A lone .rdg file should open the review with its server in a group named after the file.");
            foreach (var (path, reason) in new[] { (text, RdpFileImport.NotRdpReason), (stray, RdpFileImport.LineBreakReason) })
            {
                var plan = ReviewFromWindow(window, () => window.ImportFiles([path]));
                Check(!plan.CanApply && plan.Rows.Count == 1 && plan.Rows[0].Action == "Skip" && plan.Rows[0].Reason == reason,
                    $"A lone {Path.GetFileName(path)} should open the review skipped with its reason.");
            }
            var jsonPlan = ReviewFromWindow(window, () => window.ImportFiles([json]));
            Check(jsonPlan.CanApply && jsonPlan.After.Any(profile => profile is { Name: "Json server", Host: "json.example.test" }),
                "A lone .json export still takes the RDPlex JSON import route.");
            Check(window.Profiles.Count == 1 && File.ReadAllBytes(store.FilePath).SequenceEqual(storeBefore) &&
                store.GetRecoveryPoints().Count == 0 && Unchanged(paths, before),
                "Cancelling each review leaves the inventory and every selected file unchanged.");
        }
        finally
        {
            window.Close();
        }
    });

    // Runs an import from the window, records the review it opens, and cancels it.
    private static ProfileChangePlan ReviewFromWindow(MainWindow owner, Action start)
    {
        ProfileChangePlan? seen = null;
        ExceptionDispatchInfo? failure = null;
        var interaction = owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var modal = Application.Current.Windows.OfType<Window>().FirstOrDefault(window => window.Owner == owner && window.IsVisible);
            try
            {
                Check(modal is ProfileReviewDialog { Plan: not null }, $"Expected the import review, found {modal?.GetType().Name ?? "no window"}.");
                var review = (ProfileReviewDialog)modal!;
                seen = review.Plan;
                ((IInvokeProvider)new ButtonAutomationPeer((Button)review.FindName("CancelButton"))).Invoke();
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
                modal?.Close();
            }
        });
        start();
        owner.Dispatcher.Invoke(() => { }, DispatcherPriority.SystemIdle);
        interaction.Abort();
        failure?.Throw();
        return seen ?? throw new InvalidOperationException("The import review did not open.");
    }

    private static void ThousandFilesReviewCancelApply()
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                WithStore((store, directory) =>
                {
                    var kept = new ConnectionProfile { Name = "Existing", Host = "existing.example.test" };
                    store.Save([kept]);
                    var paths = Enumerable.Range(0, RdpFileImport.MaxFiles).Select(index =>
                        WriteRdp(directory, $"server-{index:D4}.rdp", Mstsc($"server-{index:D4}.example.test", @"LAB\ops",
                            $"password 51:b:{PasswordBlob}"), Encoding.Unicode)).ToArray();
                    var before = Snapshot(paths);
                    var storeBefore = File.ReadAllBytes(store.FilePath);

                    var timer = Stopwatch.StartNew();
                    var plan = store.PreviewRdpImport(store.Load(), paths);
                    var elapsed = Review(new ProfileReviewDialog(plan), approve: false, timer);
                    Check(elapsed <= TimeSpan.FromSeconds(2), $"1,000 files took {elapsed.TotalMilliseconds:F0} ms to reach the review.");
                    Check(plan.Rows.Count == RdpFileImport.MaxFiles && plan.Rows.All(row => row.Action == "Add"), "All 1,000 files should be added.");
                    Check(File.ReadAllBytes(store.FilePath).SequenceEqual(storeBefore) && store.GetRecoveryPoints().Count == 0,
                        "Cancel must not write the inventory or a recovery point.");
                    Check(Unchanged(paths, before), "Cancel must leave every selected file byte-identical.");

                    Review(new ProfileReviewDialog(plan), approve: true, Stopwatch.StartNew());
                    var point = store.Apply(plan);
                    Check(store.ReadRecoveryPoint(point).Single().Id == kept.Id, "Apply saves the prior inventory as a recovery point first.");
                    Check(store.Load().Count == RdpFileImport.MaxFiles + 1 && Unchanged(paths, before),
                        "Apply saves the import and leaves the selected files byte-identical.");
                });
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    // Shows the review, checks the rows are named and reachable with the arrow keys, then cancels or applies.
    private static TimeSpan Review(ProfileReviewDialog dialog, bool approve, Stopwatch timer)
    {
        ExceptionDispatchInfo? failure = null;
        var elapsed = TimeSpan.Zero;
        dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            try
            {
                elapsed = timer.Elapsed;
                var apply = (Button)dialog.FindName("ApplyButton");
                var cancel = (Button)dialog.FindName("CancelButton");
                var list = (ListBox)dialog.FindName("ChangeRows");
                Check(apply.IsEnabled && !apply.IsDefault && cancel.IsCancel && FocusManager.GetFocusedElement(dialog) == cancel,
                    "Cancel should have focus and Apply must not be the default button.");
                Check(KeyboardNavigation.GetTabNavigation(list) == KeyboardNavigationMode.Once &&
                    AutomationProperties.GetName(list) == "Connection changes", "The row list is one named tab stop.");
                dialog.Activate();
                list.SelectedIndex = 0;
                list.UpdateLayout();
                var first = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                first.Focus();
                Check(AutomationProperties.GetName(first) == dialog.Plan!.Rows[0].AccessibleName &&
                    UIElementAutomationPeer.CreatePeerForElement(first).GetName() == dialog.Plan.Rows[0].AccessibleName,
                    "Narrator reads the row's profile, action and reason.");
                first.RaiseEvent(new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(first)!, 0, Key.Down)
                    { RoutedEvent = Keyboard.KeyDownEvent });
                list.UpdateLayout();
                Check(list.SelectedIndex == 1, "Down arrow moves to the next row.");
                ((IInvokeProvider)new ButtonAutomationPeer(approve ? apply : cancel)).Invoke();
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
                dialog.Close();
            }
        });
        var result = dialog.ShowDialog();
        failure?.Throw();
        Check(result == approve, "The review result should match the button.");
        return elapsed;
    }

    private static void DropAndReview(MainWindow owner, string[] paths, bool approve)
    {
        var opened = false;
        ExceptionDispatchInfo? failure = null;
        var interaction = owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var modal = Application.Current.Windows.OfType<Window>().FirstOrDefault(window => window.Owner == owner && window.IsVisible);
            try
            {
                Check(modal is ProfileReviewDialog { Plan: { CanApply: true } plan } &&
                    plan.Rows.Select(row => row.Action).SequenceEqual(["Add", "Skip"]) &&
                    plan.Rows[1].Reason == RdpFileImport.RoutingReason, "The drop should open the .rdp review.");
                opened = true;
                var button = (Button)modal!.FindName(approve ? "ApplyButton" : "CancelButton");
                ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
                modal?.Close();
            }
        });
        var drop = DragArgs(owner, paths, UIElement.DropEvent);
        owner.RaiseEvent(drop);
        Check(drop.Handled, "The window should accept dropped files.");
        // The review starts after the drop returns; wait until it has been shown and closed.
        owner.Dispatcher.Invoke(() => { }, DispatcherPriority.SystemIdle);
        interaction.Abort();
        failure?.Throw();
        Check(opened, "Dropping files should open the review.");
    }

    // WPF creates drag arguments only during a real OLE drag, so the check builds them the same way.
    private static System.Windows.DragEventArgs DragArgs(DependencyObject target, string[] paths, RoutedEvent routedEvent) =>
        DragArgs(target, new System.Windows.DataObject(System.Windows.DataFormats.FileDrop, paths), routedEvent);

    internal static System.Windows.DragEventArgs DragArgs(DependencyObject target, System.Windows.IDataObject data, RoutedEvent routedEvent)
    {
        var constructor = typeof(System.Windows.DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single(item => item.GetParameters().FirstOrDefault()?.ParameterType == typeof(System.Windows.IDataObject));
        var arguments = constructor.GetParameters().Select(parameter => parameter.ParameterType switch
        {
            var type when type == typeof(System.Windows.IDataObject) => (object)data,
            var type when type == typeof(DragDropKeyStates) => DragDropKeyStates.None,
            var type when type == typeof(System.Windows.DragDropEffects) => System.Windows.DragDropEffects.Copy,
            var type when type == typeof(DependencyObject) => target,
            var type when type == typeof(System.Windows.Point) => new System.Windows.Point(10, 10),
            var type => throw new InvalidOperationException($"Unexpected drag argument {type.Name}.")
        }).ToArray();
        var args = (System.Windows.DragEventArgs)constructor.Invoke(arguments);
        args.RoutedEvent = routedEvent;
        return args;
    }

    private static readonly string[] MstscLines =
    [
        "screen mode id:i:2", "use multimon:i:0", "desktopwidth:i:1920", "desktopheight:i:1080", "session bpp:i:32",
        "winposstr:s:0,1,0,0,800,600", "compression:i:1", "keyboardhook:i:2", "audiocapturemode:i:0", "videoplaybackmode:i:1",
        "connection type:i:7", "networkautodetect:i:1", "bandwidthautodetect:i:1", "displayconnectionbar:i:1",
        "enableworkspacereconnect:i:0", "disable wallpaper:i:0", "allow font smoothing:i:0", "allow desktop composition:i:0",
        "disable full window drag:i:1", "disable menu anims:i:1", "disable themes:i:0", "disable cursor setting:i:0",
        "bitmapcachepersistenable:i:1", "audiomode:i:0", "redirectprinters:i:1",
        "redirectlocation:i:0", "redirectcomports:i:0", "redirectsmartcards:i:1", "redirectwebauthn:i:1",
        "redirectclipboard:i:1", "redirectposdevices:i:0", "autoreconnection enabled:i:1", "authentication level:i:2",
        "prompt for credentials:i:0", "negotiate security layer:i:1", "remoteapplicationmode:i:0", "alternate shell:s:",
        "shell working directory:s:", "gatewayhostname:s:", "gatewayusagemethod:i:4", "gatewaycredentialssource:i:4",
        "gatewayprofileusagemethod:i:0", "promptcredentialonce:i:0", "gatewaybrokeringtype:i:0",
        "use redirection server name:i:0", "rdgiskdcproxy:i:0", "kdcproxyname:s:", "enablerdsaadauth:i:0",
        "drivestoredirect:s:"
    ];

    // A synthetic file in the layout mstsc saves (fictional hosts, no real export).
    private static string Mstsc(string address, string username, string extra = "") =>
        string.Join("\r\n", MstscLines.Append($"full address:s:{address}").Append($"username:s:{username}").Append(extra)) + "\r\n";

    private static Encoding Utf8(bool bom) => new UTF8Encoding(bom);

    private static RdpFileResult Parse(string fileName, string text, Encoding encoding) =>
        RdpFileImport.Parse(fileName, Bytes(text, encoding));

    private static byte[] Bytes(string text, Encoding encoding) => encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();

    private static string WriteRdp(string directory, string name, string text, Encoding encoding)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, Bytes(text, encoding));
        return path;
    }

    private static (byte[] Data, DateTime Written)[] Snapshot(string[] paths) =>
        paths.Select(path => (File.ReadAllBytes(path), File.GetLastWriteTimeUtc(path))).ToArray();

    private static bool Unchanged(string[] paths, (byte[] Data, DateTime Written)[] before) =>
        paths.Select((path, index) => File.ReadAllBytes(path).SequenceEqual(before[index].Data) &&
            File.GetLastWriteTimeUtc(path) == before[index].Written).All(same => same);

    private static void WithStore(Action<ProfileStore, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("rdcm-rdp-import-");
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

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
