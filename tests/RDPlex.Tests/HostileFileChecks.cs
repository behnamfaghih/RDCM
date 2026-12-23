using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;
using RDCM;

/// <summary>
/// Phase 7 Part 2.3: each saved-file loader, run as the app runs it, against truncated, oversized, wrong-type and invalid
/// UTF-8 files built from fictional data. Each refuses with its usual message or result, lets no other exception escape and
/// leaves the original bytes as they were. Where a loader has always read such a file (UTF-16 with a BOM, or invalid bytes
/// inside a text value, which StreamReader reads as U+FFFD), the check says so and keeps that behaviour.
/// </summary>
internal static class HostileFileChecks
{
    // Read: as written. Replaced: read, with U+FFFD in place of the invalid bytes in the first "é". Unreadable: an IOException.
    private enum Outcome { Read, Replaced, Damaged, Newer, Unreadable }

    private const string ConnectionsNewer =
        "The connections file was saved in a newer format by a later version of RDPlex. Open it with that version. RDPlex won't change the file.";
    private const string ConnectionsDamaged = "Restore a verified recovery point before saving over the damaged connections.";
    private const string SettingsUnsupported = "The preferences use an unsupported format.";
    private const string TemplatesInvalid = "The template file is invalid.";
    private const string TemplatesMissing = "The template file is missing required data.";
    private const string ViewsInvalid = "The saved views file is invalid.";
    private const string ViewsVersion = "The saved views file has an invalid version.";
    // What Import connections shows for a JsonException (MainWindow.ImportFiles).
    private const string NotAnExport = "The selected file is not a valid RDPlex connection export.";
    private const string BackupUnverified = "RDPlex could not verify the workspace backup.";
    // Not a message: a JSON import that the review lists with U+FFFD in place of the invalid bytes.
    private const string ReadWithReplacement = "(read with U+FFFD)";
    // TemplateStore's and SavedViewStore's private limits.
    private const int TemplateLimit = 1024 * 1024;
    private const int SavedViewLimit = 8 * 1024 * 1024;
    // Past both the signed and the unsigned 32-bit sizes. Written sparse, so nothing that large is stored or read.
    private const long HugeLength = (4L << 30) + 1;
    private const uint SetSparse = 0x000900C4;
    private static readonly Guid FictionalId = new("0f1c7a10-0000-4000-8000-000000000001");
    private static readonly string[] FictionalHosts = ["fictional-1.example.test", "192.0.2.10"];

