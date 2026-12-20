using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using RDCM;

/// <summary>
/// A1b (TD-03, reopened for 2.3): RDCMan .rdg files are read as inert data. The fixtures in RDCM.Tests/Fixtures/rdcman
/// are fictional; every malformed or hostile variant is built in memory here. Nothing is resolved or contacted.
/// </summary>
internal static class RdgImportChecks
{
    private static readonly string[] Secrets =
        ["FICTIONAL-RDG-SECRET-0001", "FICTIONAL-RDG-SECRET-0002", "FICTIONAL-RDG-SECRET-0003", "ops.admin", "file.user", "gw.user"];

    public static void RunAll(Action<string, Action> run)
    {
        run("rdg import: nested groups become Parent/Child groups with display names and stored ports; an unstored port is 3389 and the row says so; smart and empty groups are listed",
            NestedGroups);
        run("rdg import: passwords and user names never reach a profile, row, summary, saved file, recovery point or trace; gateway, load balancing and programs skip the server",
            CredentialsAndRouting);
        run("rdg import: malformed XML, DTDs, external entities, other formats, conflicts and the size, depth and server limits are refused with a reason",
            Refused);
        run("rdg import: the review applies with a recovery point first, mixes with .rdp files, keeps names unique and leaves the .rdg file byte-identical",
            AppliedThroughStore);
    }

    private static void NestedGroups()
    {
        var results = RdgFileImport.Parse("nested-groups.rdg", Fixture("nested-groups.rdg"));
        Check(results.Count == 7, $"Expected 6 servers and one file row, found {results.Count} rows.");
        Expect(results[0], "jump01.contoso.example.com", "jump01.contoso.example.com", 3389, "Contoso lab");
        Check(results[0].Note == RdgFileImport.PortNotStoredNote, "A port the file doesn't store must be named in the row.");
        Expect(results[1], "Web 01", "web01.syd.example.com", 3390, "Contoso lab/Sydney/Production");
        Check(results[1].Note is null && results[1].NotApplied.SequenceEqual(["comment"]), "A group's stored port is inherited; the comment is listed.");
        Expect(results[2], "SQL 01", "sql01.syd.example.com", 3391, "Contoso lab/Sydney/Production");
        Check(results[2].NotApplied.SequenceEqual(["connection options"]), "Connect to console is listed, not applied.");
        Expect(results[3], "198.51.100.21", "198.51.100.21", 3390, "Contoso lab/Sydney/Test-Staging");
        Check(results[3].Note == RdgFileImport.GroupRenamedNote, "A group name with a slash keeps one level and says so.");
        Expect(results[4], "File server", "files.mel.example.net", 3389, "Contoso lab/Melbourne");
        Check(results[4].Note == RdgFileImport.PortNotStoredNote &&
              results[4].NotApplied.SequenceEqual(["connection options", "display", "local resources"]),
            "Explicit settings without a port still leave the port to RDCMan's defaults; the rest is listed.");
        Expect(results[5], "Web 01 again", "web01.syd.example.com", 3390, "Contoso lab/Melbourne");
        Check(results[6] is { Profile: null, FromRdg: true } && results[6].RowLabel == "nested-groups.rdg" &&
              results[6].SkipReason == "Not imported from this file: 1 smart group and 1 empty group.",
            $"The file row should list what isn't imported, not '{results[6].SkipReason}'.");
        Check(results.All(result => result.FromRdg && !result.PasswordDiscarded && result.Profile?.Username is null or ""),
            "Nothing in this file is a credential.");

        // The same file saved as UTF-16 reads the same.
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(
            Encoding.UTF8.GetString(Fixture("nested-groups.rdg")).TrimStart('\uFEFF').Replace("encoding=\"utf-8\"", "encoding=\"utf-16\""))).ToArray();
        var again = RdgFileImport.Parse("nested-groups.rdg", utf16);
        Check(again.Select(Describe).SequenceEqual(results.Select(Describe)), "A UTF-16 .rdg file must read the same.");

