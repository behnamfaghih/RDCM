using System.Collections;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using RDCM;

/// <summary>
/// I8: a workspace backup keeps every saved field, or the field is named here as left out. Until 2.7 a template's
/// username, tags, environment, devices and display settings were dropped without a word. Fictional data in a temporary
/// folder only.
/// </summary>
internal static partial class WorkspaceBackupChecks
{
    public static void RunCompleteness(Action<string, Action> run)
    {
        run("workspace backup I8: every saved field of a connection, template, saved view and preference is in the backup and comes back, or is named as left out",
            EveryFieldIsKept);
        run("workspace backup I8: templates and preferences move to schema 2 only when they need it, and a file that says one schema and holds another is refused",
            TemplateAndPreferenceSchemas);
    }

    /// <summary>
    /// The settings a backup leaves out, and why. A new setting fails the check until it's in the backup or in this list;
    /// what is listed here is also said in the backup window (<see cref="WorkspaceBackupDialog"/>) and in the user guide.
    /// </summary>
    private static readonly Dictionary<string, string> LeftOutSettings = new()
    {
        ["SidebarWidth"] = "a size that belongs to this PC's screen",
        ["MainWindow"] = "a position that belongs to this PC's screen",
        ["DiagnosticLogEnabled"] = "turned on to look at a problem on one PC",
        ["RecentConnections"] = "history",
        ["ConnectionDates"] = "history",
        ["ConnectionDatesSince"] = "history",
        ["LastAttempts"] = "history",
        ["LastSessions"] = "history: the sessions that were open",
        ["LastBackupAt"] = "history: when this PC last made a backup"
    };

    private static ConnectionProfile FullProfile() => new()
    {
        Name = "Fictional production", Host = "prod.example.test", Port = 3391, Username = "LAB\\Fictional", Group = "Lab/Sydney",
        Tags = ["Lab", "SQL"], Notes = "First line\nSecond line",
        LocalResources = new()
        {
            Clipboard = RedirectionPreference.Block, Drives = RedirectionPreference.Allow,
            Printers = RedirectionPreference.Block, Microphone = RedirectionPreference.Allow
        },
        Display = RichDisplay, Environment = "Production", AdminSession = true,
        Gateway = new() { Host = "gw.example.test", Port = 8443, BypassForLocalAddresses = true, UseGatewaySignInForComputer = true },
        ReconnectAttempts = 7,
        WakeOnLan = new() { MacAddress = "00-00-5E-00-53-01", BroadcastAddress = "192.0.2.255", Port = 7 }
    };

    private static ConnectionTemplate FullTemplate() => new(Guid.NewGuid(), "Fictional full template", 3391, "Lab/Sydney")
    {
        Username = "LAB\\Fictional", Tags = ["Lab", "SQL"], Environment = "Staging",
        LocalResources = new()
        {
            Clipboard = RedirectionPreference.Block, Drives = RedirectionPreference.Allow,
            Printers = RedirectionPreference.Block, Microphone = RedirectionPreference.Allow
        },
        Display = RichDisplay
    };

    /// <summary>A workspace in which nothing has its default, so that whatever a backup drops shows.</summary>
    private static WorkspaceFixture FullWorkspace(string folder)
    {
        var fixture = new WorkspaceFixture(folder, FullProfile());
        fixture.Template = FullTemplate();
        fixture.Templates.Save([fixture.Template]);
        fixture.View = new(Guid.NewGuid(), "Fictional view", "tag:Lab", ConnectionListMode.Favorites);
        fixture.Views.Save([fixture.View]);
        var settings = fixture.Settings;
        settings.PinnedViews = [fixture.View.Id];
        settings.ConfirmProductionConnections = false;
        settings.ReopenSessionsAtStartup = true;
        settings.ArrowKeysLeaveSession = true;
        settings.DiagnosticLogEnabled = true;
        settings.LastSessions = [fixture.Profile.Id];
        settings.LastBackupAt = DateTimeOffset.UnixEpoch.AddDays(2);
        settings.MainWindow = new() { Width = 1200, Height = 800 };
        settings.RecordConnection(fixture.Profile.Id, DateTimeOffset.UnixEpoch.AddDays(1));
        settings.RecordAttempt(fixture.Profile.Id, DateTimeOffset.UnixEpoch.AddDays(1), ConnectionAttempt.Connected, null);
        fixture.SettingsStore.Save(settings);
        return fixture;
    }

