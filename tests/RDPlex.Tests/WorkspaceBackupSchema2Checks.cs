using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using RDCM;

/// <summary>
/// D11/D12: profiles schema 2 in workspace backups carries B2 display preferences, the A15 environment, the B7
/// administrative-session choice and A14's exact multi-line Notes. Fictional data in a temporary folder only.
/// </summary>
internal static partial class WorkspaceBackupChecks
{
    public static void RunSchema2(Action<string, Action> run)
    {
        run("workspace backup D11/D12: display preferences, environment, admin session and exact multi-line Notes survive a backup and its recovery; a plain workspace stays schema 1",
            Schema2RoundTrip);
        run("workspace backup D11/D12, B13, A13: schema 2 members in a schema 1 payload, a gateway outside schema 3, Wake-on-LAN outside schema 4, mismatched multi-line Notes, defaults and unknown versions are rejected; a gateway survives as profiles schema 3 and Wake-on-LAN as schema 4",
            Schema2Adversarial);
    }

    private static readonly ProfileDisplay RichDisplay = new()
    {
        Width = 1280, Height = 720, Scale = 125, StartFullScreen = true, WindowsKeys = WindowsKeyTarget.Remote, Monitors = FullScreenMonitors.All
    };

    private static ConnectionProfile RichProfile() => new()
    {
        Name = "Fictional production", Host = "prod.example.test", Group = "Lab", Port = 3391,
        Notes = "First line\r\n  Second line  \n\nThird", Display = RichDisplay, Environment = "Production", AdminSession = true
    };

    private static WorkspaceBackupSnapshot CaptureWith(WorkspaceFixture fixture, params ConnectionProfile[] profiles)
    {
        fixture.ProfileStore.Save(profiles);
        return WorkspaceBackupCapture.Take(fixture.ProfileStore, fixture.SettingsStore, fixture.Templates, fixture.Views,
            profiles, [fixture.View], fixture.Settings.Appearance, fixture.Settings.CompactConnectionList,
            fixture.Settings.SidebarCollapsed, fixture.Settings.CollapsedGroups, fixture.Settings.FavoriteProfileIds,
            fixture.Settings.PinnedViews ?? [], fixture.Settings.ConfirmProductionConnections, fixture.Settings.ReopenSessionsAtStartup, fixture.Settings.ArrowKeysLeaveSession, CancellationToken.None);
    }

    private static void Schema2RoundTrip() => WithFolder(folder =>
    {
        var fixture = new WorkspaceFixture(folder);
        string[] schema2Members = ["\"MultilineNotes\"", "\"Display\"", "\"Environment\"", "\"AdminSession\""];

        var plain = Path.Combine(folder, "plain.rdcmbackup");
        WorkspaceBackupArchive.Export(plain, fixture.Capture(), true, CancellationToken.None);
        var plainProfiles = Encoding.UTF8.GetString(ReadEntries(plain).Single(entry => entry.Name == "profiles.json").Data);
        Require(ProfilesSchemaOf(plain) == 1 && !schema2Members.Any(plainProfiles.Contains),
            "A workspace without the new members is written exactly as profiles schema 1.");

        // Multi-line Notes alone, with Notes excluded, leave nothing of schema 2 in the file.
        var notesOnly = fixture.Profile.Copy();
        notesOnly.Notes = "One\nTwo";
        var notesExcluded = Path.Combine(folder, "notes-excluded.rdcmbackup");
        WorkspaceBackupArchive.Export(notesExcluded, CaptureWith(fixture, notesOnly), false, CancellationToken.None);
        var excludedProfiles = Encoding.UTF8.GetString(ReadEntries(notesExcluded).Single(entry => entry.Name == "profiles.json").Data);
        Require(ProfilesSchemaOf(notesExcluded) == 1 && !excludedProfiles.Contains("\"Notes\"") && !excludedProfiles.Contains("MultilineNotes"),
            "Excluded multi-line Notes leave neither Notes member, so the file stays schema 1.");

        var rich = RichProfile();
        var snapshot = CaptureWith(fixture, fixture.Profile, rich);
        foreach (var includeNotes in new[] { true, false })
        {
            var file = Path.Combine(folder, $"schema2-{includeNotes}.rdcmbackup");
            WorkspaceBackupArchive.Export(file, snapshot, includeNotes, CancellationToken.None);
            var manifest = WorkspaceBackupArchive.Verify(file, CancellationToken.None);
            Require(manifest.Payloads.Single(payload => payload.Name == "profiles.json").SchemaVersion == 2 &&
                    manifest.Payloads.Where(payload => payload.Name != "profiles.json").All(payload => payload.SchemaVersion == 1),
                "Only the profiles payload moves to schema 2.");
            var profiles = JsonNode.Parse(ReadEntries(file).Single(entry => entry.Name == "profiles.json").Data)!.AsArray();
            var written = profiles.Single(node => (string?)node!["Name"] == "Fictional production")!;
            Require((string?)written["Environment"] == "Production" && (bool?)written["AdminSession"] == true &&
                    written["Display"]!.ToJsonString() == """{"Width":1280,"Height":720,"Scale":125,"StartFullScreen":true,"WindowsKeys":1,"Monitors":1}""",
                $"The new members are written as connections.json writes them ({written.ToJsonString()}).");
            Require(includeNotes
                    ? (string?)written["Notes"] == "First line / Second line / Third" && (string?)written["MultilineNotes"] == "First line\n  Second line  \n\nThird"
                    : written["Notes"] is null && written["MultilineNotes"] is null,
                "Notes keep their single-line form beside the exact lines, and both are absent when Notes are excluded.");
            var other = profiles.Single(node => (string?)node!["Name"] == "Fictional workstation")!.AsObject();
            Require(!other.Any(member => member.Key is "MultilineNotes" or "Display" or "Environment" or "AdminSession"),
                "A profile without the new values has none of the new members.");

            var clean = Directory.CreateDirectory(Path.Combine(folder, $"clean-schema2-{includeNotes}")).FullName;
            using (var zip = ZipFile.OpenRead(file))
                zip.GetEntry("profiles.json")!.ExtractToFile(Path.Combine(clean, "connections.json"));
            var recovered = new ProfileStore(Path.Combine(clean, "connections.json")).Load().Single(profile => profile.Id == rich.Id);
            Require(recovered.Display == RichDisplay && recovered.Environment == "Production" && recovered.AdminSession &&
                    recovered.Notes == (includeNotes ? "First line\n  Second line  \n\nThird" : ""),
                "The recovered connections.json has the display preferences, environment, admin session and exact Notes.");
        }
    });

