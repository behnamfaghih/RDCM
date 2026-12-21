using System.Diagnostics;
using System.IO;
using System.Text;
using RDCM;

/// <summary>
/// A12 (TD-13): mRemoteNG connection files (confCons.xml) are read as inert data. The fixtures in
/// tests/RDPlex.Tests/Fixtures/mremoteng are fictional; every malformed or hostile variant is built in memory here. Nothing is
/// resolved, contacted or decrypted.
/// </summary>
internal static class MremotengImportChecks
{
    private static readonly string[] Secrets =
        ["FICTIONAL-MRNG-SECRET-0000", "FICTIONAL-MRNG-SECRET-0001", "FICTIONAL-MRNG-SECRET-0002", "FICTIONAL-MRNG-SECRET-0003",
         "gw.user", "GWDOMAIN"];

    public static void RunAll(Action<string, Action> run)
    {
        run("mremoteng import: folders become Parent/Child groups; names, hosts, ports, DOMAIN\\user names, descriptions and RD Gateway come over through inheritance; mRemoteNG's own defaults and unapplied settings are named in the row",
            NestedFolders);
        run("mremoteng import: passwords and gateway sign-ins are never read into a profile, row, summary, saved file, recovery point or trace; only their presence is noted",
            Credentials);
        run("mremoteng import: only Remote Desktop connections are imported; SSH, VNC, Telnet, HTTPS and unknown protocols are skipped with their reason",
            OtherProtocols);
        run("mremoteng import: a fully encrypted file, malformed XML, DTDs, external entities, other formats and versions, unclear inheritance and the size, depth, element, attribute and connection limits are refused with a reason",
            Refused);
        run("mremoteng import: the review applies with a recovery point first, mixes with .rdp files, adds gateways only when chosen and leaves the file byte-identical",
            AppliedThroughStore);
    }

    private static void NestedFolders()
    {
        var results = MremotengFileImport.Parse("nested-folders.xml", Fixture("nested-folders.xml"));
        Check(results.Count == 6, $"Expected 5 connections and one file row, found {results.Count} rows.");
        Expect(results[0], "Jump host", "jump01.contoso.example.com", 3389, @"CONTOSO\ops", "nested-folders");
        Check(results[0] is { Note: null, NotApplied.Count: 0 } && results[0].Profile is { Notes: "Start here", Gateway: null },
            "A connection with every setting stored has no note; its description becomes notes.");

        Expect(results[1], "Web 01", "web01.syd.example.com", 3390, @"CONTOSO\syd.ops", "nested-folders/Sydney/Production");
        Check(results[1].Profile?.Gateway is { Host: "gw.contoso.example.com", Port: 443, BypassForLocalAddresses: false, UseGatewaySignInForComputer: true },
            "Port, user name, domain, protocol and the gateway (Always, sharing the connection's sign-in) are inherited through the folders.");
        Check(results[1].Note == "Connects through RD Gateway gw.contoso.example.com, with the gateway sign-in used for the computer too.",
            $"A gateway row says its route and shared sign-in, as an .rdp file's does: '{results[1].Note}'.");
        Check(results[1].NotApplied.SequenceEqual(["connect to console", "Wake-on-LAN MAC address"]) && results[1].Profile?.Notes == "IIS front end",
            $"Connect to console and the MAC address are listed, not applied: {string.Join(", ", results[1].NotApplied)}.");

        Expect(results[2], "SQL 01", "sql01.syd.example.com", 3391, @"CONTOSO\dba", "nested-folders/Sydney/Production");
        Check(results[2].Profile?.Gateway is { Host: "gw2.contoso.example.com", Port: 8443, BypassForLocalAddresses: true, UseGatewaySignInForComputer: false } &&
              results[2].NotApplied.SequenceEqual([MremotengFileImport.GatewaySignInCategory]) &&
              results[2].Note == "Connects through RD Gateway gw2.contoso.example.com:8443, directly when it can reach the computer.",
            "Detect bypasses the gateway for local addresses; a smart-card gateway sign-in is listed.");

        Expect(results[3], "198.51.100.21", "198.51.100.21", 3390, "tester@contoso.example.com", "nested-folders/Sydney/Test-Staging");
        Check(results[3].Note == RdgFileImport.GroupRenamedNote,
            "A connection without a name is named by its address; a folder name with a slash keeps one level and says so.");

        Expect(results[4], "File server", "files.mel.example.net", 3389, "", "nested-folders/Melbourne");
        Check(results[4].Note == $"{MremotengFileImport.ProtocolNotStoredNote} {MremotengFileImport.GatewayNotStoredNote}",
            $"A folder at the top of the file ends inheritance (its Inherit flags are ignored, as in mRemoteNG); a missing port is 3389 and " +
            $"settings left to mRemoteNG's own defaults are named, not guessed: '{results[4].Note}'.");
        Check(results[4].NotApplied.SequenceEqual(["user field"]), "The user field is listed.");

        Check(results[5] is { Profile: null, FromMremoteng: true, IsInformation: true } && results[5].RowLabel == "nested-folders.xml" &&
              results[5].SkipReason == "Not imported from this file: 1 empty folder.",
            $"The file row should list the empty folder, not '{results[5].SkipReason}'.");
        Check(results.All(result => result.FromMremoteng && !result.FromRdg && !result.PasswordDiscarded), "Nothing in this file is a password.");

        // The same file saved as UTF-16 reads the same.
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(
            Encoding.UTF8.GetString(Fixture("nested-folders.xml")).TrimStart('\uFEFF').Replace("encoding=\"utf-8\"", "encoding=\"utf-16\""))).ToArray();
        Check(MremotengFileImport.Parse("nested-folders.xml", utf16).Select(Describe).SequenceEqual(results.Select(Describe)),
            "A UTF-16 mRemoteNG file must read the same.");