    private static void EveryFieldIsKept() => WithFolder(folder =>
    {
        var fixture = FullWorkspace(folder);
        // The sample sets every field, nested ones too, so a field added later has to be added here and in the backup.
        RequireFilled(fixture.Profile, new ConnectionProfile(), "connection");
        RequireFilled(fixture.Template, new ConnectionTemplate(Guid.Empty, "", 0, ""), "template");
        RequireFilled(fixture.View, new SavedView(Guid.Empty, "", "", ConnectionListMode.All), "saved view");
        RequireFilled(fixture.Settings, new AppSettings(), "setting", nested: false);

        var file = Path.Combine(folder, "full.rdcmbackup");
        WorkspaceBackupArchive.Export(file, fixture.Capture(), true, CancellationToken.None);
        WorkspaceBackupArchive.Verify(file, CancellationToken.None);
        var entries = ReadEntries(file).ToDictionary(entry => entry.Name, entry => JsonNode.Parse(entry.Data)!);
        var native = new[] { "connections.json", "templates.json", "savedviews.json", "settings.json" }
            .ToDictionary(name => name, name => JsonNode.Parse(File.ReadAllBytes(Path.Combine(folder, name)))!);
        // The address is worked out from the computer and port; no version reads it back.
        native["connections.json"][0]!.AsObject().Remove("Address");

        RequireSame(native["connections.json"][0]!, entries["profiles.json"][0]!, "connection");
        RequireSame(native["templates.json"]["Templates"]![0]!, entries["templates.json"]["Templates"]![0]!, "template");
        RequireSame(native["templates.json"], entries["templates.json"], "templates file");
        RequireSame(native["savedviews.json"]["Views"]![0]!, entries["savedviews.json"]["Views"]![0]!, "saved view");

        var kept = entries["preferences.json"].AsObject();
        string[] accounted = [.. kept.Select(member => member.Key).Concat(LeftOutSettings.Keys).Order(StringComparer.Ordinal)];
        string[] saved = [.. SavedMembers(typeof(AppSettings)).Select(member => member.Name).Order(StringComparer.Ordinal)];
        Require(accounted.SequenceEqual(saved),
            $"These settings are neither in a backup nor named as left out, or are both: {string.Join(", ", saved.Except(accounted).Concat(accounted.Except(saved)).Concat(accounted.GroupBy(name => name).Where(group => group.Count() > 1).Select(group => group.Key)))}.");
        foreach (var (name, value) in kept)
            Require(JsonNode.DeepEquals(value, native["settings.json"][name]), $"The setting {name} isn't written as settings.json writes it.");

        // The documented recovery copies the four payloads into an empty folder. What the app reads there is the same.
        var clean = Recover(file, folder, "clean-full");
        var profile = new ProfileStore(Path.Combine(clean, "connections.json")).Load().Single();
        RequireSame(native["connections.json"][0]!, WithoutAddress(profile), "recovered connection");
        Require(new TemplateStore(Path.Combine(clean, "templates.json")).Load().Single() == fixture.Template, "The recovered template differs.");
        Require(new SavedViewStore(Path.Combine(clean, "savedviews.json")).Load().Single() == fixture.View, "The recovered saved view differs.");
        var settingsStore = new AppSettingsStore(Path.Combine(clean, "settings.json"));
        var settings = settingsStore.Load();
        Require(settingsStore.UnrecognisedField is null, $"The recovered settings have an unknown field: {settingsStore.UnrecognisedField}.");
        Require(settings.PinnedViews?.SequenceEqual([fixture.View.Id]) == true && !settings.ConfirmProductionConnections &&
                settings.ReopenSessionsAtStartup && settings.ArrowKeysLeaveSession && settings.FavoriteProfileIds.SequenceEqual([fixture.Profile.Id]),
            "The pinned view, the Production question, the reopening of sessions or the way out of a session didn't come back.");
        Require(!settings.DiagnosticLogEnabled && settings.LastSessions is null && settings.LastAttempts is null && settings.LastBackupAt is null &&
                settings.ConnectionDates is null && settings.RecentConnections.Count == 0 && settings.MainWindow is null,
            "A setting that a backup leaves out came back.");

        // The JSON export says "Everything, including notes", so it has every field of a connection too.
        var export = Path.Combine(folder, "export.json");
        ProfileStore.Export(export, [fixture.Profile]);
        var exported = JsonNode.Parse(File.ReadAllBytes(export))!;
        var connection = (exported is JsonArray list ? list[0] : exported["Profiles"]?[0])!.AsObject();
        connection.Remove("Address");
        RequireSame(native["connections.json"][0]!, connection, "exported connection");
    });

