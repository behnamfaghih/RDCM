using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using RDCM;

/// <summary>
/// A1b (TD-03, reopened for 2.3): RDCMan .rdg files are read as inert data. The fixtures in tests/RDPlex.Tests/Fixtures/rdcman
/// are fictional; every malformed or hostile variant is built in memory here. Nothing is resolved or contacted.
/// </summary>
internal static class RdgImportChecks
{
    private static readonly string[] Secrets =
        ["FICTIONAL-RDG-SECRET-0001", "FICTIONAL-RDG-SECRET-0002", "FICTIONAL-RDG-SECRET-0003", "ops.admin", "file.user", "gw.user",
         "CONTOSO", "gw.example.test"];

    public static void RunAll(Action<string, Action> run)
    {
        run("rdg import: nested groups become Parent/Child groups with display names and stored ports; an unstored port or gateway is named in the row; smart and empty groups are listed",
            NestedGroups);
        run("rdg import: passwords and user names never reach a profile, row, summary, saved file, recovery point or trace; gateway, load balancing, programs and VM consoles skip the server",
            CredentialsAndRouting);
        run("rdg import: malformed XML, DTDs, external entities, other formats, conflicts, unclear inheritance and the size, depth, element and server limits are refused with a reason",
            Refused);
        run("rdg import: one import holds at most 1,000 connections across .rdg and .rdp files; a file that would go over is refused whole",
            ConnectionLimitAcrossFiles);
        run("rdg import: the review applies with a recovery point first, mixes with .rdp files, keeps names unique and leaves the .rdg file byte-identical",
            AppliedThroughStore);
        run("rdg import: line and paragraph separators never reach a name or group; a group path over 256 characters keeps the deepest group that fits and says so; a group that differs from a saved one only by case joins it",
            NamesAndGroupPaths);
    }

    private static void NestedGroups()
    {
        var results = RdgFileImport.Parse("nested-groups.rdg", Fixture("nested-groups.rdg"));
        Check(results.Count == 8, $"Expected 7 servers and one file row, found {results.Count} rows.");
        Expect(results[0], "jump01.contoso.example.com", "jump01.contoso.example.com", 3389, "Contoso lab");
        Check(results[0].Note == RdgFileImport.DefaultsNotStoredNote, "A port and gateway the file doesn't store must be named in the row.");
        Expect(results[1], "Print 01", "print01.syd.example.com", 3389, "Contoso lab/Sydney");
        Check(results[1].Note == RdgFileImport.DefaultsNotStoredNote && results[1].NotApplied.SequenceEqual(["connection options"]),
            "A server's own connection settings without a port don't take the group's port: RDPlex uses 3389 and says so.");
        Expect(results[2], "Web 01", "web01.syd.example.com", 3390, "Contoso lab/Sydney/Production");
        Check(results[2].Note == RdgFileImport.GatewayNotStoredNote && results[2].NotApplied.SequenceEqual(["comment"]),
            "A group's stored port is inherited; the unstored gateway is named; the comment is listed.");
        Expect(results[3], "SQL 01", "sql01.syd.example.com", 3391, "Contoso lab/Sydney/Production");
        Check(results[3].NotApplied.SequenceEqual(["connection options"]), "Connect to console is listed, not applied.");
        Expect(results[4], "198.51.100.21", "198.51.100.21", 3390, "Contoso lab/Sydney/Test-Staging");
        Check(results[4].Note == $"{RdgFileImport.GatewayNotStoredNote} {RdgFileImport.GroupRenamedNote}",
            "A group name with a slash keeps one level and says so.");
        Expect(results[5], "File server", "files.mel.example.net", 3389, "Contoso lab/Melbourne");
        Check(results[5].Note == RdgFileImport.DefaultsNotStoredNote &&
              results[5].NotApplied.SequenceEqual(["connection options", "display", "local resources"]),
            "Explicit settings without a port still leave the port to RDCMan's defaults; the rest is listed.");
        Expect(results[6], "Web 01 again", "web01.syd.example.com", 3390, "Contoso lab/Melbourne");
        Check(results[7] is { Profile: null, FromRdg: true, IsInformation: true } && results[7].RowLabel == "nested-groups.rdg" &&
              results[7].SkipReason == "Not imported from this file: 1 smart group and 1 empty group.",
            $"The file row should list what isn't imported, not '{results[7].SkipReason}'.");
        Check(results.All(result => result.FromRdg && !result.PasswordDiscarded && result.Profile?.Username is null or ""),
            "Nothing in this file is a credential.");

        // The same file saved as UTF-16 reads the same.
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(
            Encoding.UTF8.GetString(Fixture("nested-groups.rdg")).TrimStart('\uFEFF').Replace("encoding=\"utf-8\"", "encoding=\"utf-16\""))).ToArray();
        var again = RdgFileImport.Parse("nested-groups.rdg", utf16);
        Check(again.Select(Describe).SequenceEqual(results.Select(Describe)), "A UTF-16 .rdg file must read the same.");

