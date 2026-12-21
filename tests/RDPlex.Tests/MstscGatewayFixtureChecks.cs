using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using RDCM;

/// <summary>
/// G8 (S2, TD-02): RD Gateway choices in files saved by mstsc itself, not written by hand. Each fixture under
/// tests/RDPlex.Tests/Fixtures/mstsc-gateway was produced by .github/scripts/New-RdcmGatewayFixtures.ps1 on a hosted windows-2022
/// runner (mstsc 10.0.20348.5386, runs 49986469169 and 49986903537, byte-identical): a seed holding only a fictional
/// address and username was opened with "mstsc /edit", the choice was set in mstsc's own RD Gateway Server Settings
/// dialog, and mstsc's Save wrote the file. Only .example.test names appear.
/// </summary>
internal static class MstscGatewayFixtureChecks
{
    public static void RunAll(Action<string, Action> run) =>
        run("rdp import (G8, B13): RD Gateway choices saved by mstsc itself: a used gateway is imported with its bypass and shared sign-in choices and named in the review; without one only the address and username are saved; sign-in, resource and display settings are listed, and no credential setting is kept",
            MstscGatewayFiles);

    private const string SeedAddress = "app.example.test";
    private const string SeedUsername = @"EXAMPLE\ops";
    private const string FictionalGateway = "gw.example.test";
    private const string ImportedFileName = "server.rdp";

    // The gateway lines mstsc wrote for each dialog choice, and the gateway RDCM imports (null: a direct connection).
    private static readonly (string File, string[] Written, ProfileGateway? Gateway)[] Fixtures =
    [
        // Saved without opening the gateway dialog: byte-identical to "Automatically detect".
        ("mstsc-gateway-default.rdp", NoGateway(profileUsage: 0), null),
        ("mstsc-gateway-auto-detect.rdp", NoGateway(profileUsage: 0), null),
        // "Use these settings" with a server, then "Do not use": mstsc clears the server name.
        ("mstsc-gateway-not-used-after-server.rdp", NoGateway(profileUsage: 1), null),
        // "Use these settings": bypass for local addresses is usage method 2, without it 1. The logon method is the
        // credential source (0 ask for password, 1 smart card, 4 select later); "use my RD Gateway credentials for the
        // remote computer" is promptcredentialonce.
        // B13: each is imported; RDCM always lets Windows ask which sign-in to use, so 0 and 1 are listed as not applied.
        ("mstsc-gateway-ntlm-always.rdp", UsedGateway(usage: 1, source: 0, sameCredentials: 0), Expected(bypass: false, shared: false)),
        ("mstsc-gateway-ntlm-bypass-same-credentials.rdp", UsedGateway(usage: 2, source: 0, sameCredentials: 1), Expected(bypass: true, shared: true)),
        ("mstsc-gateway-smart-card-bypass.rdp", UsedGateway(usage: 2, source: 1, sameCredentials: 0), Expected(bypass: true, shared: false)),
        ("mstsc-gateway-select-later-same-credentials.rdp", UsedGateway(usage: 1, source: 4, sameCredentials: 1), Expected(bypass: false, shared: true))
    ];

    private static ProfileGateway Expected(bool bypass, bool shared) =>
        new() { Host = FictionalGateway, Port = 443, BypassForLocalAddresses = bypass, UseGatewaySignInForComputer = shared };

    private static string[] NoGateway(int profileUsage) =>
    [
        "gatewayhostname:s:", "gatewayusagemethod:i:4", "gatewaycredentialssource:i:4",
        $"gatewayprofileusagemethod:i:{profileUsage}", "promptcredentialonce:i:0", "gatewaybrokeringtype:i:0"
    ];

    private static string[] UsedGateway(int usage, int source, int sameCredentials) =>
    [
        $"gatewayhostname:s:{FictionalGateway}", $"gatewayusagemethod:i:{usage}", $"gatewaycredentialssource:i:{source}",
        "gatewayprofileusagemethod:i:1", $"promptcredentialonce:i:{sameCredentials}", "gatewaybrokeringtype:i:0"
    ];