        var plan = ProfileChangePlan.ImportRdp([], results);
        Check(plan.Rows.Select(row => row.Action).SequenceEqual(["Add", "Skip", "Skip", "Add", "Add", "Skip"]),
            $"Gateway rows start as Skip until chosen: {string.Join(", ", plan.Rows.Select(row => row.Action))}.");
        Check(plan.Rows[1].Reason.Contains("RD Gateway", StringComparison.Ordinal) && plan.Rows[4].Reason.Contains(MremotengFileImport.ProtocolNotStoredNote, StringComparison.Ordinal),
            "The rows say why a gateway row is skipped and which defaults RDPlex can't know.");
        Check(plan.Summary.StartsWith("3 to add · 2 to skip", StringComparison.Ordinal) && plan.Summary.Contains(ProfileChangePlan.MremotengImportNote, StringComparison.Ordinal) &&
              !plan.Summary.Contains(ProfileChangePlan.RdgImportNote, StringComparison.Ordinal),
            $"The summary counts connections, not the file row, and says what an mRemoteNG import never applies: {plan.Summary}");
        var chosen = plan.WithChoice(1, ImportChoice.Add);
        Check(chosen.Rows[1].Action == "Add" && chosen.After.Any(profile => profile is { Name: "Web 01", Gateway.Host: "gw.contoso.example.com" }),
            "Choosing Add with its RD Gateway keeps the gateway.");
    }

    private static void Credentials() => WithStore((store, directory) =>
    {
        var trace = new StringWriter();
        var listener = new TextWriterTraceListener(trace);
        Trace.Listeners.Add(listener);
        try
        {
            var results = MremotengFileImport.Parse("credentials.xml", Fixture("credentials.xml"));
            Check(results.Count == 3, $"Expected three connections, found {results.Count}.");
            Expect(results[0], "Saved password", "app01.fabrikam.example.org", 3389, @"FABRIKAM\app.user", "credentials/Vault");
            Check(results[0].PasswordDiscarded, "A saved password is noted as discarded.");
            Expect(results[1], "Inherited password", "app02.fabrikam.example.org", 3389, @"FABRIKAM\vault.admin", "credentials/Vault");
            Check(results[1].PasswordDiscarded, "A password inherited from the folder is noted as discarded too.");
            Check(results[2].Profile?.Gateway is { Host: "rdgw.fabrikam.example.org", UseGatewaySignInForComputer: false } &&
                  results[2].PasswordDiscarded && results[2].NotApplied.SequenceEqual([MremotengFileImport.GatewaySignInCategory]),
                "A separate gateway sign-in is listed, never imported; its password is noted as discarded.");

            var plan = ProfileChangePlan.ImportRdp([], results).WithChoice(2, ImportChoice.Add);
            Check(plan.Rows.All(row => row.Reason.Contains("A saved password was discarded unread.", StringComparison.Ordinal)),
                "Every row says its password was discarded unread.");
            var file = Path.Combine(directory, "credentials.xml");
            File.WriteAllBytes(file, Fixture("credentials.xml"));
            store.Apply(store.PreviewRdpImport(store.Load(), [file]).WithChoice(2, ImportChoice.Add));
            var everything = string.Join("\n", plan.Rows.Select(row => $"{row.Profile} {row.Action} {row.Reason}")) + plan.Summary +
                             File.ReadAllText(Path.Combine(directory, "connections.json")) + trace +
                             string.Join("\n", store.GetRecoveryPoints().Select(point => File.ReadAllText(point.FilePath))) +
                             string.Join("\n", results.Select(Describe));
            foreach (var secret in Secrets)
                Check(!everything.Contains(secret, StringComparison.Ordinal), $"A credential value reached RDPlex: {secret}.");
            Check(store.Load().Count == 3, "All three connections are saved, without any credential.");
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }
    });

    private static void OtherProtocols()
    {
        var results = MremotengFileImport.Parse("protocols.xml", Fixture("protocols.xml"));
        Check(results.Count == 6, $"Expected six rows, found {results.Count}.");
        string[] expected =
        [
            MremotengFileImport.ProtocolReason("SSH version 2"), MremotengFileImport.ProtocolReason("Telnet"),
            MremotengFileImport.ProtocolReason("VNC"), MremotengFileImport.ProtocolReason("HTTPS"),
            MremotengFileImport.ProtocolReason("a protocol RDPlex doesn't know")
        ];
        for (var index = 0; index < expected.Length; index++)
            Check(results[index] is { Profile: null, IsInformation: false } && results[index].SkipReason == expected[index],
                $"Row {index} should be skipped with '{expected[index]}', not '{results[index].SkipReason}'.");
        Check(results[0].RowLabel == "Linux box (protocols.xml)", "A skipped connection is named by its name and file.");
        Expect(results[5], "Windows box", "win01.example.test", 3389, "", "protocols");
        var plan = ProfileChangePlan.ImportRdp([], results);
        Check(plan.Summary.StartsWith("1 to add · 5 to skip", StringComparison.Ordinal), $"Skipped protocols count as skipped: {plan.Summary}");
    }

    private static void Refused()
    {
        const string Rdp = "<Node Name=\"s\" Type=\"Connection\" Hostname=\"s.example.test\" Protocol=\"RDP\" Port=\"3389\" RDGatewayUsageMethod=\"Never\" />";
        const string Blob = "RklDVElPTkFMLU1STkctRU5DUllQVEVELUJMT0I=";
        string Doc(string body, string version = "2.6") =>
            $"<?xml version=\"1.0\" encoding=\"utf-8\"?><mrng:Connections xmlns:mrng=\"http://mremoteng.org\" Name=\"Connections\" FullFileEncryption=\"false\" ConfVersion=\"{version}\">{body}</mrng:Connections>";
        void Refuse(string text, string reason, string what) => Single(MremotengFileImport.Parse("bad.xml", Encoding.UTF8.GetBytes(text)), reason, what);

        Check(MremotengFileImport.Parse("ok.xml", Encoding.UTF8.GetBytes(Doc(Rdp))) is [{ Profile.Host: "s.example.test" }], "The positive control imports.");
        Check(MremotengFileImport.Parse("ok.xml", Encoding.UTF8.GetBytes(Doc(Rdp, "2.8"))) is [{ Profile: not null }] &&
              MremotengFileImport.Parse("ok.xml", Encoding.UTF8.GetBytes(Doc(Rdp).Replace("mrng:", "").Replace(" xmlns:mrng=\"http://mremoteng.org\"", ""))) is [{ Profile: not null }],
            "Later 2.x formats and a file without the namespace prefix read the same.");
        Check(MremotengFileImport.Parse("ok.xml", Encoding.UTF8.GetBytes(Doc(Rdp, "2,6"))) is [{ Profile: not null }] &&
              MremotengFileImport.Parse("ok.xml", Encoding.UTF8.GetBytes(Doc(Rdp, "2.9"))) is [{ Profile: not null }],
            "A comma as the decimal point and mRemoteNG 1.78's format 2.9 read the same.");
        var numbers = MremotengFileImport.Parse("ok.xml", Encoding.UTF8.GetBytes(Doc(
            "<Node Name=\"n\" Hostname=\"n.example.test\" Protocol=\"0\" RDGatewayUsageMethod=\"2\" RDGatewayHostname=\"gw.example.test\" RDGatewayUseConnectionCredentials=\"1\" />" +
            "<Node Name=\"v\" Type=\"Connection\" Hostname=\"v.example.test\" Protocol=\"3\" />" +
            "<Node Name=\"t\" Type=\"Connection\" Hostname=\"t.example.test\" Protocol=\"RDP\" RDGatewayUsageMethod=\"Always\" RDGatewayHostname=\"gw.example.test\" RDGatewayUseConnectionCredentials=\"AccessToken\" RDGatewayAccessToken=\"FICTIONAL-MRNG-SECRET-0004\" />")));
        Check(numbers is [{ Profile: { Port: 3389, Gateway: { BypassForLocalAddresses: true, UseGatewaySignInForComputer: true } } }, { Profile: null }, { Profile.Gateway.UseGatewaySignInForComputer: false } token] &&
              numbers[1].SkipReason == MremotengFileImport.ProtocolReason("SSH version 2") && numbers[0].Note == "Connects through RD Gateway gw.example.test, directly when it can reach the computer, with the gateway sign-in used for the computer too." &&
              token.NotApplied.SequenceEqual([MremotengFileImport.GatewaySignInCategory]) &&
              !string.Join("\n", numbers.Select(Describe)).Contains("SECRET", StringComparison.Ordinal),
            $"A node without a type is a connection, enum numbers read as names, a missing port is 3389 and an access token is listed, never kept: {string.Join(" / ", numbers.Select(Describe))}.");
        Refuse("mRemoteNG connections", MremotengFileImport.MalformedReason, "Text that isn't XML");
        Refuse(Doc(Rdp)[..^25], MremotengFileImport.MalformedReason, "A truncated file");
        Refuse(Doc(Blob).Replace("FullFileEncryption=\"false\"", "FullFileEncryption=\"true\""), MremotengFileImport.EncryptedReason, "A fully encrypted file");
        Refuse(Doc(Blob), MremotengFileImport.EncryptedReason, "Encrypted text without the header flag");
        Refuse("<?xml version=\"1.0\"?><!DOCTYPE Connections [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;\">]>" +
               "<Connections ConfVersion=\"2.6\"><Node Name=\"&b;\" Type=\"Connection\" Hostname=\"s.example.test\" Protocol=\"RDP\" /></Connections>",
            MremotengFileImport.MalformedReason, "A DTD with internal entities");
        var sentinel = Path.Combine(Path.GetTempPath(), $"rdcm-mrng-sentinel-{Guid.NewGuid():N}.txt");
        File.WriteAllText(sentinel, "sentinel.example.test");
        try
        {
            var external = $"<?xml version=\"1.0\"?><!DOCTYPE Connections [<!ENTITY x SYSTEM \"{new Uri(sentinel).AbsoluteUri}\">]>" +
                           "<Connections ConfVersion=\"2.6\"><Node Name=\"x\" Type=\"Connection\" Hostname=\"&x;\" Protocol=\"RDP\" /></Connections>";
            var results = MremotengFileImport.Parse("bad.xml", Encoding.UTF8.GetBytes(external));
            Single(results, MremotengFileImport.MalformedReason, "An external entity");
            Check(results.All(result => result.Profile is null), "An external entity never becomes a host.");
        }
        finally
        {
            File.Delete(sentinel);
        }
        Refuse("<?xml version=\"1.0\"?><RDCMan schemaVersion=\"3\"><file /></RDCMan>", MremotengFileImport.NotMremotengReason, "An RDCMan file named .xml");
        Refuse("<x:Connections xmlns:x=\"urn:example\" ConfVersion=\"2.6\">" + Rdp + "</x:Connections>", MremotengFileImport.NotMremotengReason, "Another namespace");
        Refuse(Doc(Rdp, "2.5"), MremotengFileImport.SchemaReason("2.5"), "mRemoteNG's older format 2.5");
        Refuse(Doc(Rdp, "3.0"), MremotengFileImport.SchemaReason("3.0"), "A future major format");
        Refuse(Doc(Rdp, "Call 555 0100"), MremotengFileImport.SchemaReason("unknown"), "A version that isn't a number is never repeated");
        Refuse(Doc(Rdp).Replace(" ConfVersion=\"2.6\"", ""), MremotengFileImport.SchemaReason("unknown"), "A file without a format version");
        Refuse(Doc(""), MremotengFileImport.NoConnectionsReason, "A file without connections");
        Refuse(Doc("<Node Name=\"Empty\" Type=\"Container\" />"), MremotengFileImport.NoConnectionsReason, "A file with only an empty folder");
        Refuse(Doc(string.Concat(Enumerable.Repeat("<Node Name=\"F\" Type=\"Container\">", 33)) + Rdp + string.Concat(Enumerable.Repeat("</Node>", 33))),
            MremotengFileImport.TooDeepReason, "33 nested folders");
        Check(MremotengFileImport.Parse("ok.xml", Encoding.UTF8.GetBytes(Doc(string.Concat(Enumerable.Repeat("<Node Name=\"F\" Type=\"Container\">", 32)) + Rdp +
              string.Concat(Enumerable.Repeat("</Node>", 32))))) is [{ Profile: not null }], "32 nested folders are read.");
        Refuse(Doc(Rdp + string.Concat(Enumerable.Repeat("<x>", 70)) + string.Concat(Enumerable.Repeat("</x>", 70))),
            MremotengFileImport.ElementsTooDeepReason, "70 nested elements");
        Refuse(Doc(string.Concat(Enumerable.Repeat("<x/>", 200_001))), MremotengFileImport.TooComplexReason, "200,001 elements");
        var attributes = string.Concat(Enumerable.Range(0, 1025).Select(index => $" a{index}=\"\""));
        Refuse(Doc(Rdp.Replace("<Node ", $"<Node{attributes} ")), MremotengFileImport.TooComplexReason, "1,025 attributes on one node");
        Refuse(Doc(string.Concat(Enumerable.Repeat(Rdp, 1001))), MremotengFileImport.TooManyReason, "1,001 connections");
        Check(MremotengFileImport.Parse("ok.xml", Encoding.UTF8.GetBytes(Doc(string.Concat(Enumerable.Repeat(Rdp, 1000))))).Count == 1000,
            "1,000 connections are read.");

        void SkipOne(string node, string reason, string what)
        {
            var results = MremotengFileImport.Parse("one.xml", Encoding.UTF8.GetBytes(Doc(node)));
            Check(results is [{ Profile: null } only] && only.SkipReason == reason && only.RowLabel is not null,
                $"{what} should be skipped with '{reason}', not '{string.Join(" / ", results.Select(Describe))}'.");
        }
        var unclear = MremotengFileImport.Parse("one.xml", Encoding.UTF8.GetBytes(Doc($"<Node Name=\"F\" Type=\"Container\" Port=\"3390\">{Rdp.Replace("Port=\"3389\"", "Port=\"3389\" InheritPort=\"maybe\"")}</Node>")));
        Check(unclear is [{ Profile: null } only] && only.SkipReason == MremotengFileImport.InheritReason, "An unclear inheritance flag inside a folder is skipped.");
        Check(MremotengFileImport.Parse("one.xml", Encoding.UTF8.GetBytes(Doc(Rdp.Replace("Port=\"3389\"", "Port=\"3391\" InheritPort=\"maybe\""))))
              is [{ Profile.Port: 3391 }], "mRemoteNG ignores the inheritance flags of a connection at the top of the file, and so does RDPlex.");
        SkipOne(Rdp.Replace("Port=\"3389\"", "Port=\"70000\""), MremotengFileImport.InvalidPortReason, "A port out of range");
        SkipOne(Rdp.Replace("Hostname=\"s.example.test\"", "Hostname=\"\""), MremotengFileImport.NoHostReason, "No host");
        SkipOne(Rdp.Replace("Hostname=\"s.example.test\"", "Hostname=\"s.example.test:3390\""), MremotengFileImport.InvalidHostReason, "A host with an inline port");
        SkipOne(Rdp.Replace("Hostname=\"s.example.test\"", "Hostname=\"s.exa\u202Emple.test\""), MremotengFileImport.InvalidHostReason, "A host with a bidi override");
        SkipOne(Rdp.Replace("Type=\"Connection\"", "Type=\"Shortcut\""), MremotengFileImport.UnknownKindReason, "An unknown node type");
        SkipOne(Rdp.Replace("RDGatewayUsageMethod=\"Never\"", "RDGatewayUsageMethod=\"Always\""), MremotengFileImport.GatewayReason, "A gateway without a host");
        SkipOne(Rdp.Replace("RDGatewayUsageMethod=\"Never\"", "RDGatewayUsageMethod=\"Sometimes\" RDGatewayHostname=\"gw.example.test\""),
            MremotengFileImport.GatewayReason, "An unknown gateway usage");
        SkipOne(Rdp.Replace("RDGatewayUsageMethod=\"Never\"", "RDGatewayUsageMethod=\"Always\" RDGatewayHostname=\"gw example\""),
            MremotengFileImport.InvalidGatewayReason, "An invalid gateway host");
        SkipOne(Rdp.Replace("Port=\"3389\"", "Port=\"3389\" LoadBalanceInfo=\"tsv://MS Terminal Services Plugin.1.Pool\""),
            MremotengFileImport.LoadBalanceReason, "Load-balancing information");
        SkipOne(Rdp.Replace("Port=\"3389\"", "Port=\"3389\" UseVmId=\"true\""), MremotengFileImport.VmConsoleReason, "A Hyper-V console connection");
        SkipOne(Rdp.Replace("Port=\"3389\"", "Port=\"3389\" StartProgram=\"notepad.exe\""), MremotengFileImport.ProgramReason, "A start program");
        SkipOne(Rdp.Replace("Port=\"3389\"", "Port=\"3389\" SSHTunnelConnectionName=\"Jump box\""), MremotengFileImport.TunnelReason, "An SSH tunnel");
        SkipOne(Rdp.Replace("Port=\"3389\"", "Port=\"3389\" ExternalAddressProvider=\"AmazonWebServices\" EC2InstanceId=\"i-0123\""),
            MremotengFileImport.AddressProviderReason, "An external address provider");
        SkipOne(Rdp.Replace("Port=\"3389\"", "Port=\"3389\" UseRedirectionServerName=\"true\""), MremotengFileImport.RedirectionReason, "Broker redirection");
        SkipOne(Rdp.Replace("Port=\"3389\"", "Port=\"3389\" UseRestrictedAdmin=\"true\""), MremotengFileImport.ProtectedSignInReason, "Restricted Admin mode");
        SkipOne(Rdp.Replace("Port=\"3389\"", "Port=\"3389\" UseRCG=\"True\""), MremotengFileImport.ProtectedSignInReason, "Remote Credential Guard");
        Check(MremotengFileImport.Parse("ok.xml", Encoding.UTF8.GetBytes(Doc(Rdp.Replace("Port=\"3389\"",
              "Port=\"3389\" SSHTunnelConnectionName=\"\" ExternalAddressProvider=\"None\" UseRedirectionServerName=\"false\" UseRestrictedAdmin=\"false\" UseRCG=\"false\" StartProgram=\"\""))))
              is [{ Profile: not null }], "The same settings left at mRemoteNG's defaults import.");
        SkipOne(Rdp.Replace("RDGatewayUsageMethod=\"Never\"", "RDGatewayUsageMethod=\"Always\" RDGatewayHostname=\"gw\u200B.example.test\""),
            MremotengFileImport.InvalidGatewayReason, "A gateway host with a hidden character");
        SkipOne(Rdp.Replace("RDGatewayUsageMethod=\"Never\"", "RDGatewayUsageMethod=\"Always\" RDGatewayHostname=\"gw\u202E.example.test\""),
            MremotengFileImport.InvalidGatewayReason, "A gateway host with a bidi override");
        SkipOne(Rdp.Replace("Port=\"3389\"", "Port=\"3389\" Username=\"ops\" Domain=\"A\u2028B\""), RdpFileImport.InvalidUserReason, "A domain with a separator");

        // Settings RDCM leaves to its own defaults are listed by category when they differ from mRemoteNG's defaults.
        var settings = MremotengFileImport.Parse("one.xml", Encoding.UTF8.GetBytes(Doc(
            Rdp.Replace("Port=\"3389\"", "Port=\"3389\" ExternalCredentialProvider=\"DelineaSecretServer\" UserViaAPI=\"1234\" RedirectDiskDrives=\"True\" Colors=\"Colors24Bit\" RDPMinutesToIdleTimeout=\"30\"") +
            Rdp.Replace("s.example.test", "d.example.test").Replace("Port=\"3389\"",
                "Port=\"3389\" UseCredSsp=\"True\" ExternalCredentialProvider=\"None\" UserViaAPI=\"\" RDPAuthenticationLevel=\"NoAuth\" RedirectDiskDrives=\"None\" RedirectSound=\"DoNotPlay\" Colors=\"Colors32Bit\" Resolution=\"SmartSize\" AutomaticResize=\"True\" RdpVersion=\"Highest\""))));
        Check(settings is [{ Profile: not null } changed, { Profile: not null } defaults] &&
              changed.NotApplied.SequenceEqual(["sign-in and authentication", "local resources", "display", "idle timeout"]) && defaults.NotApplied.Count == 0,
            $"Changed sign-in, local resource, display and idle settings are listed; mRemoteNG's defaults aren't: {string.Join(" / ", settings.Select(Describe))}.");
        var signIn = MremotengFileImport.Parse("one.xml", Encoding.UTF8.GetBytes(Doc(Rdp.Replace("RDGatewayUsageMethod=\"Never\"",
            "RDGatewayUsageMethod=\"Always\" RDGatewayHostname=\"gw.example.test\""))));
        Check(signIn is [{ Profile.Gateway.UseGatewaySignInForComputer: false } unstated] && unstated.Note?.Contains(MremotengFileImport.GatewaySignInNotStoredNote) == true,
            "A gateway whose sign-in method isn't stored keeps the sign-ins separate and says so.");
        SkipOne(Rdp.Replace("Port=\"3389\"", $"Port=\"3389\" Username=\"{new string('u', 300)}\""), RdpFileImport.InvalidUserReason, "A user name over 256 characters");
        var lines = MremotengFileImport.Parse("one.xml", Encoding.UTF8.GetBytes(Doc(Rdp.Replace("Port=\"3389\"", "Port=\"3389\" Descr=\"First&#xD;&#xA;Second&#xA;\u200BThird\"")))) ;
        Check(lines is [{ Profile.Notes: "First\r\nSecond\r\nThird" }], $"A description keeps its lines: {string.Join(" / ", lines.Select(Describe))}.");
        Refuse(Doc(Rdp + "<!--" + new string('x', MremotengFileImport.MaxFileBytes) + "-->"), MremotengFileImport.TooLargeReason, "A file over 16 MiB");

        // A long description is cut at a whole character and the row says so; a node inside a connection is passed over.
        var description = new string('d', 4095) + "\U0001F600" + "tail";
        var cut = MremotengFileImport.Parse("one.xml", Encoding.UTF8.GetBytes(Doc(Rdp.Replace("Port=\"3389\"", $"Port=\"3389\" Descr=\"{description}\""))));
        Check(cut is [{ Profile.Notes.Length: 4095 } row] && row.Note == MremotengFileImport.DescriptionCutNote,
            "A description is cut without splitting a character.");
        // A long description shared by 1,000 connections is cut once at the attribute, so reading stays quick.
        var shared = new string('x', 4 * 1024 * 1024);
        var timer = Stopwatch.StartNew();
        var many = MremotengFileImport.Parse("many.xml", Encoding.UTF8.GetBytes(Doc($"<Node Name=\"F\" Type=\"Container\" Descr=\"{shared}\">" +
            string.Concat(Enumerable.Repeat(Rdp.Replace("Port=\"3389\"", "Port=\"3389\" InheritDescription=\"true\""), 1000)) + "</Node>")));
        timer.Stop();
        Check(many.Count == 1000 && many.All(result => result.Profile?.Notes.Length == 4096 && result.Note == MremotengFileImport.DescriptionCutNote) &&
              timer.Elapsed < TimeSpan.FromSeconds(10),
            $"1,000 connections sharing a 4 MiB description read in {timer.Elapsed.TotalSeconds:0.0} s, each with the description cut and noted.");
        var nested = MremotengFileImport.Parse("one.xml", Encoding.UTF8.GetBytes(Doc(Rdp.Replace(" />", $">{Rdp.Replace("s.example.test", "inner.example.test")}</Node>"))));
        Check(nested is [{ Profile.Host: "s.example.test" }], "A node inside a connection is never imported.");
    }

    private static void AppliedThroughStore() => WithStore((store, directory) =>
    {
        store.Save([new ConnectionProfile { Name = "Jump host", Host = "other.example.test", Group = "nested-folders/sydney" }]);
        var xml = Copy(directory, "nested-folders.xml");
        var rdp = Path.Combine(directory, "extra.rdp");
        File.WriteAllText(rdp, "full address:s:extra.example.test\r\n");
        var before = File.ReadAllBytes(xml);
        var written = File.GetLastWriteTimeUtc(xml);
        var plan = store.PreviewRdpImport(store.Load(), [xml, rdp]);
        Check(plan.Rows.Count(row => row.Action == "Add") == 4 && plan.CanApply, "Three connections and the .rdp file are added; the gateway rows wait.");
        Check(plan.Rows.Any(row => row.Reason.Contains("Named “Jump host (copy)” because “Jump host” is already in use.", StringComparison.Ordinal)),
            "A name already saved is made unique.");
        Check(plan.Summary.Contains(ProfileChangePlan.MremotengImportNote, StringComparison.Ordinal) &&
              plan.Summary.Contains("Passwords, sign-in, display and local resource settings in .rdp files", StringComparison.Ordinal),
            "A mixed import names what each kind of file never applies.");
        Check(store.GetRecoveryPoints().Count == 0, "Previewing writes nothing.");
        store.Apply(plan.WithChoice(1, ImportChoice.Add));
        Check(store.GetRecoveryPoints().Count == 1, "Apply keeps a recovery point first.");
        var saved = store.Load();
        Check(saved.Count == 6 && saved.Any(profile => profile is { Name: "Web 01", Group: "nested-folders/sydney/Production", Port: 3390, Gateway.Host: "gw.contoso.example.com" }) &&
              saved.Any(profile => profile is { Name: "Jump host (copy)", Notes: "Start here" }) && saved.All(profile => profile.Name != "SQL 01"),
            $"The import is saved with its groups, joined to the saved spelling: {string.Join(" | ", saved.Select(profile => $"{profile.Name}|{profile.Host}|{profile.Port}|{profile.Group}"))}.");
        Check(File.ReadAllBytes(xml).SequenceEqual(before) && File.GetLastWriteTimeUtc(xml) == written, "The mRemoteNG file is only read.");

        // One import holds up to 1,000 connections across its files: a second mRemoteNG file that would pass it is refused whole.
        var node = "<Node Name=\"s{0}\" Type=\"Connection\" Hostname=\"s{0}.example.test\" Protocol=\"RDP\" />";
        string Many(int from) => "<?xml version=\"1.0\"?><Connections ConfVersion=\"2.6\">" +
            string.Concat(Enumerable.Range(from, 600).Select(index => string.Format(node, index))) + "</Connections>";
        var first = Path.Combine(directory, "first.xml");
        var second = Path.Combine(directory, "second.xml");
        File.WriteAllText(first, Many(0));
        File.WriteAllText(second, Many(600));
        var capped = RdpFileImport.ReadAll([first, second], []);
        Check(capped.Count == 601 && capped[600] is { Profile: null, FromMremoteng: true, FileName: "second.xml" } &&
              capped[600].SkipReason == RdgFileImport.TooManyForImportReason,
            $"The second file is refused whole when the import would pass 1,000 connections: {capped.Count} rows.");
    });

    private static void Expect(RdpFileResult result, string name, string host, int port, string username, string group) =>
        Check(result is { FromMremoteng: true, SkipReason: null, Profile: { } profile } && profile.Name == name && profile.Host == host &&
              profile.Port == port && profile.Username == username && profile.Group == group,
            $"Expected {name}|{host}|{port}|{username}|{group}, found {Describe(result)}.");

    private static string Describe(RdpFileResult result) => result.Profile is { } profile
        ? $"{profile.Name}|{profile.Host}|{profile.Port}|{profile.Username}|{profile.Group}|{profile.Notes}|{profile.Gateway?.Address}|{result.Note}|{string.Join(",", result.NotApplied)}"
        : $"skip: {result.SkipReason}";

    private static void Single(IReadOnlyList<RdpFileResult> results, string reason, string what) =>
        Check(results is [{ Profile: null, FromMremoteng: true } only] && only.SkipReason == reason && only.RowLabel is not null,
            $"{what} should be refused with '{reason}', not '{string.Join(" / ", results.Select(Describe))}'.");

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(FixtureFolder(), name));

    private static string Copy(string directory, string name)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, Fixture(name));
        return path;
    }

    private static string FixtureFolder()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var folder = Path.Combine(directory.FullName, "tests", "RDPlex.Tests", "Fixtures", "mremoteng");
            if (File.Exists(Path.Combine(directory.FullName, "RDPlex.sln")) && Directory.Exists(folder)) return folder;
        }
        throw new DirectoryNotFoundException("tests/RDPlex.Tests/Fixtures/mremoteng wasn't found above the test folder.");
    }

    private static void WithStore(Action<ProfileStore, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("rdcm-mremoteng-import-");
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