        var plan = ProfileChangePlan.ImportRdp([], results);
        Check(plan.Rows.Select(row => row.Action).SequenceEqual(["Add", "Add", "Add", "Add", "Add", "Add", "Skip", "Skip"]),
            $"Unexpected review actions: {string.Join(", ", plan.Rows.Select(row => row.Action))}.");
        Check(plan.Rows[0].Reason.Contains(RdgFileImport.DefaultsNotStoredNote) && plan.Rows[0].Reason.Contains("“nested-groups.rdg”"),
            "The row names the file and the defaults it can't know.");
        Check(plan.Rows[6].Reason.StartsWith("Already in this import as “Web 01”", StringComparison.Ordinal) &&
              plan.Rows[6].Profile == "Web 01 again (nested-groups.rdg)", "A server listed twice is an exact duplicate, named by server and file.");
        Check(plan.Rows[7].Profile == "nested-groups.rdg", "The file row is labelled with the file.");
        Check(plan.Summary.StartsWith("6 to add · 1 to skip", StringComparison.Ordinal) && plan.Summary.Contains(ProfileChangePlan.RdgImportNote),
            $"The summary counts the duplicate, not the file row, and says what an .rdg import never applies: {plan.Summary}");
    }

    private static void CredentialsAndRouting() => WithStore((store, directory) =>
    {
        var trace = new StringWriter();
        var listener = new TextWriterTraceListener(trace);
        Trace.Listeners.Add(listener);
        try
        {
            var credentials = Copy(directory, "credentials.rdg");
            var routing = Copy(directory, "routing.rdg");
            var plan = store.PreviewRdpImport(store.Load(), [credentials, routing]);
            var rows = plan.Rows.Select(row => (row.Profile, row.Action, row.Reason)).ToList();
            Check(rows.Select(row => row.Action).SequenceEqual(["Add", "Add", "Skip", "Skip", "Add", "Skip", "Skip", "Skip", "Skip", "Add"]),
                $"Unexpected rows: {string.Join(" | ", rows)}.");
            Check(rows[0].Reason.Contains(RdgFileImport.DefaultsNotStoredNote) && rows[1].Reason.Contains(RdgFileImport.PortNotStoredNote) &&
                  !rows[1].Reason.Contains(RdgFileImport.GatewayNotStoredNote), "A stored gateway setting isn't called unstored.");
            Check(rows[0].Reason.Contains("A saved password was discarded unread.") && rows[1].Reason.Contains("A saved password was discarded unread."),
                "Servers under saved sign-in details say the password was discarded.");
            Check(rows[0].Reason.Contains("sign-in and credentials") && rows[1].Reason.Contains("gateway settings") &&
                  !rows[0].Reason.Contains("Username"), "Sign-in and gateway settings are listed; no user name is imported.");
            Check(rows[2].Reason == "Not imported from this file: saved credential profiles and password encryption settings.",
                $"Unexpected credentials file row: {rows[2].Reason}");
            Check(rows[3] == ("gw-app.example.test (routing.rdg)", "Skip", RdgFileImport.GatewayReason), "A file-level gateway skips its servers.");
            Check(rows[4].Reason.Contains("gateway settings"), "A group that turns the gateway off imports its server and lists the setting.");
            Check(rows[5].Reason == RdgFileImport.LoadBalanceReason && rows[6].Reason == RdgFileImport.ProgramReason &&
                  rows[7].Reason == RdgFileImport.GatewayReason, "Load balancing, a start program and an unclear gateway value skip the server.");
            Check(rows[8] == ("VM 01 (routing.rdg)", "Skip", RdgFileImport.VmConsoleReason), "A virtual machine console connection skips the server.");
            Check(rows[9].Reason.Contains("connection options") && rows[9].Reason.Contains("gateway settings"),
                "A server property RDPlex doesn't know is listed, not dropped.");
            store.Apply(plan);
            listener.Flush();
            var saved = store.Load();
            Check(saved.Count == 4 && saved.All(profile => profile.Username.Length == 0) &&
                  saved.Select(profile => profile.Group).SequenceEqual(["Credentials/Servers", "Credentials/Servers", "Routing/Direct", "Routing/Direct"]),
                "Four servers are saved in their groups, without user names.");

            var texts = plan.Rows.SelectMany(row => new[] { row.Profile, row.Action, row.Reason, row.AccessibleName })
                .Append(plan.Summary)
                .Append(JsonSerializer.Serialize(plan.After))
                .Append(File.ReadAllText(store.FilePath))
                .Concat(store.GetRecoveryPoints().Select(point => File.ReadAllText(point.FilePath)))
                .Concat(Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories).Select(path => File.ReadAllText(path)))
                .Append(trace.ToString())
                .ToList();
            foreach (var secret in Secrets)
            {
                Check(texts.All(text => !text.Contains(secret, StringComparison.OrdinalIgnoreCase)), $"{secret} leaked out of the .rdg file.");
            }
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }
    });

    private static void Refused()
    {
        const string Server = "<server><properties><name>s.example.test</name></properties></server>";
        string Doc(string body, string schema = "3") => $"<?xml version=\"1.0\" encoding=\"utf-8\"?><RDCMan schemaVersion=\"{schema}\"><file>{body}</file></RDCMan>";
        void Refuse(string text, string reason, string what) => Single(RdgFileImport.Parse("bad.rdg", Encoding.UTF8.GetBytes(text)), reason, what);

        Refuse("RDCMan servers", RdgFileImport.MalformedReason, "Text that isn't XML");
        Refuse(Doc(Server)[..^20], RdgFileImport.MalformedReason, "A truncated file");
        Refuse("<?xml version=\"1.0\"?><!DOCTYPE RDCMan [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;\">]>" +
               "<RDCMan schemaVersion=\"3\"><file><server><properties><name>&b;.example.test</name></properties></server></file></RDCMan>",
            RdgFileImport.MalformedReason, "A DTD with internal entities");
        var sentinel = Path.Combine(Path.GetTempPath(), $"rdcm-rdg-sentinel-{Guid.NewGuid():N}.txt");
        File.WriteAllText(sentinel, "sentinel.example.test");
        try
        {
            var external = $"<?xml version=\"1.0\"?><!DOCTYPE RDCMan [<!ENTITY x SYSTEM \"{new Uri(sentinel).AbsoluteUri}\">]>" +
                           "<RDCMan schemaVersion=\"3\"><file><server><properties><name>&x;</name></properties></server></file></RDCMan>";
            var results = RdgFileImport.Parse("bad.rdg", Encoding.UTF8.GetBytes(external));
            Single(results, RdgFileImport.MalformedReason, "An external entity");
            Check(results.All(result => result.Profile is null), "An external entity never becomes a host.");
        }
        finally
        {
            File.Delete(sentinel);
        }
        Refuse("<?xml version=\"1.0\"?><Connections><file /></Connections>", RdgFileImport.NotRdcmanReason, "Another XML root");
        Refuse(Doc(Server, "1"), RdgFileImport.SchemaReason("1"), "RDCMan 2.2's format");
        Refuse(Doc(Server).Replace(" schemaVersion=\"3\"", ""), RdgFileImport.SchemaReason("unknown"), "A file without a format version");
        Refuse($"<RDCMan schemaVersion=\"3\"><file>{Server}</file><file>{Server}</file></RDCMan>", RdgFileImport.NotRdcmanReason, "Two file elements");
        Refuse(Doc(""), RdgFileImport.NoServersReason, "A file without servers");
        Refuse(Doc(string.Concat(Enumerable.Repeat("<group><properties><name>G</name></properties>", 17)) + Server +
                   string.Concat(Enumerable.Repeat("</group>", 17))), RdgFileImport.TooDeepReason, "17 nested groups");
        Refuse(Doc(Server + string.Concat(Enumerable.Repeat("<x>", 70)) + string.Concat(Enumerable.Repeat("</x>", 70))),
            RdgFileImport.ElementsTooDeepReason, "70 nested elements");
        Refuse($"<x:RDCMan xmlns:x=\"urn:example\" schemaVersion=\"3\"><x:file>{Server}</x:file></x:RDCMan>", RdgFileImport.NotRdcmanReason,
            "A namespaced root");
        Refuse(Doc(string.Concat(Enumerable.Repeat("<server/>", 200_001))), RdgFileImport.TooComplexReason, "200,001 elements");
        Refuse(Doc(Server + string.Concat(Enumerable.Repeat("<a/>", 257))), RdgFileImport.TooComplexReason, "257 settings under one element");
        var attributes = string.Concat(Enumerable.Range(0, 65).Select(index => $" a{index}=\"\""));
        Refuse(Doc(Server.Replace("<server>", $"<server{attributes}>")), RdgFileImport.TooComplexReason, "65 attributes on one element");
        // Positive controls at each limit.
        Check(RdgFileImport.Parse("wide.rdg", Encoding.UTF8.GetBytes(Doc(Server + string.Concat(Enumerable.Repeat("<a/>", 256))))) is [{ Profile: not null }],
            "256 settings under one element still import.");
        Check(RdgFileImport.Parse("attributes.rdg", Encoding.UTF8.GetBytes(Doc(Server.Replace("<server>", $"<server{attributes[..attributes.LastIndexOf(' ')]}>"))))
                is [{ Profile: not null }], "64 attributes on one element still import.");
        Refuse(Doc(string.Concat(Enumerable.Range(0, 1001).Select(index => $"<server><properties><name>s{index}.example.test</name></properties></server>"))),
            RdgFileImport.TooManyReason, "1,001 servers");
        Single(RdgFileImport.Parse("big.rdg", new byte[RdgFileImport.MaxFileBytes + 1]), RdgFileImport.TooLargeReason, "A file over 16 MiB");
        var deepest = RdgFileImport.Parse("deep.rdg", Encoding.UTF8.GetBytes(Doc(
            string.Concat(Enumerable.Repeat("<group><properties><name>G</name></properties>", 16)) + Server + string.Concat(Enumerable.Repeat("</group>", 16)))));
        Check(deepest is [{ Profile: { } deep }] && GroupPath.Depth(deep.Group) == 17, "16 nested groups below the file still import.");

        // 1,000 servers beside the most settings an element may hold read quickly: each server scans bounded lists.
        var filler = string.Concat(Enumerable.Repeat("<a/>", 250));
        var wide = Doc(filler + "<group><properties><name>G</name></properties>" + filler +
                       string.Concat(Enumerable.Range(0, 1000).Select(index => $"<server><properties><name>w{index}.example.test</name></properties></server>")) + "</group>");
        var timer = Stopwatch.StartNew();
        var many = RdgFileImport.Parse("wide.rdg", Encoding.UTF8.GetBytes(wide));
        timer.Stop();
        Check(many.Count(result => result.Profile is not null) == 1000 && timer.Elapsed < TimeSpan.FromSeconds(5),
            $"1,000 servers beside 500 settings should read in under 5 s, not {timer.Elapsed.TotalSeconds:F1} s.");

        // Hosts are parsed as for an .rdp file; names are never cut inside a character.
        Check(QuickConnectEndpoint.TryParse("198.51.100.010", "", "", out var normalized, out _) &&
              RdgFileImport.Parse("ip.rdg", Encoding.UTF8.GetBytes(Doc("<server><properties><name>198.51.100.010</name></properties></server>")))
                  is [{ Profile: { } ip }] && ip.Host == normalized.Host && ip.Name == normalized.Host,
            "An address is saved, and names the connection, in the form an .rdp import saves it.");
        var longName = new string('a', 127) + "\U0001F600";
        Check(RdgFileImport.Parse("long.rdg", Encoding.UTF8.GetBytes(Doc($"<server><properties><displayName>{longName}</displayName><name>long.example.test</name></properties></server>")))
                is [{ Profile: { } named }] && named.Name.Length == 127 && !char.IsSurrogate(named.Name[^1]), "A long name is never cut inside a character.");

        // One server's problem skips that server only, named in its row.
        (string Body, string Reason)[] servers =
        [
            ("<server><properties><displayName>No name</displayName></properties></server>", RdgFileImport.NoNameReason),
            ("<server><properties><name>  </name></properties></server>", RdgFileImport.NoNameReason),
            ("<server><properties><name>bad host.example.test</name></properties></server>", RdgFileImport.InvalidNameReason),
            ("<server><properties><name>host.example.test:3390</name></properties></server>", RdgFileImport.InvalidNameReason),
            ("<server><properties><name>a.example.test</name><name>b.example.test</name></properties></server>", RdgFileImport.ConflictReason),
            ("<server><properties><name>c.example.test</name></properties><connectionSettings inherit=\"None\"><port>3390</port></connectionSettings>" +
             "<connectionSettings inherit=\"None\"><port>3391</port></connectionSettings></server>", RdgFileImport.ConflictReason),
            ("<server><properties><name>d.example.test</name></properties><connectionSettings inherit=\"None\"><port>0</port></connectionSettings></server>", RdgFileImport.InvalidPortReason),
            ("<server><properties><name>e.example.test</name></properties><connectionSettings inherit=\"None\"><port>65536</port></connectionSettings></server>", RdgFileImport.InvalidPortReason),
            ("<server><properties><name>f.example.test</name></properties><connectionSettings inherit=\"None\"><port>+3389</port></connectionSettings></server>", RdgFileImport.InvalidPortReason),
            ("<server><properties><name>g.example.test</name></properties><connectionSettings inherit=\"None\"><port>33 89</port></connectionSettings></server>", RdgFileImport.InvalidPortReason),
            ("<server><properties><name>h.example.test</name></properties><connectionSettings inherit=\"None\"><port /></connectionSettings></server>", RdgFileImport.InvalidPortReason),
            ("<server><properties><name>i.example.test</name></properties><gatewaySettings inherit=\"Unknown\"><enabled>False</enabled></gatewaySettings></server>", RdgFileImport.InheritReason),
            ("<server><properties><name>j.example.test</name></properties><connectionSettings><port>3390</port></connectionSettings></server>", RdgFileImport.InheritReason),
            ("<server><properties><name>fe80::1%a\u202Eb</name></properties></server>", RdgFileImport.InvalidNameReason),
            ("<server><properties><name>vm.example.test</name><vmId>any</vmId></properties></server>", RdgFileImport.VmConsoleReason)
        ];
        var mixed = RdgFileImport.Parse("mixed.rdg", Encoding.UTF8.GetBytes(Doc(Server + string.Concat(servers.Select(server => server.Body)))));
        Check(mixed.Count == servers.Length + 1 && mixed[0].Profile is { Host: "s.example.test", Port: 3389 },
            "The valid server still imports beside the refused ones.");
        for (var index = 0; index < servers.Length; index++)
        {
            Check(mixed[index + 1].Profile is null && mixed[index + 1].SkipReason == servers[index].Reason &&
                  mixed[index + 1].RowLabel is { } label && label.EndsWith("(mixed.rdg)", StringComparison.Ordinal),
                $"Server {index + 1} should be skipped with '{servers[index].Reason}', not '{mixed[index + 1].SkipReason}'.");
        }
    }

    private static void ConnectionLimitAcrossFiles() => WithStore((store, directory) =>
    {
        string Servers(int count, string prefix) => "<?xml version=\"1.0\" encoding=\"utf-8\"?><RDCMan schemaVersion=\"3\"><file>" +
            string.Concat(Enumerable.Range(0, count).Select(index => $"<server><properties><name>{prefix}{index}.example.test</name></properties></server>")) +
            "</file></RDCMan>";
        var big = Path.Combine(directory, "big.rdg");
        File.WriteAllText(big, Servers(999, "big"));
        var first = Path.Combine(directory, "first.rdp");
        File.WriteAllText(first, "full address:s:first.example.test\r\n");
        var second = Path.Combine(directory, "second.rdp");
        File.WriteAllText(second, "full address:s:second.example.test\r\n");
        var small = Path.Combine(directory, "small.rdg");
        File.WriteAllText(small, Servers(2, "small"));
        var results = RdpFileImport.ReadAll([big, first, second, small], []);
        Check(results.Count(result => result.Profile is not null) == 1000 && results[999].Profile?.Host == "first.example.test",
            "999 servers and one .rdp file make the 1,000 an import holds.");
        Check(results[1000] is { Profile: null, FromRdg: false, FileName: "second.rdp" } && results[1000].SkipReason == RdgFileImport.TooManyForImportReason &&
              results[1001] is { Profile: null, FromRdg: true, FileName: "small.rdg" } && results[1001].SkipReason == RdgFileImport.TooManyForImportReason &&
              results.Count == 1002, "A file that would go over 1,000 is refused whole, with its own kind.");
        var plan = ProfileChangePlan.ImportRdp([], results);
        Check(plan.Summary.StartsWith("1000 to add · 2 to skip", StringComparison.Ordinal) && plan.Summary.Contains("Passwords, sign-in, display and local resource settings in .rdp files"),
            $"The review counts both refused files and keeps the .rdp note: {plan.Summary}");
    });

    private static void AppliedThroughStore() => WithStore((store, directory) =>
    {
        store.Save([new ConnectionProfile { Name = "Web 01", Host = "other.example.test", Group = "Existing" }]);
        var rdg = Copy(directory, "nested-groups.rdg");
        var rdp = Path.Combine(directory, "extra.rdp");
        File.WriteAllText(rdp, "full address:s:extra.example.test\r\n");
        var before = File.ReadAllBytes(rdg);
        var written = File.GetLastWriteTimeUtc(rdg);
        var plan = store.PreviewRdpImport(store.Load(), [rdg, rdp]);
        Check(plan.Rows.Count(row => row.Action == "Add") == 7 && plan.CanApply, "Six servers and the .rdp file are added.");
        Check(plan.Rows.Any(row => row.Reason.Contains("Named “Web 01 (copy)” because “Web 01” is already in use.")),
            "A display name already saved is made unique.");
        Check(plan.Summary.Contains(ProfileChangePlan.RdgImportNote) && plan.Summary.Contains("Passwords, sign-in, display and local resource settings in .rdp files"),
            "A mixed import names what each kind of file never applies.");
        Check(store.GetRecoveryPoints().Count == 0, "Previewing writes nothing.");
        store.Apply(plan);
        var points = store.GetRecoveryPoints();
        Check(points.Count == 1 && File.ReadAllText(points[0].FilePath).Contains("other.example.test") &&
              !File.ReadAllText(points[0].FilePath).Contains("web01.syd.example.com"),
            "Apply keeps a recovery point of the connections before the import.");
        var saved = store.Load();
        Check(saved.Count == 8 && saved.Any(profile => profile is { Name: "Web 01 (copy)", Group: "Contoso lab/Sydney/Production", Port: 3390 }) &&
              saved.Any(profile => profile is { Host: "extra.example.test", Group: "General" }),
            $"The import is saved with its groups: {string.Join(" | ", saved.Select(profile => $"{profile.Name}|{profile.Host}|{profile.Port}|{profile.Group}"))}.");
        Check(File.ReadAllBytes(rdg).SequenceEqual(before) && File.GetLastWriteTimeUtc(rdg) == written, "The .rdg file is only read.");
    });

    private static void NamesAndGroupPaths()
    {
        string Doc(string body) =>
            $"<?xml version=\"1.0\" encoding=\"utf-8\"?><RDCMan schemaVersion=\"3\"><file><properties><name>Lab</name></properties>{body}</file></RDCMan>";
        string Group(string name, string inner) => $"<group><properties><name>{name}</name></properties>{inner}</group>";
        string Server(string host, string display) =>
            $"<server><properties><name>{host}</name><displayName>{display}</displayName></properties></server>";

        // U+2028 and U+2029 are separators, not control or format characters, so SafeText needs them named.
        var separated = RdgFileImport.Parse("lab.rdg", Encoding.UTF8.GetBytes(Doc(Group("Sydney\u2028Prod", Server("s1.example.test", "Web\u2029One")))));
        Check(separated[0].Profile is { Name: "WebOne", Group: "Lab/SydneyProd" },
            $"Line and paragraph separators must be removed from names and groups, not '{separated[0].Profile?.Name}' in '{separated[0].Profile?.Group}'.");
        Check(RdpFileImport.SafeText("a\u2028b\u2029c\u0085d") == "abcd", "SafeText removes every line and paragraph separator.");

        // 16 groups of 100 characters under the file's own group: only the levels that fit in 256 characters are kept.
        var names = Enumerable.Range(1, 16).Select(level => $"Level{level:00}" + new string('x', 93)).ToArray();
        var deep = names.Reverse().Aggregate(Server("deep.example.test", "Deep"), (inner, name) => Group(name, inner));
        var shortened = RdgFileImport.Parse("lab.rdg", Encoding.UTF8.GetBytes(Doc(deep)));
        var kept = $"Lab/{names[0]}/{names[1]}";
        Check(shortened[0].Profile?.Group == kept && kept.Length <= GroupPath.MaxImportedLength,
            $"A group path over {GroupPath.MaxImportedLength} characters keeps the deepest group that fits, not '{shortened[0].Profile?.Group}'.");
        Check(shortened[0].Note?.Contains(GroupPath.ShortenedNote, StringComparison.Ordinal) == true,
            $"The row must say the group path was shortened: '{shortened[0].Note}'.");
        Check(GroupPath.FitImported(["A", "B"], out var fitted) == "A/B" && !fitted, "A short path is kept whole.");

        // A saved group that differs only by case is joined, level by level, as Move to group and Add several do.
        var saved = new ConnectionProfile { Name = "Saved", Host = "saved.example.test", Group = "lab/Sydney" };
        var incoming = RdgFileImport.Parse("lab.rdg", Encoding.UTF8.GetBytes(Doc(
            Group("SYDNEY", Server("s2.example.test", "Two")) + Group("Perth", Server("s3.example.test", "Three")))));
        var plan = ProfileChangePlan.ImportRdp([saved], incoming);
        var groups = plan.After.Skip(1).Select(profile => profile.Group).ToArray();
        Check(groups.SequenceEqual(["lab/Sydney", "lab/Perth"]),
            $"Imported groups that differ from saved ones only by case must join them: {string.Join(", ", groups)}.");
        Check(plan.Rows[0].Reason.Contains(" to lab / Sydney ", StringComparison.Ordinal),
            $"The review shows the group the connection joins: {plan.Rows[0].Reason}");
        Check(incoming[0].Profile?.Group == "Lab/SYDNEY", "Reviewing an import doesn't change what the file read.");

        // .rdp files go to General, or to a saved group spelled differently.
        var rdp = RdpFileImport.Parse("web.rdp", Encoding.UTF8.GetBytes("full address:s:web.example.test\r\n"));
        var savedGeneral = new ConnectionProfile { Name = "Saved", Host = "saved.example.test", Group = "general" };
        Check(rdp.Profile?.Group == "General" &&
              ProfileChangePlan.ImportRdp([savedGeneral], [rdp]).After.Last().Group == "general",
            "An .rdp import joins a saved group that differs from General only by case.");
    }

    private static void Expect(RdpFileResult result, string name, string host, int port, string group) =>
        Check(result is { FromRdg: true, SkipReason: null, Profile: { } profile } && profile.Name == name && profile.Host == host &&
              profile.Port == port && profile.Group == group && profile.Username.Length == 0,
            $"Expected {name} ({host}:{port}) in {group}, found {Describe(result)}.");

    private static string Describe(RdpFileResult result) => result.Profile is { } profile
        ? $"{profile.Name}|{profile.Host}|{profile.Port}|{profile.Group}|{result.Note}|{string.Join(",", result.NotApplied)}"
        : $"skip|{result.RowLabel}|{result.SkipReason}";

    private static void Single(IReadOnlyList<RdpFileResult> results, string reason, string what) =>
        Check(results is [{ Profile: null, FromRdg: true } only] && only.SkipReason == reason && only.RowLabel is not null,
            $"{what} should be refused with '{reason}', not '{string.Join(" | ", results.Select(Describe))}'.");

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(FixtureFolder(), name));

    private static string Copy(string directory, string name)
    {
        var path = Path.Combine(directory, name);
        File.Copy(Path.Combine(FixtureFolder(), name), path);
        return path;
    }

    private static string FixtureFolder()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var folder = Path.Combine(directory.FullName, "tests", "RDPlex.Tests", "Fixtures", "rdcman");
            if (File.Exists(Path.Combine(directory.FullName, "RDPlex.sln")) && Directory.Exists(folder)) return folder;
        }
        throw new DirectoryNotFoundException("tests/RDPlex.Tests/Fixtures/rdcman wasn't found above the test folder.");
    }

    private static void WithStore(Action<ProfileStore, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("rdcm-rdg-import-");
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