    /// <summary>The app's own window hands over the preferences, each in its own place, and the pins in the order pinned.</summary>
    public static void WindowPreferences() => WithFolder(folder =>
    {
        var fixture = FullWorkspace(folder);
        var second = new SavedView(Guid.NewGuid(), "Second view", "tag:SQL", ConnectionListMode.All);
        fixture.Views.Save([fixture.View, second]);
        fixture.Settings.PinnedViews = [second.Id, fixture.View.Id];
        fixture.Settings.LastSessions = null;
        fixture.SettingsStore.Save(fixture.Settings);
        var window = new MainWindow(fixture.ProfileStore, fixture.SettingsStore);
        try
        {
            var file = Path.Combine(folder, "window.rdcmbackup");
            WorkspaceBackupArchive.Export(file, window.CaptureWorkspaceBackup(CancellationToken.None), true, CancellationToken.None);
            var preferences = JsonNode.Parse(Data(ReadEntries(file), "preferences.json"))!.AsObject();
            var saved = JsonNode.Parse(File.ReadAllBytes(Path.Combine(folder, "settings.json")))!.AsObject();
            foreach (var name in LeftOutSettings.Keys) saved.Remove(name);
            RequireSame(saved, preferences, "backup from the window");
            Require(preferences["PinnedViews"]!.AsArray().Select(pin => (Guid)pin!).SequenceEqual([second.Id, fixture.View.Id]) &&
                    (bool?)preferences["ConfirmProductionConnections"] == false && (bool?)preferences["ReopenSessionsAtStartup"] == true && (bool?)preferences["ArrowKeysLeaveSession"] == true,
                "The window's backup has other pins, or the settings the wrong way round.");
        }
        finally
        {
            window.Close();
        }
    });