    private const string RdpText =
        "screen mode id:i:2\r\nfull address:s:fictional-1.example.test\r\nusername:s:FICTIONAL\\Operator\r\nfictional note:s:café\r\n";
    private const string RdgText =
        """<?xml version="1.0" encoding="utf-8"?><RDCMan programVersion="2.93" schemaVersion="3"><file><properties><name>Fictional lab</name></properties><server><properties><displayName>Fictional café</displayName><name>fictional-1.example.test</name></properties></server></file></RDCMan>""";
    private const string MremotengText =
        """<?xml version="1.0" encoding="utf-8"?><mrng:Connections xmlns:mrng="http://mremoteng.org" Name="Connections" FullFileEncryption="false" ConfVersion="2.6"><Node Name="Fictional café" Type="Connection" Hostname="fictional-1.example.test" Protocol="RDP" Port="3389" RDGatewayUsageMethod="Never" /></mrng:Connections>""";
    private static readonly byte[] Png =
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0, 0x1F, 0x15, 0xC4, 0x89];

    // The stores escape "é" when they write; the samples hold it as raw UTF-8, which they read the same, so it can be cut.
    private static readonly Lazy<byte[]> ConnectionsFile =
        new(() => SavedBy("connections.json", path => new ProfileStore(path).Save([Fictional(1), Fictional(2)])));
    private static readonly Lazy<byte[]> SettingsFile = new(() => SavedBy("settings.json", path => new AppSettingsStore(path).Save(
        new AppSettings { Appearance = "Dark", CollapsedGroups = ["Fictional café"], FavoriteProfileIds = [FictionalId] })));
    private static readonly Lazy<byte[]> TemplatesFile = new(() => SavedBy("templates.json", path => new TemplateStore(path).Save(
        [new ConnectionTemplate(FictionalId, "Fictional café", 3389, "Fictional lab") { Username = @"FICTIONAL\Operator" }])));
    private static readonly Lazy<byte[]> ViewsFile = new(() => SavedBy("savedviews.json", path => new SavedViewStore(path).Save(
        [new SavedView(FictionalId, "Fictional café", "tag:Fictional", ConnectionListMode.All)])));
    private static readonly Lazy<byte[]> ExportFile =
        new(() => SavedBy("export.json", path => ProfileStore.Export(path, [Fictional(1), Fictional(2)])));

    public static void RunAll(Action<string, Action> run)
    {
        run("hostile files: connections refuses truncated files cleanly, and recovers them from the backup", ConnectionsTruncated);
        run("hostile files: connections refuses a file over 4 GiB cleanly and won't save over it", ConnectionsOversized);
        run("hostile files: connections refuses wrong-type files cleanly", ConnectionsWrongType);
        run("hostile files: connections refuses invalid UTF-8 structure cleanly and reads invalid text bytes as U+FFFD", ConnectionsInvalidUtf8);
        run("hostile files: settings refuses truncated files cleanly and keeps a verified copy", SettingsTruncated);
        run("hostile files: settings refuses wrong-type files cleanly", SettingsWrongType);
        run("hostile files: settings refuses invalid UTF-8 structure cleanly and reads invalid text bytes as U+FFFD", SettingsInvalidUtf8);
        run("hostile files: templates refuses truncated files cleanly, and recovers them from the backup", TemplatesTruncated);
        run("hostile files: templates refuses oversized files cleanly", TemplatesOversized);
        run("hostile files: templates refuses wrong-type files cleanly", TemplatesWrongType);
        run("hostile files: templates refuses invalid UTF-8 cleanly", TemplatesInvalidUtf8);
        run("hostile files: saved views refuses truncated files cleanly, and recovers them from the backup", ViewsTruncated);
        run("hostile files: saved views refuses oversized files cleanly", ViewsOversized);
        run("hostile files: saved views refuses wrong-type files cleanly", ViewsWrongType);
        run("hostile files: saved views refuses invalid UTF-8 cleanly", ViewsInvalidUtf8);
        run("hostile files: JSON import refuses truncated files cleanly", JsonImportTruncated);
        run("hostile files: JSON import refuses oversized files cleanly", JsonImportOversized);
        run("hostile files: JSON import refuses wrong-type files cleanly", JsonImportWrongType);
        run("hostile files: JSON import refuses invalid UTF-8 structure cleanly and reviews invalid text bytes as U+FFFD", JsonImportInvalidUtf8);
        run("hostile files: .rdp import refuses truncated files cleanly", RdpTruncated);
        run("hostile files: .rdp import refuses oversized files cleanly", RdpOversized);
        run("hostile files: .rdp import refuses wrong-type files cleanly", RdpWrongType);
        run("hostile files: .rdp import refuses invalid UTF-8 cleanly", RdpInvalidUtf8);
        run("hostile files: .rdg import refuses truncated files cleanly", RdgTruncated);
        run("hostile files: .rdg import refuses oversized files cleanly", RdgOversized);
        run("hostile files: .rdg import refuses wrong-type files cleanly", RdgWrongType);
        run("hostile files: .rdg import refuses invalid UTF-8 cleanly", RdgInvalidUtf8);
        run("hostile files: mRemoteNG import refuses truncated files cleanly", MremotengTruncated);
        run("hostile files: mRemoteNG import refuses oversized files cleanly", MremotengOversized);
        run("hostile files: mRemoteNG import refuses wrong-type files cleanly", MremotengWrongType);
        run("hostile files: mRemoteNG import refuses invalid UTF-8 cleanly", MremotengInvalidUtf8);
        run("hostile files: workspace backup refuses truncated files cleanly", BackupTruncated);
        run("hostile files: workspace backup refuses oversized files cleanly", BackupOversized);
        run("hostile files: workspace backup refuses wrong-type files cleanly", BackupWrongType);
        run("hostile files: workspace backup refuses invalid UTF-8 and unpaired surrogate escapes cleanly", BackupInvalidUtf8);
        run("hostile files: recovery points refuse truncated files cleanly", RecoveryTruncated);
        run("hostile files: recovery points refuse a file over 4 GiB cleanly", RecoveryOversized);
        run("hostile files: recovery points refuse wrong-type files cleanly", RecoveryWrongType);
        run("hostile files: recovery points refuse invalid UTF-8 structure cleanly and review invalid text bytes as U+FFFD", RecoveryInvalidUtf8);
        run("hostile text: a character that files can't hold, in the name, user name, group or notes of a connection, never costs a saved connection (O26)", OddTextSaved);
    }

    // O26: elsewhere one such character emptied the connections file while the app said it had saved. Here a save
    // keeps every connection and its text, with U+FFFD only for half a surrogate pair, which has no UTF-8 form. A tag with one is refused and nothing is written.
    private static void OddTextSaved()
    {
        foreach (var (label, odd) in new[]
                 {
                     ("a null character", "\0"), ("a vertical tab", "\u000B"), ("an escape character", "\u001B[0m"), ("a noncharacter", "\uFFFF"),
                     ("half a surrogate pair", "\uD800"), ("a line separator", "\u2028"), ("quotes and angle brackets", "\"</a>\\"), ("a very long text", new string('é', 200_000))
                 })
        {
            var folder = Directory.CreateTempSubdirectory("rdcm-odd-text-");
            try
            {
                var path = Path.Combine(folder.FullName, "connections.json");
                var store = new ProfileStore(path);
                store.Save([Fictional(1), Fictional(2)]);
                var strange = new ConnectionProfile { Host = "odd.example.test", Name = $"Web {odd} 1", Username = $"user{odd}", Group = $"Lab {odd}", Notes = $"Note {odd} end" };
                store.Save([Fictional(1), Fictional(2), strange]);
                var read = new ProfileStore(path).Load();
                string Kept(string text) => odd == "\uD800" ? text.Replace('\uD800', '\uFFFD') : text;
                Require(read.Count == 3 && read[2].Id == strange.Id, $"With {label}, {read.Count} of 3 connections were read back.");
                Require(read[2].Name == Kept(strange.Name) && read[2].Username == Kept(strange.Username) && read[2].Notes == Kept(strange.Notes) && read[2].Group == Kept(strange.Group!),
                    $"With {label}, the text was read back changed.");
                store.Save([Fictional(1), strange]);
                Require(new ProfileStore(path).Load().Count == 2, $"With {label}, the next save lost a connection.");
                var before = File.ReadAllBytes(path);
                try
                {
                    store.Save([Fictional(1), strange, new ConnectionProfile { Host = "tag.example.test", Name = "Tagged", Tags = [$"tag{odd}x"] }]);
                    Require(new ProfileStore(path).Load().Count == 3, $"With {label} in a tag, a connection was lost.");
                }
                catch (InvalidDataException)
                {
                    Require(File.ReadAllBytes(path).SequenceEqual(before), $"With {label} in a tag, the refused save changed the file.");
                }
            }
            finally
            {
                folder.Delete(recursive: true);
            }
        }
    }

    // connections.json, as the window loads it at startup (MainWindow.LoadProfiles): a damaged file is a JsonException
    // without the reader's own text, and an object root is a newer format (D8); either way RDPlex starts with an empty list
    // and an ordinary save is refused instead of replacing the file. An unreadable file is an IOException ("The connections
    // file couldn't be read.") and a save is refused as a changed source. Read and Replaced: the file is read as it always has
    // been. With a usable backup, a damaged file is recovered from it and the next save keeps the damaged bytes as a
    // .corrupt-* copy beside the primary and the backup.
    private static void Connections(IEnumerable<(string Label, byte[]? Bytes, Outcome Outcome)> cases, byte[]? backup = null) =>
        EachCase(cases, (folder, item) =>
        {
            var (label, hostile, outcome) = item;
            var path = Path.Combine(folder, "connections.json");
            Write(path, hostile);
            var store = new ProfileStore(path);
            List<ConnectionProfile>? loaded = null;
            var error = Try(() => loaded = store.Load());
            Require(outcome switch
            {
                Outcome.Read or Outcome.Replaced => error is null && loaded!.Select(profile => profile.Host).SequenceEqual(FictionalHosts) &&
                    ReadAs(outcome, loaded!.Select(profile => profile.Name)),
                Outcome.Newer => error is NotSupportedException { Message: ConnectionsNewer } &&
                    Try(() => store.Save([Fictional(9)])) is NotSupportedException,
                Outcome.Unreadable => error is IOException && Try(() => store.Save([Fictional(9)])) is ProfileSourceChangedException,
                _ => SafeJson(error) && Try(() => store.Save([Fictional(9)])) is InvalidDataException { Message: ConnectionsDamaged }
            }, $"connections.json {label}: {Describe(error)}.");
            Require(Unchanged(path, hostile) && Directory.GetFiles(folder).Length == 1,
                $"connections.json {label}: the original changed or another file was written.");
            if (backup is null || outcome != Outcome.Damaged) return;

            File.WriteAllBytes(path + ".bak", backup);
            var recovering = new ProfileStore(path);
            var recovered = recovering.Load();
            Require(recovering.RecoveredFromBackup && recovering.PreservedCorruptPath == path && Unchanged(path, hostile),
                $"connections.json {label}: the backup wasn't used, or loading it changed the damaged file.");
            recovering.Save(recovered);
            Require(Directory.GetFiles(folder, "connections.json.corrupt-*.json") is [var kept] && Unchanged(kept, hostile) &&
                Unchanged(path + ".bak", backup) && Directory.GetFiles(folder).Length == 3,
                $"connections.json {label}: the next save didn't keep the damaged bytes aside, or wrote another file.");
        });

    private static void ConnectionsTruncated()
    {
        var sample = ConnectionsFile.Value;
        Connections([("unchanged", sample, Outcome.Read), .. Truncated(sample, "fictional-1").Select(item => (item.Label, item.Bytes, Outcome.Damaged))],
            backup: sample);
    }

    // No size limit, but File.ReadAllBytes refuses a file past the largest array before it reads or allocates anything.
    private static void ConnectionsOversized() => Connections([("over 4 GiB", null, Outcome.Unreadable)]);

    private static void ConnectionsWrongType()
    {
        (string, byte[]?)[] damaged =
        [
            ("an array of numbers", Utf8("[1, 2]")),
            ("a number where a name goes", Utf8("""[{"Name":1,"Host":"fictional-1.example.test"}]""")),
            ("text where the port goes", Utf8("""[{"Name":"Fictional 1","Host":"fictional-1.example.test","Port":"3389"}]""")),
            ("a port no integer holds", Utf8("""[{"Name":"Fictional 1","Host":"fictional-1.example.test","Port":99999999999}]""")),
            ("an object where the tags go", Utf8("""[{"Name":"Fictional 1","Host":"fictional-1.example.test","Tags":{"Fictional":true}}]""")),
            ("an identifier that isn't one", Utf8("""[{"Id":"fictional","Name":"Fictional 1","Host":"fictional-1.example.test"}]""")),
            ("null", Utf8("null")), ("a string", Utf8("\"Fictional 1\"")), ("a number", Utf8("42")),
            ("an .rdp file", Utf8(RdpText)), ("an .rdg file", Utf8(RdgText)), ("a PNG image", Png),
            ("a ZIP archive", Zip(("connections.json", ConnectionsFile.Value)))
        ];
        (string, byte[]?)[] newer =
        [
            ("an object", Utf8("""{"Name":"Fictional 1","Host":"fictional-1.example.test"}""")),
            ("settings.json", SettingsFile.Value), ("templates.json", TemplatesFile.Value), ("savedviews.json", ViewsFile.Value)
        ];
        Connections([.. damaged.Select(item => (item.Item1, item.Item2, Outcome.Damaged)), .. newer.Select(item => (item.Item1, item.Item2, Outcome.Newer))]);
    }

    private static void ConnectionsInvalidUtf8()
    {
        var sample = ConnectionsFile.Value;
        Connections([.. BrokenStructure(sample).Concat(BadEscapes(sample, "Name")).Select(item => (item.Label, item.Bytes, Outcome.Damaged)),
            .. BrokenText(sample).Select(item => (item.Label, item.Bytes, Outcome.Replaced)),
            .. Utf16(sample).Select(item => (item.Label, item.Bytes, Outcome.Read))]);
    }

    // settings.json, as the window loads it at startup (MainWindow.LoadSettings): a damaged file is a JsonException without
    // the reader's own text, after a verified copy of its bytes at settings.json.invalid, which the notice names; a versioned
    // envelope is an unsupported format, left in place and never saved over. RDPlex then uses default preferences.
    private static void Settings(IEnumerable<(string Label, byte[]? Bytes, Outcome Outcome)> cases) => EachCase(cases, (folder, item) =>
    {
        var (label, hostile, outcome) = item;
        var path = Path.Combine(folder, "settings.json");
        Write(path, hostile);
        var store = new AppSettingsStore(path);
        AppSettings? loaded = null;
        var error = Try(() => loaded = store.Load());
        Require(outcome switch
        {
            Outcome.Read or Outcome.Replaced => error is null && loaded is { Appearance: "Dark", CollapsedGroups: [var group] } &&
                ReadAs(outcome, [group]) && loaded.FavoriteProfileIds.SequenceEqual([FictionalId]) && Directory.GetFiles(folder).Length == 1,
            Outcome.Newer => error is NotSupportedException { Message: SettingsUnsupported } &&
                Try(() => store.Save(new AppSettings())) is SettingsSaveBlockedException && Directory.GetFiles(folder).Length == 1,
            _ => SafeJson(error) && store.PreservedInvalidPath == store.InvalidCopyPath && Unchanged(store.InvalidCopyPath, hostile) &&
                Directory.GetFiles(folder).Length == 2
        }, $"settings.json {label}: {Describe(error)}.");
        Require(Unchanged(path, hostile), $"settings.json {label}: the original changed.");
    });

    private static void SettingsTruncated()
    {
        var sample = SettingsFile.Value;
        Settings([("unchanged", sample, Outcome.Read), .. Truncated(sample, "Appearance").Select(item => (item.Label, item.Bytes, Outcome.Damaged))]);
    }

    private static void SettingsWrongType()
    {
        (string, byte[]?)[] damaged =
        [
            ("an array", Utf8("[]")), ("an array holding the preferences", Utf8("""[{"Appearance":"Dark"}]""")),
            ("a number where the appearance goes", Utf8("""{"Appearance":1}""")),
            ("text where the sidebar width goes", Utf8("""{"SidebarWidth":"wide"}""")),
            ("text where the favourites go", Utf8("""{"FavoriteProfileIds":"Fictional"}""")),
            ("a connection time before year 1 in UTC", Utf8(
                $$"""{"RecentConnections":[{"ProfileId":"{{FictionalId}}","LastConnected":"0001-01-01T00:00:00+14:00"}]}""")),
            ("a connection time after year 9999 in UTC", Utf8(
                $$"""{"ConnectionDates":[{"ProfileId":"{{FictionalId}}","LastConnected":"9999-12-31T23:59:59-14:00"}]}""")),
            ("null", Utf8("null")), ("a string", Utf8("\"Dark\"")), ("a number", Utf8("42")),
            ("connections.json", ConnectionsFile.Value), ("an .rdp file", Utf8(RdpText)), ("a PNG image", Png),
            ("a ZIP archive", Zip(("settings.json", SettingsFile.Value)))
        ];
        (string, byte[]?)[] unsupported = [("templates.json", TemplatesFile.Value), ("savedviews.json", ViewsFile.Value)];
        Settings([.. damaged.Select(item => (item.Item1, item.Item2, Outcome.Damaged)), .. unsupported.Select(item => (item.Item1, item.Item2, Outcome.Newer))]);
    }

    private static void SettingsInvalidUtf8()
    {
        var sample = SettingsFile.Value;
        Settings([.. BrokenStructure(sample).Concat(BadEscapes(sample, "Appearance")).Select(item => (item.Label, item.Bytes, Outcome.Damaged)),
            .. BrokenText(sample).Select(item => (item.Label, item.Bytes, Outcome.Replaced)),
            .. Utf16(sample).Select(item => (item.Label, item.Bytes, Outcome.Read))]);
    }

    // templates.json, as Template Manager and the connection editor load it: an InvalidDataException or NotSupportedException
    // whose message Template Manager shows as it is (TemplateManagerDialog.TemplateError); the editor carries on without
    // templates. A null message means the fictional template loads. With a usable backup, a damaged file is recovered from
    // it and the next save keeps the damaged bytes as a .corrupt-* copy beside the primary and the backup.
    private static void Templates(IEnumerable<(string Label, byte[]? Bytes, string? Expected)> cases, byte[]? backup = null) =>
        EachCase(cases, (folder, item) =>
        {
            var (label, hostile, expected) = item;
            var path = Path.Combine(folder, "templates.json");
            Write(path, hostile);
            IReadOnlyList<ConnectionTemplate>? loaded = null;
            var error = Try(() => loaded = new TemplateStore(path).Load());
            Require(expected is null ? error is null && loaded is [{ Name: "Fictional café" }]
                : error is InvalidDataException or NotSupportedException && error.Message == expected &&
                  TemplateManagerDialog.TemplateError(error) == expected,
                $"templates.json {label}: {Describe(error)}.");
            Require(Unchanged(path, hostile) && Directory.GetFiles(folder).Length == 1,
                $"templates.json {label}: the original changed or another file was written.");
            if (backup is null || expected is null) return;

            File.WriteAllBytes(path + ".bak", backup);
            var recovering = new TemplateStore(path);
            var recovered = recovering.Load();
            Require(recovering.RecoveredFromBackup && recovered is [{ Name: "Fictional café" }] && Unchanged(path, hostile),
                $"templates.json {label}: the backup wasn't used, or loading it changed the damaged file.");
            recovering.Save(recovered);
            Require(Directory.GetFiles(folder, "templates.json.corrupt-*") is [var kept] && Unchanged(kept, hostile) &&
                Unchanged(path + ".bak", backup) && Directory.GetFiles(folder).Length == 3,
                $"templates.json {label}: the next save didn't keep the damaged bytes aside, or wrote another file.");
        });

    private static void TemplatesTruncated()
    {
        var sample = TemplatesFile.Value;
        Templates([("unchanged", sample, null), .. Truncated(sample, "3389").Select(item => (item.Label, item.Bytes, (string?)TemplatesInvalid))],
            backup: sample);
    }

    // Not a huge file: Load hashes the whole primary before it checks the size, so it reads every byte (without holding them).
    private static void TemplatesOversized() =>
        Templates([("one byte over its limit", Padded(TemplatesFile.Value, TemplateLimit), "The template file is too large.")]);

    private static void TemplatesWrongType()
    {
        string Template(string members) => $$"""{"Version":1,"Templates":[{"Id":"{{FictionalId}}",{{members}}}]}""";
        Templates(new (string, byte[]?, string?)[]
        {
            ("an array", Utf8("[]"), TemplatesMissing),
            ("text where the version goes", Utf8("""{"Version":"1","Templates":[]}"""), TemplatesMissing),
            ("a fraction where the version goes", Utf8("""{"Version":1.5,"Templates":[]}"""), TemplatesMissing),
            ("no templates list", Utf8("""{"Version":1}"""), "The template file has no templates list."),
            ("an object where the list goes", Utf8("""{"Version":1,"Templates":{}}"""), TemplatesInvalid),
            ("a number where a name goes", Utf8(Template("""
                "Name":1,"Port":3389,"Group":"Fictional lab"
                """)), TemplatesInvalid),
            ("text where the port goes", Utf8(Template("""
                "Name":"Fictional 1","Port":"3389","Group":"Fictional lab"
                """)), TemplatesInvalid),
            ("a port out of range", Utf8(Template("""
                "Name":"Fictional 1","Port":0,"Group":"Fictional lab"
                """)), "Enter a port between 1 and 65535."),
            ("an empty entry", Utf8("""{"Version":1,"Templates":[null]}"""), "The template file contains an empty entry."),
            ("null", Utf8("null"), TemplatesMissing), ("a string", Utf8("\"Fictional\""), TemplatesMissing),
            ("connections.json", ConnectionsFile.Value, TemplatesMissing), ("settings.json", SettingsFile.Value, TemplatesMissing),
            ("savedviews.json", ViewsFile.Value, TemplatesInvalid), ("an .rdp file", Utf8(RdpText), TemplatesInvalid),
            ("a PNG image", Png, TemplatesInvalid), ("a ZIP archive", Zip(("templates.json", TemplatesFile.Value)), TemplatesInvalid)
        });
    }

    // Read byte for byte: invalid UTF-8 anywhere, and UTF-16, are invalid JSON. The list's member name follows "Version",
    // so looking the version up passes over it.
    private static void TemplatesInvalidUtf8()
    {
        var sample = TemplatesFile.Value;
        Templates(BrokenStructure(sample).Concat(BrokenText(sample)).Concat(Utf16(sample)).Concat(BadEscapes(sample, "Templates"))
            .Select(item => (item.Label, item.Bytes, (string?)TemplatesInvalid)));
    }

    // savedviews.json, as the window and Saved Views load it: an InvalidDataException or NotSupportedException whose message
    // the notice or Saved Views shows as it is (SavedViewsDialog.StoreError). A null message means the fictional view loads.
    // With a usable backup, a damaged file is recovered from it and the next save keeps the damaged bytes as a .corrupt-* copy
    // beside the primary and the backup.
    private static void Views(IEnumerable<(string Label, byte[]? Bytes, string? Expected)> cases, byte[]? backup = null) =>
        EachCase(cases, (folder, item) =>
        {
            var (label, hostile, expected) = item;
            var path = Path.Combine(folder, "savedviews.json");
            Write(path, hostile);
            IReadOnlyList<SavedView>? loaded = null;
            var error = Try(() => loaded = new SavedViewStore(path).Load());
            Require(expected is null ? error is null && loaded is [{ Name: "Fictional café" }]
                : error is InvalidDataException or NotSupportedException && error.Message == expected &&
                  SavedViewsDialog.StoreError(error) == expected,
                $"savedviews.json {label}: {Describe(error)}.");
            Require(Unchanged(path, hostile) && Directory.GetFiles(folder).Length == 1,
                $"savedviews.json {label}: the original changed or another file was written.");
            if (backup is null || expected is null) return;

            File.WriteAllBytes(path + ".bak", backup);
            var recovering = new SavedViewStore(path);
            var recovered = recovering.Load();
            Require(recovering.RecoveredFromBackup && recovered is [{ Name: "Fictional café" }] && Unchanged(path, hostile),
                $"savedviews.json {label}: the backup wasn't used, or loading it changed the damaged file.");
            recovering.Save(recovered);
            Require(Directory.GetFiles(folder, "savedviews.json.corrupt-*") is [var kept] && Unchanged(kept, hostile) &&
                Unchanged(path + ".bak", backup) && Directory.GetFiles(folder).Length == 3,
                $"savedviews.json {label}: the next save didn't keep the damaged bytes aside, or wrote another file.");
        });

    private static void ViewsTruncated()
    {
        var sample = ViewsFile.Value;
        Views([("unchanged", sample, null), .. Truncated(sample, "tag:Fictional").Select(item => (item.Label, item.Bytes, (string?)ViewsInvalid))],
            backup: sample);
    }

    private static void ViewsOversized() => Views(new (string, byte[]?, string?)[]
    {
        ("one byte over its limit", Padded(ViewsFile.Value, SavedViewLimit), "The saved views file is too large."),
        ("over 4 GiB", null, "The saved views file is too large.")
    });

    private static void ViewsWrongType()
    {
        string View(string members) => $$"""{"Version":1,"Views":[{"Id":"{{FictionalId}}",{{members}}}]}""";
        Views(new (string, byte[]?, string?)[]
        {
            ("an array", Utf8("[]"), ViewsVersion),
            ("text where the version goes", Utf8("""{"Version":"1","Views":[]}"""), ViewsVersion),
            ("no views list", Utf8("""{"Version":1}"""), ViewsInvalid),
            ("an object where the list goes", Utf8("""{"Version":1,"Views":{}}"""), ViewsInvalid),
            ("a number where a name goes", Utf8(View("""
                "Name":1,"Search":"","Mode":0
                """)), ViewsInvalid),
            ("text where the list mode goes", Utf8(View("""
                "Name":"Fictional 1","Search":"","Mode":"All"
                """)), ViewsInvalid),
            ("an undefined list mode", Utf8(View("""
                "Name":"Fictional 1","Search":"","Mode":7
                """)), "Choose a connection list."),
            ("an empty entry", Utf8("""{"Version":1,"Views":[null]}"""), "The saved views file contains an empty entry."),
            ("null", Utf8("null"), ViewsVersion), ("a string", Utf8("\"Fictional\""), ViewsVersion),
            ("connections.json", ConnectionsFile.Value, ViewsVersion), ("settings.json", SettingsFile.Value, ViewsVersion),
            ("templates.json", TemplatesFile.Value, ViewsInvalid), ("an .rdp file", Utf8(RdpText), ViewsInvalid),
            ("a PNG image", Png, ViewsInvalid), ("a ZIP archive", Zip(("savedviews.json", ViewsFile.Value)), ViewsInvalid)
        });
    }

    // Read byte for byte, after a UTF-8 BOM: invalid UTF-8 anywhere, and UTF-16, are invalid JSON. The list's member name
    // follows "Version", so looking the version up passes over it.
    private static void ViewsInvalidUtf8()
    {
        var sample = ViewsFile.Value;
        Views(BrokenStructure(sample).Concat(BrokenText(sample)).Concat(Utf16(sample)).Concat(BadEscapes(sample, "Views"))
            .Select(item => (item.Label, item.Bytes, (string?)ViewsInvalid)));
    }

    // One .json file, as Import connections reads it (MainWindow.ImportFiles through PreviewImport): a JsonException, shown
    // as NotAnExport, or an InvalidDataException whose message is shown. A null message means the review lists the two
    // fictional connections as written; ReadWithReplacement, with U+FFFD for the invalid bytes. Nothing is written: the saved
    // connections, recovery points and the selected file are unchanged.
    private static void JsonImport(IEnumerable<(string Label, byte[]? Bytes, string? Expected)> cases) => EachCase(cases, (folder, item) =>
    {
        var (label, hostile, expected) = item;
        var (store, current, saved) = SavedConnections(folder);
        var import = Path.Combine(folder, "import.json");
        Write(import, hostile);
        ProfileChangePlan? plan = null;
        var error = Try(() => plan = store.PreviewImport(current, import));
        var shown = error switch { JsonException => NotAnExport, InvalidDataException => error.Message, _ => null };
        Require(expected is null or ReadWithReplacement
                ? error is null && plan is { CanApply: true, Rows.Count: 2 } &&
                  ReadAs(expected is null ? Outcome.Read : Outcome.Replaced,
                      plan.After.Where(profile => FictionalHosts.Contains(profile.Host)).Select(profile => profile.Name))
                : shown == expected,
            $"JSON import {label}: {Describe(error)}.");
        Require(Unchanged(store.FilePath, saved) && Unchanged(import, hostile) && Directory.GetFileSystemEntries(folder).Length == 2,
            $"JSON import {label}: a file changed or was written.");
    });

    private static void JsonImportTruncated() =>
        JsonImport([("unchanged", ExportFile.Value, null), .. Truncated(ExportFile.Value, "fictional-1").Select(item => (item.Label, item.Bytes, (string?)NotAnExport))]);

    private static void JsonImportOversized()
    {
        const string tooLarge = "Choose a connection export no larger than 32 MiB.";
        JsonImport(new (string, byte[]?, string?)[]
        {
            ("one byte over its limit", Padded(ExportFile.Value, ProfileStore.MaxImportBytes), tooLarge), ("over 4 GiB", null, tooLarge)
        });
    }

    private static void JsonImportWrongType() => JsonImport(new (string, byte[]?)[]
    {
        ("an object", Utf8("""{"Name":"Fictional 1","Host":"fictional-1.example.test"}""")), ("an array of numbers", Utf8("[1, 2]")),
        ("a number where a name goes", Utf8("""[{"Name":1,"Host":"fictional-1.example.test"}]""")),
        ("text where the port goes", Utf8("""[{"Name":"Fictional 1","Host":"fictional-1.example.test","Port":"3389"}]""")),
        ("null", Utf8("null")), ("a string", Utf8("\"Fictional 1\"")), ("settings.json", SettingsFile.Value),
        ("templates.json", TemplatesFile.Value), ("savedviews.json", ViewsFile.Value), ("an .rdp file", Utf8(RdpText)),
        ("a PNG image", Png), ("a ZIP archive", Zip(("import.json", ExportFile.Value)))
    }.Select(item => (item.Item1, item.Item2, (string?)NotAnExport)));

    private static void JsonImportInvalidUtf8()
    {
        var sample = ExportFile.Value;
        JsonImport([.. BrokenStructure(sample).Concat(BadEscapes(sample, "Name")).Select(item => (item.Label, item.Bytes, (string?)NotAnExport)),
            .. BrokenText(sample).Select(item => (item.Label, item.Bytes, (string?)ReadWithReplacement)),
            .. Utf16(sample).Select(item => (item.Label, item.Bytes, (string?)null))]);
    }

    // .rdp, .rdg and mRemoteNG files, as Import connections reads them (MainWindow.ImportFiles through PreviewRdpImport): the
    // review lists the file as skipped with its usual reason and has nothing to apply. A null reason means the review offers
    // the fictional connection. Nothing is written: the saved connections and the selected file are unchanged.
    private static void FileImport(string extension, IEnumerable<(string Label, byte[]? Bytes, string? Expected)> cases) =>
        EachCase(cases, (folder, item) =>
        {
            var (label, hostile, expected) = item;
            var (store, current, saved) = SavedConnections(folder);
            var import = Path.Combine(folder, "import" + extension);
            Write(import, hostile);
            ProfileChangePlan? plan = null;
            var error = Try(() => plan = store.PreviewRdpImport(current, [import]));
            Require(error is null && (expected is null ? plan is { CanApply: true, Rows: [{ Action: not "Skip" }] }
                    : plan is { CanApply: false, Rows: [{ Action: "Skip" } row] } && row.Reason == expected),
                $"{extension} import {label}: {Describe(error)} {string.Join(" / ", plan?.Rows.Select(row => row.Reason) ?? [])}");
            Require(Unchanged(store.FilePath, saved) && Unchanged(import, hostile) && Directory.GetFileSystemEntries(folder).Length == 2,
                $"{extension} import {label}: a file changed or was written.");
        });

    private static void RdpTruncated()
    {
        var sample = Utf8(RdpText);
        string?[] reasons = [RdpFileImport.NoAddressReason, RdpFileImport.NoAddressReason, RdpFileImport.NoAddressReason,
            RdpFileImport.NotTextReason, RdpFileImport.LineBreakReason];
        FileImport(".rdp", [("unchanged", sample, null), .. Truncated(sample, "full address").Select((item, index) => (item.Label, item.Bytes, reasons[index]))]);
    }

    private static void RdpOversized() => FileImport(".rdp", new (string, byte[]?, string?)[]
    {
        ("one byte over its limit", Padded(Utf8(RdpText), RdpFileImport.MaxFileBytes), RdpFileImport.TooLargeReason),
        ("over 4 GiB", null, RdpFileImport.TooLargeReason)
    });

    private static void RdpWrongType() => FileImport(".rdp", new (string, byte[]?, string?)[]
    {
        ("text where the port goes", Utf8("full address:s:fictional-1.example.test\r\nserver port:i:fictional\r\n"), RdpFileImport.InvalidPortReason),
        ("connections.json", ConnectionsFile.Value, RdpFileImport.NoAddressReason), ("settings.json", SettingsFile.Value, RdpFileImport.NoAddressReason),
        ("an .rdg file", Utf8(RdgText), RdpFileImport.NoAddressReason), ("a PNG image", Png, RdpFileImport.NotTextReason),
        ("a ZIP archive", Zip(("import.rdp", Utf8(RdpText))), RdpFileImport.NotTextReason)
    });

    private static void RdpInvalidUtf8()
    {
        var sample = Utf8(RdpText);
        FileImport(".rdp", BrokenStructure(sample).Concat(BrokenText(sample)).Select(item => (item.Label, item.Bytes, (string?)RdpFileImport.NotTextReason)));
    }

    private static void RdgTruncated()
    {
        var sample = Utf8(RdgText);
        FileImport(".rdg", [("unchanged", sample, null),
            .. Truncated(sample, "fictional-1").Select(item => (item.Label, item.Bytes, (string?)RdgFileImport.MalformedReason))]);
    }

    private static void RdgOversized() => FileImport(".rdg", new (string, byte[]?, string?)[]
    {
        ("one byte over its limit", Padded(Utf8(RdgText), RdgFileImport.MaxFileBytes), RdgFileImport.TooLargeReason),
        ("over 4 GiB", null, RdgFileImport.TooLargeReason)
    });

    private static void RdgWrongType() => FileImport(".rdg", new (string, byte[]?, string?)[]
    {
        ("text where the port goes", Utf8(RdgText.Replace("</properties></server>",
            "</properties><connectionSettings inherit=\"None\"><port>fictional</port></connectionSettings></server>")), RdgFileImport.InvalidPortReason),
        ("an mRemoteNG file", Utf8(MremotengText), RdgFileImport.NotRdcmanReason),
        ("connections.json", ConnectionsFile.Value, RdgFileImport.MalformedReason), ("an .rdp file", Utf8(RdpText), RdgFileImport.MalformedReason),
        ("a PNG image", Png, RdgFileImport.MalformedReason), ("a ZIP archive", Zip(("import.rdg", Utf8(RdgText))), RdgFileImport.MalformedReason)
    });

    private static void RdgInvalidUtf8()
    {
        var sample = Utf8(RdgText);
        FileImport(".rdg", BrokenStructure(sample).Concat(BrokenText(sample))
            .Append((Label: "an unpaired surrogate character reference", Bytes: Utf8(RdgText.Replace("é", "&#xDC00;"))))
            .Select(item => (item.Label, item.Bytes, (string?)RdgFileImport.MalformedReason)));
    }

    private static void MremotengTruncated()
    {
        var sample = Utf8(MremotengText);
        FileImport(".xml", [("unchanged", sample, null),
            .. Truncated(sample, "fictional-1").Select(item => (item.Label, item.Bytes, (string?)MremotengFileImport.MalformedReason))]);
    }

    private static void MremotengOversized() => FileImport(".xml", new (string, byte[]?, string?)[]
    {
        ("one byte over its limit", Padded(Utf8(MremotengText), MremotengFileImport.MaxFileBytes), MremotengFileImport.TooLargeReason),
        ("over 4 GiB", null, MremotengFileImport.TooLargeReason)
    });

    private static void MremotengWrongType() => FileImport(".xml", new (string, byte[]?, string?)[]
    {
        ("text where the port goes", Utf8(MremotengText.Replace("Port=\"3389\"", "Port=\"fictional\"")), MremotengFileImport.InvalidPortReason),
        ("an unknown node type", Utf8(MremotengText.Replace("Type=\"Connection\"", "Type=\"Fictional\"")), MremotengFileImport.UnknownKindReason),
        ("an .rdg file", Utf8(RdgText), MremotengFileImport.NotMremotengReason),
        ("connections.json", ConnectionsFile.Value, MremotengFileImport.MalformedReason), ("an .rdp file", Utf8(RdpText), MremotengFileImport.MalformedReason),
        ("a PNG image", Png, MremotengFileImport.MalformedReason), ("a ZIP archive", Zip(("confCons.xml", Utf8(MremotengText))), MremotengFileImport.MalformedReason)
    });

    private static void MremotengInvalidUtf8()
    {
        var sample = Utf8(MremotengText);
        FileImport(".xml", BrokenStructure(sample).Concat(BrokenText(sample))
            .Append((Label: "an unpaired surrogate character reference", Bytes: Utf8(MremotengText.Replace("é", "&#xDC00;"))))
            .Select(item => (item.Label, item.Bytes, (string?)MremotengFileImport.MalformedReason)));
    }

    // A workspace backup, as WorkspaceBackupArchive.Verify reads it from disk (the exporter's read-back and the stream overload
    // the recovery tooling uses run the same Read): a WorkspaceBackupException with the Verification problem and its usual
    // message. The file is unchanged.
    private static void Backup(IEnumerable<(string Label, byte[]? Bytes)> cases) => EachCase(cases, (folder, item) =>
    {
        var (label, hostile) = item;
        var path = Path.Combine(folder, "fictional.rdcmbackup");
        Write(path, hostile);
        var error = Try(() => WorkspaceBackupArchive.Verify(path, CancellationToken.None));
        Require(error is WorkspaceBackupException { Problem: BackupProblem.Verification, Message: BackupUnverified },
            $"workspace backup {label}: {Describe(error)}.");
        Require(Unchanged(path, hostile) && Directory.GetFileSystemEntries(folder).Length == 1,
            $"workspace backup {label}: the file changed or another was written.");
    });

    private static void BackupTruncated()
    {
        var (archive, entries) = BackupSample();
        var central = archive.AsSpan().IndexOf("PK\u0001\u0002"u8);
        var profiles = Entry(entries, "profiles.json");
        var templates = Entry(entries, "templates.json");
        Backup([("empty", []), ("the first byte only", archive[..1]), ("cut inside a payload", archive[..(central / 2)]),
            ("cut inside the central directory", archive[..(central + 10)]),
            ("profiles.json cut inside a UTF-8 sequence", WithPayload(entries, "profiles.json", profiles[..(Array.FindIndex(profiles, value => value >= 0xC2) + 1)])),
            ("templates.json cut inside a token", WithPayload(entries, "templates.json", templates[..(templates.AsSpan().IndexOf("3389"u8) + 2)]))]);
    }

    // 48 MiB and one byte is already refused (WorkspaceBackupChecks.AdversarialArchives).
    private static void BackupOversized()
    {
        var (_, entries) = BackupSample();
        Backup([("over 4 GiB", null),
            ("templates.json one byte over its limit", WithPayload(entries, "templates.json", Padded(Entry(entries, "templates.json"), TemplateLimit)))]);
    }

    private static void BackupWrongType()
    {
        var (_, entries) = BackupSample();
        var profiles = JsonNode.Parse(Entry(entries, "profiles.json"))!;
        profiles[0]!["Name"] = 1;
        // One connection, as the manifest counts, so only its shape can refuse it.
        var connections = JsonNode.Parse(ConnectionsFile.Value)!.AsArray();
        connections.RemoveAt(1);
        Backup([("a PNG image", Png), ("a ZIP of connections.json", Zip(("connections.json", ConnectionsFile.Value))),
            ("a JSON export", ExportFile.Value), ("profiles.json holding an object", WithPayload(entries, "profiles.json", Utf8("{}"))),
            ("profiles.json holding connections.json", WithPayload(entries, "profiles.json", Utf8(connections.ToJsonString()))),
            ("preferences.json holding an array", WithPayload(entries, "preferences.json", Utf8("[]"))),
            ("templates.json holding the saved views", WithPayload(entries, "templates.json", Entry(entries, "savedviews.json"))),
            ("a number where a profile name goes", WithPayload(entries, "profiles.json", Utf8(profiles.ToJsonString())))]);
    }

    // An unpaired surrogate escape in a member name is checked before the typed reader runs (PreflightPayload).
    private static void BackupInvalidUtf8()
    {
        var (_, entries) = BackupSample();
        byte[] Changed(string name, string find, byte[] replacement)
        {
            var data = Entry(entries, name);
            var at = data.AsSpan().IndexOf(Encoding.UTF8.GetBytes(find));
            Require(at >= 0, $"The fictional {name} has no {find}.");
            return WithPayload(entries, name, [.. data[..at], .. replacement, .. data[(at + Encoding.UTF8.GetByteCount(find))..]]);
        }
        var profiles = Entry(entries, "profiles.json");
        Backup([("an overlong character in a template name", Changed("templates.json", "é", [0xC0, 0xAF])),
            ("a lone continuation byte in a saved view name", Changed("savedviews.json", "é", [0x80])),
            ("a UTF-8 BOM before preferences.json", WithPayload(entries, "preferences.json", [0xEF, 0xBB, 0xBF, .. Entry(entries, "preferences.json")])),
            ("profiles.json as UTF-16 with a BOM", WithPayload(entries, "profiles.json", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(Encoding.UTF8.GetString(profiles))])),
            ("an unpaired surrogate escape in a profile member name", Changed("profiles.json", "\"Name\"", Utf8("\"\\uDC00Name\""))),
            ("an unpaired surrogate escape in the templates list name", Changed("templates.json", "\"Templates\"", Utf8("\"\\uDC00Templates\""))),
            ("an unpaired surrogate escape in a profile name", Changed("profiles.json", "é", Utf8("\\uDC00")))]);
    }

    // A recovery point whose name matches its bytes, so it passes the integrity check, as Restore connection profiles previews
    // it (ProfileReviewDialog.RecoveryPoints_SelectionChanged): damaged content is a JsonException and an unreadable file an
    // IOException, which the review shows as "This recovery point could not be read or verified."; Read and Replaced: the
    // point is reviewed as it always has been. Nothing is written: the saved connections and the point are unchanged.
    private static void RecoveryPoints(IEnumerable<(string Label, byte[]? Bytes, Outcome Outcome)> cases) => EachCase(cases, (folder, item) =>
    {
        var (label, hostile, outcome) = item;
        var (store, current, saved) = SavedConnections(folder);
        var recovery = Directory.CreateDirectory(Path.Combine(folder, "profile-recovery")).FullName;
        var timestamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd'T'HHmmssfffffff'Z'", CultureInfo.InvariantCulture);
        var hash = hostile is null ? new string('0', 64) : Convert.ToHexString(SHA256.HashData(hostile));
        var path = Path.Combine(recovery, $"{timestamp}-{Guid.NewGuid():N}-{hash}.json");
        Write(path, hostile);
        ProfileChangePlan? plan = null;
        var error = Try(() => plan = store.PreviewRestore(current, store.GetRecoveryPoints().Single()));
        Require(outcome switch
        {
            Outcome.Read or Outcome.Replaced => error is null && plan!.After.Select(profile => profile.Host).SequenceEqual(FictionalHosts) &&
                ReadAs(outcome, plan.After.Select(profile => profile.Name)),
            Outcome.Unreadable => error is IOException,
            _ => error is JsonException
        }, $"recovery point {label}: {Describe(error)}.");
        Require(Unchanged(store.FilePath, saved) && Unchanged(path, hostile) && Directory.GetFiles(recovery).Length == 1,
            $"recovery point {label}: a file changed or was written.");
    });

    private static void RecoveryTruncated()
    {
        var sample = ConnectionsFile.Value;
        RecoveryPoints([("unchanged", sample, Outcome.Read), .. Truncated(sample, "fictional-1").Select(item => (item.Label, item.Bytes, Outcome.Damaged))]);
    }

    // No size limit, but File.ReadAllBytes refuses a file past the largest array before it reads or allocates anything.
    private static void RecoveryOversized() => RecoveryPoints([("over 4 GiB", null, Outcome.Unreadable)]);

    private static void RecoveryWrongType() => RecoveryPoints(new (string, byte[]?)[]
    {
        ("an object", Utf8("""{"Name":"Fictional 1","Host":"fictional-1.example.test"}""")), ("an array of numbers", Utf8("[1, 2]")),
        ("a number where a name goes", Utf8("""[{"Name":1,"Host":"fictional-1.example.test"}]""")), ("null", Utf8("null")),
        ("settings.json", SettingsFile.Value), ("templates.json", TemplatesFile.Value), ("a PNG image", Png),
        ("a ZIP archive", Zip(("connections.json", ConnectionsFile.Value)))
    }.Select(item => (item.Item1, item.Item2, Outcome.Damaged)));

    private static void RecoveryInvalidUtf8()
    {
        var sample = ConnectionsFile.Value;
        RecoveryPoints([.. BrokenStructure(sample).Concat(BadEscapes(sample, "Name")).Select(item => (item.Label, item.Bytes, Outcome.Damaged)),
            .. BrokenText(sample).Select(item => (item.Label, item.Bytes, Outcome.Replaced)),
            .. Utf16(sample).Select(item => (item.Label, item.Bytes, Outcome.Read))]);
    }

    // Empty, the first byte only, cut inside a token, cut inside a multi-byte UTF-8 sequence, and without the last byte.
    private static (string Label, byte[]? Bytes)[] Truncated(byte[] valid, string token)
    {
        var multibyte = Array.FindIndex(valid, value => value >= 0xC2);
        var at = valid.AsSpan().IndexOf(Encoding.UTF8.GetBytes(token));
        Require(multibyte > 0 && at > 0, $"The fictional sample has no multi-byte character or no {token} to cut.");
        return [("empty", []), ("the first byte only", valid[..1]), ($"cut inside {token}", valid[..(at + token.Length / 2)]),
            ("cut inside a UTF-8 sequence", valid[..(multibyte + 1)]), ("without its last byte", valid[..^1])];
    }

    // Invalid UTF-8 in the structure: an overlong first character, a lone continuation byte first, a UTF-8 BOM then bytes
    // that are never UTF-8, and a UTF-16 BOM then an unpaired surrogate.
    private static (string Label, byte[]? Bytes)[] BrokenStructure(byte[] valid) =>
    [
        ("an overlong first character", [(byte)(0xC0 | valid[0] >> 6), (byte)(0x80 | valid[0] & 0x3F), .. valid[1..]]),
        ("a lone continuation byte first", [0x80, .. valid]),
        ("a UTF-8 BOM then garbage", [0xEF, 0xBB, 0xBF, 0xFF, 0xFE, 0xFD, .. valid]),
        ("a UTF-16 BOM then an unpaired surrogate", [0xFF, 0xFE, 0x00, 0xD8, .. Encoding.Unicode.GetBytes(Encoding.UTF8.GetString(valid))])
    ];

    // Invalid UTF-8 inside a text value, in place of the sample's first "é": overlong sequences, a lone continuation byte,
    // a cut sequence, an encoded surrogate and a byte that is never UTF-8.
    private static (string Label, byte[]? Bytes)[] BrokenText(byte[] valid)
    {
        var at = valid.AsSpan().IndexOf("é"u8);
        Require(at > 0, "The fictional sample has no é to replace.");
        (string, byte[]?) With(string label, byte[] bad) => (label + " in a text value", [.. valid[..at], .. bad, .. valid[(at + 2)..]]);
        return [With("an overlong '/'", [0xC0, 0xAF]), With("an overlong three-byte sequence", [0xE0, 0x80, 0xAF]),
            With("a lone continuation byte", [0x80]), With("a cut sequence", [0xE2, 0x82]),
            With("an encoded surrogate", [0xED, 0xA0, 0x80]), With("a byte that is never UTF-8", [0xFF])];
    }

    // JSON's spelling of invalid UTF-16: an unpaired surrogate escape in the first such member name, and in place of the first
    // "é". The reader accepts both; only unescaping them fails.
    private static (string Label, byte[]? Bytes)[] BadEscapes(byte[] valid, string member)
    {
        var name = valid.AsSpan().IndexOf(Utf8($"\"{member}\""));
        var text = valid.AsSpan().IndexOf("é"u8);
        Require(name > 0 && text > 0, $"The fictional sample has no {member} member or no é to replace.");
        return [("an unpaired surrogate escape in a member name", [.. valid[..(name + 1)], .. "\\uDC00"u8, .. valid[(name + 1)..]]),
            ("an unpaired surrogate escape in a text value", [.. valid[..text], .. "\\uDC00"u8, .. valid[(text + 2)..]])];
    }

    // Read: the names hold the sample's "é". Replaced: one holds U+FFFD instead, where the invalid bytes were.
    private static bool ReadAs(Outcome outcome, IEnumerable<string> names) => outcome == Outcome.Read
        ? names.Any(name => name.Contains('é')) && !names.Any(name => name.Contains('\uFFFD'))
        : names.Any(name => name.Contains('\uFFFD'));

    // The same text as UTF-16 LE and BE, each with its BOM.
    private static (string Label, byte[]? Bytes)[] Utf16(byte[] valid)
    {
        var text = Encoding.UTF8.GetString(valid);
        return [("UTF-16 LE with a BOM", [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)]),
            ("UTF-16 BE with a BOM", [.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes(text)])];
    }

    // The valid file followed by spaces, one byte past the limit, so only its size can refuse it.
    private static byte[] Padded(byte[] valid, long limit)
    {
        var bytes = new byte[limit + 1];
        valid.CopyTo(bytes, 0);
        bytes.AsSpan(valid.Length).Fill((byte)' ');
        return bytes;
    }

    private static ConnectionProfile Fictional(int number) => new()
    {
        Name = $"Fictional {number} café", Host = number == 2 ? "192.0.2.10" : $"fictional-{number}.example.test",
        Username = @"FICTIONAL\Operator", Group = "Fictional lab", Notes = "Fictional note", Tags = ["Fictional"]
    };

    // A saved connections file with another fictional connection, loaded, as the window holds it before an import or restore.
    private static (ProfileStore Store, List<ConnectionProfile> Current, byte[] Saved) SavedConnections(string folder)
    {
        var store = new ProfileStore(Path.Combine(folder, "connections.json"));
        store.Save([Fictional(3)]);
        return (store, store.Load(), File.ReadAllBytes(store.FilePath));
    }

    private static byte[] SavedBy(string name, Action<string> save)
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-hostile-sample-");
        try
        {
            var path = Path.Combine(folder.FullName, name);
            save(path);
            var text = File.ReadAllText(path);
            Require(text.Contains("\\u00E9", StringComparison.Ordinal), $"The fictional {name} has no escaped é.");
            return Utf8(text.Replace("\\u00E9", "é", StringComparison.Ordinal));
        }
        finally { folder.Delete(recursive: true); }
    }

    // A backup exported from fictional data, with "é" held as raw UTF-8 in each payload; a rebuilt archive must verify, so
    // each refusal is the hostile change's alone.
    private static (byte[] Archive, (string Name, byte[] Data)[] Entries) BackupSample()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-hostile-sample-");
        try
        {
            var profile = Fictional(1);
            var path = Path.Combine(folder.FullName, "sample.rdcmbackup");
            WorkspaceBackupArchive.Export(path, new WorkspaceBackupSnapshot([BackupProfile.Capture(profile)],
                new BackupTemplates(1, [new BackupTemplate(FictionalId, "Fictional café", 3389, "Fictional lab")]),
                new BackupSavedViews(1, [new BackupSavedView(FictionalId, "Fictional café", "tag:Fictional", ConnectionListMode.All)]),
                new BackupPreferences("Dark", false, false, ["Fictional lab"], [profile.Id])), false, CancellationToken.None);
            using var zip = ZipFile.OpenRead(path);
            var entries = zip.Entries.Select(entry =>
            {
                using var stream = entry.Open();
                using var bytes = new MemoryStream();
                stream.CopyTo(bytes);
                return (entry.FullName, bytes.ToArray());
            }).ToArray();
            foreach (var name in new[] { "profiles.json", "templates.json", "savedviews.json" })
            {
                var raw = Utf8(Encoding.UTF8.GetString(Entry(entries, name)).Replace("\\u00E9", "é", StringComparison.Ordinal));
                Require(raw.Length != Entry(entries, name).Length, $"The fictional {name} has no escaped é.");
                entries = Entries(WithPayload(entries, name, raw));
            }
            var archive = Zip(entries);
            var control = Path.Combine(folder.FullName, "control.rdcmbackup");
            File.WriteAllBytes(control, archive);
            WorkspaceBackupArchive.Verify(control, CancellationToken.None);
            return (archive, entries);
        }
        finally { folder.Delete(recursive: true); }
    }

    private static (string Name, byte[] Data)[] Entries(byte[] archive)
    {
        using var zip = new ZipArchive(new MemoryStream(archive), ZipArchiveMode.Read);
        return zip.Entries.Select(entry =>
        {
            using var stream = entry.Open();
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            return (entry.FullName, bytes.ToArray());
        }).ToArray();
    }

    private static byte[] Entry((string Name, byte[] Data)[] entries, string name) => entries.Single(entry => entry.Name == name).Data;

    // The archive with one payload replaced and its manifest descriptor's size and SHA-256 updated to match.
    private static byte[] WithPayload((string Name, byte[] Data)[] entries, string name, byte[] payload)
    {
        var manifest = JsonNode.Parse(Entry(entries, "manifest.json"))!;
        var descriptor = manifest["payloads"]!.AsArray().Single(item => (string?)item!["name"] == name)!;
        descriptor["sha256"] = Convert.ToHexString(SHA256.HashData(payload));
        descriptor["bytes"] = payload.Length;
        return Zip([.. entries.Select(entry => entry.Name == "manifest.json" ? (entry.Name, Utf8(manifest.ToJsonString()))
            : entry.Name == name ? (name, payload) : entry)]);
    }

    // A ZIP of stored entries, as RDPlex writes a backup.
    private static byte[] Zip(params (string Name, byte[] Data)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
                entry.ExternalAttributes = 0;
                using var stream = entry.Open();
                stream.Write(data);
            }
        }
        return buffer.ToArray();
    }

    // Each case in a folder of its own under %TEMP%.
    private static void EachCase<T>(IEnumerable<T> cases, Action<string, T> check)
    {
        var root = Directory.CreateTempSubdirectory("rdcm-hostile-files-");
        try
        {
            var index = 0;
            foreach (var item in cases) check(Directory.CreateDirectory(Path.Combine(root.FullName, $"{index++}")).FullName, item);
        }
        finally { root.Delete(recursive: true); }
    }

    // Null stands for a file over 4 GiB, written sparse, so its size costs neither disk space nor time.
    private static void Write(string path, byte[]? bytes)
    {
        if (bytes is not null)
        {
            File.WriteAllBytes(path, bytes);
            return;
        }
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite);
        Require(DeviceIoControl(file.SafeFileHandle, SetSparse, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero),
            "The temporary folder's volume can't hold a sparse file.");
        file.SetLength(HugeLength);
    }

    private static bool Unchanged(string path, byte[]? bytes) =>
        bytes is null ? new FileInfo(path).Length == HugeLength : File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes);

    // ProfileStore.SafeJsonMessage's form: a line and a value-free description, never the reader's own text.
    private static bool SafeJson(Exception? error) => error is JsonException { Message: var message } &&
        (message.StartsWith("The data isn't in a form this version can read", StringComparison.Ordinal) ||
         message is "The connection file must contain a JSON array." or "The settings file must contain a JSON object.") &&
        !message.Contains("Fictional", StringComparison.OrdinalIgnoreCase);

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private static Exception? Try(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    private static string Describe(Exception? error) => error is null ? "no exception" : $"{error.GetType().Name}: {error.Message}";

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr input, uint inputLength, IntPtr output,
        uint outputLength, out uint returned, IntPtr overlapped);
}