    private static void Schema2Adversarial() => WithFolder(folder =>
    {
        var fixture = new WorkspaceFixture(folder);
        var original = Path.Combine(folder, "schema2.rdcmbackup");
        WorkspaceBackupArchive.Export(original, CaptureWith(fixture, fixture.Profile, RichProfile()), true, CancellationToken.None);
        var good = ReadEntries(original);
        var candidate = Path.Combine(folder, "candidate.rdcmbackup");

        // Control: the same packing of the unchanged entries verifies, so each rejection below comes from its change.
        Pack(good);
        Require(WorkspaceBackupArchive.Verify(candidate, CancellationToken.None).Payloads
            .Single(payload => payload.Name == "profiles.json").SchemaVersion == 2, "The repacked schema 2 bundle verifies.");
        Reject("schema 1 descriptor over schema 2 members", Manifest(manifest => Profiles(manifest)["schemaVersion"] = 1));
        Reject("unknown profiles schema", Manifest(manifest => Profiles(manifest)["schemaVersion"] = 5));
        Reject("schema 3 descriptor over schema 2 content", Manifest(manifest => Profiles(manifest)["schemaVersion"] = 3));
        // B13: only profiles schema 3 carries a gateway.
        Reject("a gateway in a schema 2 payload", Payload(rich => rich["Gateway"] = new JsonObject
        {
            ["Host"] = "gw.example.test", ["Port"] = 443, ["BypassForLocalAddresses"] = false, ["UseGatewaySignInForComputer"] = true
        }));
        // B10: only profiles schema 3 carries reconnect attempts.
        Reject("reconnect attempts in a schema 2 payload", Payload(rich => rich["ReconnectAttempts"] = 5));
        Reject("templates schema 2", Manifest(manifest => manifest["payloads"]!.AsArray()
            .Single(item => (string?)item!["name"] == "templates.json")!["schemaVersion"] = 2));
        Reject("multi-line Notes that don't match Notes", Payload(rich => rich["MultilineNotes"] = "Other\nlines"));
        Reject("multi-line Notes without a line break", Payload(rich =>
        {
            rich["MultilineNotes"] = "Single";
            rich["Notes"] = "Single";
        }));
        Reject("multi-line Notes with CR", Payload(rich => rich["MultilineNotes"] = "First line\r\n  Second line  \n\nThird"));
        Reject("all-default display", Payload(rich => rich["Display"] = new JsonObject()));
        Reject("100% scale written out", Payload(rich => rich["Display"]!["Scale"] = 100));
        Reject("unknown display member", Payload(rich => rich["Display"]!["Password"] = "canary"));
        Reject("invalid environment", Payload(rich => rich["Environment"] = "  "));
        Reject("malformed admin session", Payload(rich => rich["AdminSession"] = "true"));

        // Without Notes, MultilineNotes may not appear either.
        var withoutNotes = Path.Combine(folder, "schema2-without-notes.rdcmbackup");
        WorkspaceBackupArchive.Export(withoutNotes, CaptureWith(fixture, fixture.Profile, RichProfile()), false, CancellationToken.None);
        good = ReadEntries(withoutNotes);
        Pack(good);
        WorkspaceBackupArchive.Verify(candidate, CancellationToken.None);
        Reject("multi-line Notes when Notes are excluded", Payload(rich => rich["MultilineNotes"] = "One\nTwo"));

        // A schema 2 descriptor over content without schema 2 members is refused too.
        var plain = Path.Combine(folder, "schema1.rdcmbackup");
        WorkspaceBackupArchive.Export(plain, CaptureWith(fixture, fixture.Profile), true, CancellationToken.None);
        good = ReadEntries(plain);
        Pack(good);
        Require(WorkspaceBackupArchive.Verify(candidate, CancellationToken.None).Payloads
            .Single(payload => payload.Name == "profiles.json").SchemaVersion == 1, "The repacked schema 1 bundle verifies.");
        Reject("schema 2 descriptor over schema 1 content", Manifest(manifest => Profiles(manifest)["schemaVersion"] = 2));

        // B13: a gateway is written as connections.json writes it, in profiles schema 3, and comes back on recovery.
        var gatewayed = RichProfile();
        gatewayed.Gateway = new ProfileGateway { Host = "gw.example.test", Port = 8443, BypassForLocalAddresses = true };
        var schema3 = Path.Combine(folder, "schema3.rdcmbackup");
        WorkspaceBackupArchive.Export(schema3, CaptureWith(fixture, fixture.Profile, gatewayed), true, CancellationToken.None);
        good = ReadEntries(schema3);
        Pack(good);
        Require(ProfilesSchemaOf(candidate) == 3, "A workspace with a gateway is written as profiles schema 3, and it verifies.");
        var gatewayNode = JsonNode.Parse(good.Single(entry => entry.Name == "profiles.json").Data)!.AsArray()
            .Single(node => (string?)node!["Name"] == "Fictional production")!["Gateway"]!;
        Require(gatewayNode.ToJsonString() == """{"Host":"gw.example.test","Port":8443,"BypassForLocalAddresses":true,"UseGatewaySignInForComputer":false}""",
            $"The gateway is written as connections.json writes it ({gatewayNode.ToJsonString()}).");
        var cleanGateway = Directory.CreateDirectory(Path.Combine(folder, "clean-schema3")).FullName;
        using (var zip = ZipFile.OpenRead(schema3))
            zip.GetEntry("profiles.json")!.ExtractToFile(Path.Combine(cleanGateway, "connections.json"));
        Require(new ProfileStore(Path.Combine(cleanGateway, "connections.json")).Load().Single(profile => profile.Id == gatewayed.Id).Gateway ==
                gatewayed.Gateway, "The recovered connections.json has the gateway.");
        Reject("schema 2 descriptor over a gateway", Manifest(manifest => Profiles(manifest)["schemaVersion"] = 2));
        Reject("an invalid gateway host", Payload(rich => rich["Gateway"]!["Host"] = "bad host"));
        Reject("a gateway port out of range", Payload(rich => rich["Gateway"]!["Port"] = 0));
        Reject("an unknown gateway member", Payload(rich => rich["Gateway"]!["Password"] = "canary"));
        Reject("reconnect attempts over 200", Payload(rich => rich["ReconnectAttempts"] = 201));
        Reject("negative reconnect attempts", Payload(rich => rich["ReconnectAttempts"] = -1));
        Reject("reconnect attempts as text", Payload(rich => rich["ReconnectAttempts"] = "5"));
        // A13: only profiles schema 4 carries Wake-on-LAN.
        Reject("Wake-on-LAN in a schema 3 payload", Payload(rich => rich["WakeOnLan"] = new JsonObject
        {
            ["MacAddress"] = "00-00-5E-00-53-01", ["BroadcastAddress"] = "255.255.255.255", ["Port"] = 9
        }));

        // A13: Wake-on-LAN is written as connections.json writes it, in profiles schema 4, and comes back on recovery.
        var woken = RichProfile();
        woken.WakeOnLan = new ProfileWakeOnLan { MacAddress = "00-00-5E-00-53-01", BroadcastAddress = "192.0.2.255", Port = 7 };
        var schema4 = Path.Combine(folder, "schema4.rdcmbackup");
        WorkspaceBackupArchive.Export(schema4, CaptureWith(fixture, fixture.Profile, woken), true, CancellationToken.None);
        good = ReadEntries(schema4);
        Pack(good);
        Require(ProfilesSchemaOf(candidate) == 4, "A workspace with Wake-on-LAN is written as profiles schema 4, and it verifies.");
        var wakeNode = JsonNode.Parse(good.Single(entry => entry.Name == "profiles.json").Data)!.AsArray()
            .Single(node => (string?)node!["Name"] == "Fictional production")!["WakeOnLan"]!;
        Require(wakeNode.ToJsonString() == """{"MacAddress":"00-00-5E-00-53-01","BroadcastAddress":"192.0.2.255","Port":7}""",
            $"Wake-on-LAN is written as connections.json writes it ({wakeNode.ToJsonString()}).");
        var cleanWake = Directory.CreateDirectory(Path.Combine(folder, "clean-schema4")).FullName;
        using (var zip = ZipFile.OpenRead(schema4))
            zip.GetEntry("profiles.json")!.ExtractToFile(Path.Combine(cleanWake, "connections.json"));
        Require(new ProfileStore(Path.Combine(cleanWake, "connections.json")).Load().Single(profile => profile.Id == woken.Id).WakeOnLan ==
                woken.WakeOnLan, "The recovered connections.json has Wake-on-LAN.");
        Reject("schema 3 descriptor over Wake-on-LAN", Manifest(manifest => Profiles(manifest)["schemaVersion"] = 3));
        Reject("a group MAC address", Payload(rich => rich["WakeOnLan"]!["MacAddress"] = "FF-FF-FF-FF-FF-FF"));
        Reject("an IPv6 broadcast address", Payload(rich => rich["WakeOnLan"]!["BroadcastAddress"] = "2001:db8::ff"));
        Reject("a Wake-on-LAN port out of range", Payload(rich => rich["WakeOnLan"]!["Port"] = 0));
        Reject("an unknown Wake-on-LAN member", Payload(rich => rich["WakeOnLan"]!["Password"] = "canary"));

        // A multi-line note over the Notes limit stops a backup with Notes and not one without them, as a single-line note does.
        var longNote = RichProfile();
        longNote.Notes = "Line one\n" + new string('x', 300 * 1024);
        var limited = Path.Combine(folder, "long-note.rdcmbackup");
        var longSnapshot = CaptureWith(fixture, fixture.Profile, longNote);
        Expect<WorkspaceBackupException>(() => WorkspaceBackupArchive.Export(limited, longSnapshot, true, CancellationToken.None));
        Require(!File.Exists(limited), "A multi-line note over 256 KiB can't be backed up with Notes.");
        WorkspaceBackupArchive.Export(limited, longSnapshot, false, CancellationToken.None);
        Require(!WorkspaceBackupArchive.Verify(limited, CancellationToken.None).NotesIncluded, "Excluding Notes backs up the same workspace.");

        static JsonNode Profiles(JsonNode manifest) =>
            manifest["payloads"]!.AsArray().Single(item => (string?)item!["name"] == "profiles.json")!;

        (string Name, byte[] Data)[] Manifest(Action<JsonNode> change)
        {
            var manifest = JsonNode.Parse(good.Single(entry => entry.Name == "manifest.json").Data)!;
            change(manifest);
            return [.. good.Select(entry => entry.Name == "manifest.json" ? (entry.Name, Encoding.UTF8.GetBytes(manifest.ToJsonString())) : entry)];
        }

        (string Name, byte[] Data)[] Payload(Action<JsonNode> change)
        {
            var profiles = JsonNode.Parse(good.Single(entry => entry.Name == "profiles.json").Data)!.AsArray();
            change(profiles.Single(node => (string?)node!["Name"] == "Fictional production")!);
            var bytes = Encoding.UTF8.GetBytes(profiles.ToJsonString());
            var manifest = JsonNode.Parse(good.Single(entry => entry.Name == "manifest.json").Data)!;
            Profiles(manifest)["sha256"] = Convert.ToHexString(SHA256.HashData(bytes));
            Profiles(manifest)["bytes"] = bytes.Length;
            return [.. good.Select(entry => entry.Name switch
            {
                "manifest.json" => (entry.Name, Encoding.UTF8.GetBytes(manifest.ToJsonString())),
                "profiles.json" => (entry.Name, bytes),
                _ => entry
            })];
        }

        void Pack((string Name, byte[] Data)[] entries)
        {
            using var zip = new ZipArchive(File.Create(candidate), ZipArchiveMode.Create);
            foreach (var (name, bytes) in entries)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
                entry.ExternalAttributes = 0;
                using var stream = entry.Open();
                stream.Write(bytes);
            }
        }

        void Reject(string label, (string Name, byte[] Data)[] entries)
        {
            Pack(entries);
            try
            {
                WorkspaceBackupArchive.Verify(candidate, CancellationToken.None);
            }
            catch (WorkspaceBackupException exception) when (exception.Problem == BackupProblem.Verification)
            {
                return;
            }
            throw new InvalidOperationException($"Validator accepted {label}.");
        }
    });

    private static int ProfilesSchemaOf(string file) =>
        WorkspaceBackupArchive.Verify(file, CancellationToken.None).Payloads.Single(payload => payload.Name == "profiles.json").SchemaVersion;
}