    private static void TemplateAndPreferenceSchemas() => WithFolder(folder =>
    {
        // Without the newer fields both stay as every version since 1.5 has written them, so those versions verify the file.
        var plainFixture = new WorkspaceFixture(Directory.CreateDirectory(Path.Combine(folder, "plain")).FullName);
        var plain = Path.Combine(folder, "plain.rdcmbackup");
        WorkspaceBackupArchive.Export(plain, plainFixture.Capture(), true, CancellationToken.None);
        Require(SchemaOf(plain, "templates.json") == 1 && SchemaOf(plain, "preferences.json") == 1, "A plain workspace needs no newer schema.");
        var plainEntries = ReadEntries(plain);
        Require(Encoding.UTF8.GetString(Data(plainEntries, "templates.json")) ==
                $$"""{"Version":1,"Templates":[{"Id":"{{plainFixture.Template.Id}}","Name":"Lab template","Port":3390,"Group":"Lab"}]}""",
            "A plain template isn't written as before.");
        Require(Encoding.UTF8.GetString(Data(plainEntries, "preferences.json")) ==
                $$"""{"Appearance":"Light","CompactConnectionList":true,"SidebarCollapsed":true,"CollapsedGroups":["Lab"],"FavoriteProfileIds":["{{plainFixture.Profile.Id}}"]}""",
            "Plain preferences aren't written as before.");

        // One new field is enough, whichever it is.
        foreach (var (label, template) in new (string, Func<ConnectionTemplate, ConnectionTemplate>)[]
                 {
                     ("username", basic => basic with { Username = "LAB\\Fictional" }),
                     ("tags", basic => basic with { Tags = ["Lab"] }),
                     ("environment", basic => basic with { Environment = "Test" }),
                     ("devices", basic => basic with { LocalResources = new() { Drives = RedirectionPreference.Block } }),
                     ("display", basic => basic with { Display = new() { StartFullScreen = true } })
                 })
        {
            var changed = template(plainFixture.Template);
            plainFixture.Templates.Save([changed]);
            var one = Path.Combine(folder, $"one-{label}.rdcmbackup");
            WorkspaceBackupArchive.Export(one, plainFixture.Capture(), false, CancellationToken.None);
            Require(SchemaOf(one, "templates.json") == 2 && SchemaOf(one, "preferences.json") == 1, $"A template's {label} needs templates schema 2 only.");
            Require(new TemplateStore(Path.Combine(Recover(one, folder, $"clean-{label}"), "templates.json")).Load().Single() == changed,
                $"A template's {label} didn't come back.");
        }

        // A pin whose view is gone is ignored by the app, so it doesn't stop a backup and isn't in it.
        plainFixture.Settings.PinnedViews = [Guid.NewGuid()];
        plainFixture.SettingsStore.Save(plainFixture.Settings);
        var gone = Path.Combine(folder, "gone.rdcmbackup");
        WorkspaceBackupArchive.Export(gone, plainFixture.Capture(), false, CancellationToken.None);
        Require(SchemaOf(gone, "preferences.json") == 1, "A pin without its view is left out.");

        var full = Path.Combine(folder, "full.rdcmbackup");
        var fixture = FullWorkspace(Directory.CreateDirectory(Path.Combine(folder, "full")).FullName);
        WorkspaceBackupArchive.Export(full, fixture.Capture(), true, CancellationToken.None);
        Require(SchemaOf(full, "templates.json") == 2 && SchemaOf(full, "preferences.json") == 2, "A full workspace has both at schema 2.");
        var good = ReadEntries(full);
        var candidate = Path.Combine(folder, "candidate.rdcmbackup");
        PackEntries(candidate, good);
        WorkspaceBackupArchive.Verify(candidate, CancellationToken.None);
        // The helpers themselves leave a good file good, so what is refused below is refused for its change.
        foreach (var payload in new[] { "templates.json", "preferences.json" })
        {
            PackEntries(candidate, Descriptor(Changed(good, payload, _ => { }), payload, 2));
            WorkspaceBackupArchive.Verify(candidate, CancellationToken.None);
        }

        foreach (var payload in new[] { "templates.json", "preferences.json" })
        {
            Refuse($"{payload} says 1 and holds 2", Descriptor(good, payload, 1));
            Refuse($"{payload} of an unknown schema", Descriptor(good, payload, 3));
            Refuse($"{payload} says 2 and holds 1", Descriptor(plainEntries, payload, 2));
        }
        Refuse("saved views of schema 2", Descriptor(good, "savedviews.json", 2));

        RefuseTemplate("an unknown template field", template => template["Password"] = "canary");
        RefuseTemplate("a blank username", template => template["Username"] = "  ");
        RefuseTemplate("a username with spaces around it", template => template["Username"] = " Fictional ");
        RefuseTemplate("a username that's too long", template => template["Username"] = new string('x', ConnectionTemplate.MaxUsernameLength + 1));
        RefuseTemplate("tags that aren't normalised", template => template["Tags"] = new JsonArray("SQL", "sql"));
        RefuseTemplate("an empty list of tags", template => template["Tags"] = new JsonArray());
        RefuseTemplate("too many tags", template => template["Tags"] = new JsonArray([.. Enumerable.Range(0, ProfileTags.MaxCount + 1).Select(i => (JsonNode)$"Tag {i:00}")]));
        RefuseTemplate("an unknown environment", template => template["Environment"] = "Moon");
        RefuseTemplate("devices that are all default", template => template["LocalResources"] = new JsonObject
            { ["Clipboard"] = 0, ["Drives"] = 0, ["Printers"] = 0, ["Microphone"] = 0 });
        RefuseTemplate("a device setting that doesn't exist", template => template["LocalResources"]!["Clipboard"] = 9);
        RefuseTemplate("a display of defaults", template => template["Display"] = new JsonObject());
        RefuseTemplate("a width without a height", template => template["Display"] = new JsonObject { ["Width"] = 1280 });

        RefusePreferences("a pin without its view", preferences => preferences["PinnedViews"] = new JsonArray(Guid.NewGuid().ToString()));
        RefusePreferences("a view pinned twice", preferences => preferences["PinnedViews"] = new JsonArray(fixture.View.Id.ToString(), fixture.View.Id.ToString()));
        RefusePreferences("an empty list of pins", preferences => preferences["PinnedViews"] = new JsonArray());
        RefusePreferences("too many pins", preferences => preferences["PinnedViews"] = new JsonArray([.. Enumerable.Range(0, AppSettings.MaxPinnedViews + 1).Select(_ => (JsonNode)fixture.View.Id.ToString())]));
        RefusePreferences("a Production question written while it's on", preferences => preferences["ConfirmProductionConnections"] = true);
        RefusePreferences("a setting that a backup leaves out", preferences => preferences["DiagnosticLogEnabled"] = true);

        void RefuseTemplate(string label, Action<JsonNode> change) =>
            Refuse(label, Changed(good, "templates.json", templates => change(templates["Templates"]![0]!)));
        void RefusePreferences(string label, Action<JsonNode> change) => Refuse(label, Changed(good, "preferences.json", change));

        void Refuse(string label, (string Name, byte[] Data)[] entries)
        {
            PackEntries(candidate, entries);
            try { WorkspaceBackupArchive.Verify(candidate, CancellationToken.None); }
            catch (WorkspaceBackupException exception) when (exception.Problem == BackupProblem.Verification) { return; }
            throw new InvalidOperationException($"The validator accepted {label}.");
        }
    });