        var plan = ProfileChangePlan.ImportRdp([], results);
        Check(plan.Rows.Select(row => row.Action).SequenceEqual(["Add", "Add", "Add", "Add", "Add", "Skip", "Skip"]),
            $"Unexpected review actions: {string.Join(", ", plan.Rows.Select(row => row.Action))}.");
        Check(plan.Rows[0].Reason.Contains(RdgFileImport.PortNotStoredNote) && plan.Rows[0].Reason.Contains("“nested-groups.rdg”"),
            "The row names the file and the default port.");
        Check(plan.Rows[5].Reason.StartsWith("Already in this import as “Web 01”", StringComparison.Ordinal) &&
              plan.Rows[5].Profile == "Web 01 again (nested-groups.rdg)", "A server listed twice is an exact duplicate, named by server and file.");
        Check(plan.Rows[6].Profile == "nested-groups.rdg", "The file row is labelled with the file.");
        Check(plan.Summary.Contains(ProfileChangePlan.RdgImportNote), "The summary says what an .rdg import never applies.");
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
            Check(rows.Select(row => row.Action).SequenceEqual(["Add", "Add", "Skip", "Skip", "Add", "Skip", "Skip", "Skip"]),
                $"Unexpected rows: {string.Join(" | ", rows)}.");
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
            store.Apply(plan);
            listener.Flush();
            var saved = store.Load();
            Check(saved.Count == 3 && saved.All(profile => profile.Username.Length == 0) &&
                  saved.Select(profile => profile.Group).SequenceEqual(["Credentials/Servers", "Credentials/Servers", "Routing/Direct"]),
                "Three servers are saved in their groups, without user names.");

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
            RdgFileImport.TooDeepReason, "70 nested elements");
        Refuse(Doc(string.Concat(Enumerable.Range(0, 1001).Select(index => $"<server><properties><name>s{index}.example.test</name></properties></server>"))),
            RdgFileImport.TooManyReason, "1,001 servers");
        Single(RdgFileImport.Parse("big.rdg", new byte[RdgFileImport.MaxFileBytes + 1]), RdgFileImport.TooLargeReason, "A file over 16 MiB");
        var deepest = RdgFileImport.Parse("deep.rdg", Encoding.UTF8.GetBytes(Doc(
            string.Concat(Enumerable.Repeat("<group><properties><name>G</name></properties>", 16)) + Server + string.Concat(Enumerable.Repeat("</group>", 16)))));
        Check(deepest is [{ Profile: { } deep }] && GroupPath.Depth(deep.Group) == 17, "16 nested groups below the file still import.");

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
            ("<server><properties><name>h.example.test</name></properties><connectionSettings inherit=\"None\"><port /></connectionSettings></server>", RdgFileImport.InvalidPortReason)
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

    private static void AppliedThroughStore() => WithStore((store, directory) =>
    {
        store.Save([new ConnectionProfile { Name = "Web 01", Host = "other.example.test", Group = "Existing" }]);
        var rdg = Copy(directory, "nested-groups.rdg");
        var rdp = Path.Combine(directory, "extra.rdp");
        File.WriteAllText(rdp, "full address:s:extra.example.test\r\n");
        var before = File.ReadAllBytes(rdg);
        var written = File.GetLastWriteTimeUtc(rdg);
        var plan = store.PreviewRdpImport(store.Load(), [rdg, rdp]);
        Check(plan.Rows.Count(row => row.Action == "Add") == 6 && plan.CanApply, "Five servers and the .rdp file are added.");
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
        Check(saved.Count == 7 && saved.Any(profile => profile is { Name: "Web 01 (copy)", Group: "Contoso lab/Sydney/Production", Port: 3390 }) &&
              saved.Any(profile => profile is { Host: "extra.example.test", Group: "General" }),
            $"The import is saved with its groups: {string.Join(" | ", saved.Select(profile => $"{profile.Name}|{profile.Host}|{profile.Port}|{profile.Group}"))}.");
        Check(File.ReadAllBytes(rdg).SequenceEqual(before) && File.GetLastWriteTimeUtc(rdg) == written, "The .rdg file is only read.");
    });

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
            var folder = Path.Combine(directory.FullName, "RDCM.Tests", "Fixtures", "rdcman");
            if (File.Exists(Path.Combine(directory.FullName, "RDCM.sln")) && Directory.Exists(folder)) return folder;
        }
        throw new DirectoryNotFoundException("RDCM.Tests/Fixtures/rdcman wasn't found above the test folder.");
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