    // Address is the computed address (host, and the port when it isn't 3389) every profile has saved since 1.2.
    private static readonly string[] KeptMembers = ["Id", "Name", "Host", "Port", "Username", "Group", "Notes", "Address"];
    // Saved data never holds these; the review may name sign-in and passwords in general. A file without a gateway
    // never puts one in saved data or the review either.
    private static readonly string[] NeverSaved = ["credential", "password", "authentication", "prompt"];
    private static readonly string[] NeverReviewed = ["credentialssource", "promptcredentialonce"];
    private static readonly string[] NoGatewayWords = ["gateway", FictionalGateway];

    private static void MstscGatewayFiles()
    {
        var source = Path.Combine(RepositoryRoot(), "tests", "RDPlex.Tests", "Fixtures", "mstsc-gateway");
        Check(Directory.GetFiles(source).Select(Path.GetFileName).Order(StringComparer.Ordinal)
                .SequenceEqual(Fixtures.Select(fixture => fixture.File).Order(StringComparer.Ordinal)),
            "Every mstsc fixture has an expectation here, and every expectation has its fixture.");
        Check(typeof(ConnectionProfile).GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .All(property => !new[] { "credential", "password", "authentication" }
                    .Any(word => property.Name.Contains(word, StringComparison.OrdinalIgnoreCase))) &&
              typeof(ProfileGateway).GetProperties().All(property => !new[] { "credential", "password", "user", "domain" }
                    .Any(word => property.Name.Contains(word, StringComparison.OrdinalIgnoreCase))),
            "A profile and its gateway have no credential, password, user or authentication member to keep.");

        var directory = Directory.CreateTempSubdirectory("rdcm-mstsc-gateway-");
        try
        {
            foreach (var (file, written, gateway) in Fixtures)
            {
                var bytes = File.ReadAllBytes(Path.Combine(source, file));
                CheckMstscShape(file, bytes, written);

                // Each file in its own import, so the three files without a gateway aren't flagged as duplicates, and under a
                // neutral name, because the profile is named after the file and the fixture names say "gateway".
                var folder = Directory.CreateDirectory(Path.Combine(directory.FullName, Path.GetFileNameWithoutExtension(file))).FullName;
                var path = Path.Combine(folder, ImportedFileName);
                File.WriteAllBytes(path, bytes);
                var writtenAt = File.GetLastWriteTimeUtc(path);
                var store = new ProfileStore(Path.Combine(folder, "connections.json"));
                store.Load();
                var result = RdpFileImport.ReadAll([path], []).Single();
                var plan = store.PreviewRdpImport(store.Load(), [path]);
                var row = plan.Rows.Single();
                if (gateway is not null)
                {
                    // A gateway named in a file is added only when chosen: Windows may sign in to it with the user's account.
                    Check(!plan.CanApply && plan.HasChoices && row is { Action: "Skip", Choice: ImportChoice.Skip } &&
                          row.Reason == ProfileChangePlan.GatewayImportWarning(gateway) &&
                          row.Options.Select(option => option.Choice).SequenceEqual([ImportChoice.Skip, ImportChoice.Add]),
                        $"{file}: the row starts skipped, says why and offers Add, found {row.Action}: {row.Reason}");
                    plan = plan.WithChoice(0, ImportChoice.Add);
                    row = plan.Rows.Single();
                }

                var notApplied = new List<string> { "sign-in and authentication", "local resources", "display" };
                if (gateway is not null && !written.Contains("gatewaycredentialssource:i:4")) notApplied.Add(RdpFileImport.GatewaySignInCategory);
                var gatewayNote = gateway is null ? null :
                    $"Connects through RD Gateway {FictionalGateway}" + (gateway.BypassForLocalAddresses ? ", directly when it can reach the computer" : "") +
                    (gateway.UseGatewaySignInForComputer ? ", with the gateway sign-in used for the computer too." : ".");
                Check(result.Profile is { Host: SeedAddress, Port: 3389, Username: SeedUsername, Group: "General", Notes: "", Tags: null,
                          LocalResources: null, Display: null, Environment: null } profile &&
                      profile.Name == Path.GetFileNameWithoutExtension(ImportedFileName) && Equals(profile.Gateway, gateway),
                    $"{file}: the address, username and gateway map, and nothing else, found gateway {result.Profile?.Gateway}.");
                Check(result.NotApplied.SequenceEqual(notApplied) && result.Note == gatewayNote &&
                      result.IgnoredCount == 15 && !result.PasswordDiscarded && !result.Signed,
                    $"{file}: [{string.Join(", ", notApplied)}] are listed and the 15 other settings ignored, " +
                    $"found [{string.Join(", ", result.NotApplied)}], {result.IgnoredCount} and the note {result.Note}.");
                Check(plan.CanApply && row.Action == "Add" &&
                      row.Reason.Contains($"Not applied, RDPlex keeps its own settings: {string.Join(", ", notApplied)}.") &&
                      row.Reason.Contains("15 other setting(s) ignored.") &&
                      (gatewayNote is null ? !NoGatewayWords.Any(word => row.Reason.Contains(word, StringComparison.OrdinalIgnoreCase))
                                           : row.Reason.Contains(gatewayNote, StringComparison.Ordinal)) &&
                      !NeverReviewed.Any(word => row.Reason.Contains(word, StringComparison.OrdinalIgnoreCase) ||
                                                 plan.Summary.Contains(word, StringComparison.OrdinalIgnoreCase)),
                    $"{file}: the review adds it, says what isn't applied and names a gateway only when there is one, found: {row.Reason}");

                store.Apply(plan);
                using (var saved = JsonDocument.Parse(File.ReadAllText(store.FilePath)))
                {
                    var members = saved.RootElement.EnumerateArray().Single().EnumerateObject().Select(member => member.Name).ToArray();
                    var expectedMembers = gateway is null ? KeptMembers : [.. KeptMembers, "Gateway"];
                    Check(members.Order(StringComparer.Ordinal).SequenceEqual(expectedMembers.Order(StringComparer.Ordinal)),
                        $"{file}: the saved profile holds only {string.Join(", ", expectedMembers)}, found {string.Join(", ", members)}.");
                }
                Check(Equals(new ProfileStore(store.FilePath).Load().Single().Gateway, gateway), $"{file}: the gateway reads back as imported.");
                var savedTexts = new[] { File.ReadAllText(store.FilePath), JsonSerializer.Serialize(plan.After) }
                    .Concat(store.GetRecoveryPoints().Select(point => File.ReadAllText(point.FilePath)));
                foreach (var text in savedTexts)
                {
                    Check(NeverSaved.FirstOrDefault(word => text.Contains(word, StringComparison.OrdinalIgnoreCase)) is null &&
                          (gateway is not null || NoGatewayWords.All(word => !text.Contains(word, StringComparison.OrdinalIgnoreCase))),
                        $"{file}: a credential or sign-in value, or a gateway the file doesn't use, reached saved data.");
                }
                Check(File.ReadAllBytes(path).SequenceEqual(bytes) && File.GetLastWriteTimeUtc(path) == writtenAt,
                    $"{file}: importing never changes the selected file.");
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // What mstsc's Save writes: UTF-16 LE with a byte-order mark, CRLF only, the seed's address and username first.
    private static void CheckMstscShape(string file, byte[] bytes, string[] written)
    {
        Check(bytes is [0xFF, 0xFE, ..], $"{file} should be UTF-16 LE with a byte-order mark, as mstsc saves.");
        var text = Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        var lines = text.Split("\r\n");
        Check(text.EndsWith("\r\n", StringComparison.Ordinal) && lines.All(line => !line.Contains('\r') && !line.Contains('\n')),
            $"{file} should use CRLF line ends only.");
        Check(lines[0] == $"full address:s:{SeedAddress}" && lines[1] == $"username:s:{SeedUsername}",
            $"{file} should start with the seed's address and username.");
        foreach (var line in written) Check(lines.Contains(line), $"{file}: mstsc should have written '{line}'.");
        Check(lines.All(line => !line.StartsWith("password", StringComparison.OrdinalIgnoreCase)), $"{file} must not hold a password setting.");
        Check(text.Contains(FictionalGateway) == written.Contains($"gatewayhostname:s:{FictionalGateway}"),
            $"{file} names the gateway only when it is used.");
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "RDPlex.sln")) &&
                Directory.Exists(Path.Combine(directory.FullName, "tests", "RDPlex.Tests", "Fixtures", "mstsc-gateway")))
            {
                return directory.FullName;
            }
        }
        throw new InvalidOperationException("The RDPlex source folder (RDPlex.sln with tests/RDPlex.Tests/Fixtures/mstsc-gateway) wasn't found above the test runner.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