    /// <summary>The members System.Text.Json reads and writes, so what the app saves and nothing it works out.</summary>
    private static IEnumerable<JsonPropertyInfo> SavedMembers(Type type) =>
        JsonSerializerOptions.Default.GetTypeInfo(type).Properties.Where(member => member.Get is not null && member.Set is not null);

    private static void RequireFilled(object sample, object blank, string what, bool nested = true)
    {
        foreach (var member in SavedMembers(sample.GetType()))
        {
            var value = member.Get!(sample);
            Require(value is not null && (value is not ICollection list || list.Count > 0) && !Equals(value, member.Get!(blank)),
                $"The sample {what} doesn't set {member.Name}. Set it there, and keep it in the backup.");
            if (nested && value is not string && member.PropertyType is { IsEnum: false } type && type.Assembly == typeof(ConnectionProfile).Assembly)
                RequireFilled(value!, Activator.CreateInstance(type)!, $"{what}'s {member.Name}");
        }
    }

    private static void RequireSame(JsonNode expected, JsonNode actual, string what)
    {
        string[] names = [.. expected.AsObject().Select(member => member.Key).Union(actual.AsObject().Select(member => member.Key))];
        var different = names.Where(name => !JsonNode.DeepEquals(expected[name], actual[name])).ToArray();
        Require(different.Length == 0, $"The {what} differs in {string.Join(", ", different)}.");
    }

    private static JsonObject WithoutAddress(ConnectionProfile profile)
    {
        var node = JsonSerializer.SerializeToNode(profile)!.AsObject();
        node.Remove("Address");
        return node;
    }

    private static string Recover(string backup, string folder, string name)
    {
        var clean = Directory.CreateDirectory(Path.Combine(folder, name)).FullName;
        using var zip = ZipFile.OpenRead(backup);
        foreach (var (entry, file) in new[] { ("profiles.json", "connections.json"), ("templates.json", "templates.json"),
                     ("savedviews.json", "savedviews.json"), ("preferences.json", "settings.json") })
            zip.GetEntry(entry)!.ExtractToFile(Path.Combine(clean, file));
        return clean;
    }

    private static int SchemaOf(string file, string payload) =>
        WorkspaceBackupArchive.Verify(file, CancellationToken.None).Payloads.Single(item => item.Name == payload).SchemaVersion;

    private static byte[] Data((string Name, byte[] Data)[] entries, string name) => entries.Single(entry => entry.Name == name).Data;

    private static (string Name, byte[] Data)[] Descriptor((string Name, byte[] Data)[] entries, string payload, int schema) =>
        Replace(entries, "manifest.json", manifest =>
            manifest["payloads"]!.AsArray().Single(item => (string?)item!["name"] == payload)!["schemaVersion"] = schema);

    /// <summary>The entries with one payload changed and its length and digest corrected, so only the change can be refused.</summary>
    private static (string Name, byte[] Data)[] Changed((string Name, byte[] Data)[] entries, string payload, Action<JsonNode> change)
    {
        var changed = Replace(entries, payload, change);
        var bytes = Data(changed, payload);
        return Replace(changed, "manifest.json", manifest =>
        {
            var descriptor = manifest["payloads"]!.AsArray().Single(item => (string?)item!["name"] == payload)!;
            descriptor["sha256"] = Convert.ToHexString(SHA256.HashData(bytes));
            descriptor["bytes"] = bytes.Length;
        });
    }

    private static (string Name, byte[] Data)[] Replace((string Name, byte[] Data)[] entries, string name, Action<JsonNode> change)
    {
        var node = JsonNode.Parse(Data(entries, name))!;
        change(node);
        return [.. entries.Select(entry => entry.Name == name ? (name, Encoding.UTF8.GetBytes(node.ToJsonString())) : entry)];
    }

    private static void PackEntries(string path, (string Name, byte[] Data)[] entries)
    {
        using var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
        foreach (var (name, bytes) in entries)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
            entry.ExternalAttributes = 0;
            using var stream = entry.Open();
            stream.Write(bytes);
        }
    }
}
