using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using RDCM;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;

/// <summary>
/// S17 (A8): richer templates. Synthetic templates and profiles in temporary folders only; no Remote Desktop host is
/// contacted and no user data is read. The 1.5.3 reader is represented by its strict four-member template schema.
/// </summary>
internal static class TemplateChecks
{
    private static readonly string[] LegacyMembers = ["Group", "Id", "Name", "Port"];

    public static void RunAll(Action<string, Action> run)
    {
        run("S17 template members: username, tags, local resources and display round-trip; default values are omitted so a plain template keeps 1.5.3's four members; invalid values are refused and nothing is written; no member names a credential",
            Members);
        run("S17 template checkpoint: the first save with a new member keeps the 1.5.3-format file byte for byte, once, beside it; plain saves, new files and files that already have new members keep none",
            Checkpoint);
        run("S17 template downgrade: a 1.5.3-style strict reader rejects the richer file but reads its backup and the checkpoint; a member newer than this version still recovers from the backup; workspace backups keep four template members",
            Downgrade);
        run("S17 apply template: only the values a template sets change, addresses, ports, names and notes stay, tags are added, a matching selection can't be applied, a stale review is refused, and Apply saves a recovery point first",
            ApplyPlan);
        run("S17 profile environment: a listed environment is saved per profile and omitted when none; unlisted values are refused; the first save with one keeps the 1.5.3-format file once as the before-1.9.0 checkpoint, which restores; edits and exports keep it",
            ProfileEnvironmentStorage);
    }

    // The connections file as 1.5.3 writes it: a bare array without an Environment member.
    private const string Release153Profiles = """
        [{"Id":"6a1d2c3b-4e5f-4a7b-8c9d-0e1f2a3b4c5d","Name":"Synthetic lab","Host":"lab.example.invalid","Port":3390,
          "Username":"","Group":"Lab","Notes":"","Tags":["sql"]}]
        """;

    private static void ProfileEnvironmentStorage() => WithFolder(folder =>
    {
        Check(new ConnectionProfile { Environment = " staging " }.Environment == "Staging" && new ConnectionProfile { Environment = " " }.Environment is null,
            "a profile's environment is held by its listed name; blank is none");
        foreach (var unlisted in new[] { "QA", "None" })
        {
            Check(ProfileValidation.Validate(new ConnectionProfile { Name = "Synthetic", Host = "bad.example.invalid", Environment = unlisted }, [])
                    is { Field: "environment" }, $"an unlisted environment ({unlisted}) is refused");
        }

        var path = Path.Combine(folder, "connections.json");
        var checkpoints = Path.Combine(folder, "profile-recovery", "before-1.9.0");
        File.WriteAllText(path, Release153Profiles);
        var store = new ProfileStore(path, preserveUpgradeCheckpoint: true);
        var profiles = store.Load();
        store.Save(profiles);
        Check(!File.ReadAllText(path).Contains("Environment", StringComparison.Ordinal) && !Directory.Exists(checkpoints),
            "a profile without an environment writes no member and keeps no 1.9.0 checkpoint");
        var before = File.ReadAllBytes(path);

        profiles = store.Load();
        profiles[0].Environment = "Production";
        store.Save(profiles);
        var checkpoint = Directory.GetFiles(checkpoints).Single();
        Check(File.ReadAllBytes(checkpoint).SequenceEqual(before), "the first save with an environment keeps the file it replaced, byte for byte");
        Check(!Directory.Exists(Path.Combine(folder, "profile-recovery", "before-1.7.0")), "an environment alone keeps no 1.7.0 display checkpoint");
        Check(new ProfileStore(path).Load().Single().Environment == "Production", "the environment round-trips through the store");
        var listed = store.GetRecoveryPoints().Single(point => point.UpgradeVersion == "1.9.0");
        Check(listed.DisplayName.StartsWith("Before 1.9.0 profile changes", StringComparison.Ordinal) &&
              store.ReadRecoveryPoint(listed).Single().Environment is null, "the checkpoint is listed, verified and holds no environment");
        var restore = store.PreviewRestore(store.Load(), listed);
        Check(restore.CanApply && restore.Rows.Single().Reason == "Environment: Production → none.",
            $"restoring the checkpoint removes the environment and says so: {restore.Rows.Single().Reason}");

        profiles = store.Load();
        profiles[0].Environment = "Test";
        store.Save(profiles);
        var reopened = new ProfileStore(path, preserveUpgradeCheckpoint: true);
        reopened.Save(reopened.Load());
        Check(Directory.GetFiles(checkpoints).Single() == checkpoint && File.ReadAllBytes(checkpoint).SequenceEqual(before),
            "later saves keep the one checkpoint unchanged");

        var target = new ConnectionProfile();
        typeof(MainWindow).GetMethod("CopyProfile", BindingFlags.NonPublic | BindingFlags.Static, [typeof(ConnectionProfile), typeof(ConnectionProfile)])!
            .Invoke(null, [reopened.Load().Single(), target]);
        Check(target.Environment == "Test" && reopened.Load().Single().Copy().Environment == "Test", "an edit applied to the list and a copy keep it");
        var export = Path.Combine(folder, "export.json");
        ProfileStore.Export(export, reopened.Load());
        Check(ProfileStore.ReadImport(export, out var unrecognised).Single().Environment == "Test" && unrecognised is null,
            "an export carries it and this version imports it");
    });

    private static void Members() => WithFolder(folder =>
    {
        var path = Path.Combine(folder, "templates.json");
        var store = new TemplateStore(path);
        store.Load();
        var plain = new ConnectionTemplate(Guid.NewGuid(), "Plain", 3390, "Lab")
        {
            Username = "  ", Tags = [], LocalResources = new RdpLocalResources(), Display = new ProfileDisplay { Scale = 100 }, Environment = "  "
        };
        Check(plain.Username is null && plain.Tags is null && plain.LocalResources is null && plain.Display is null &&
              plain.Environment is null && !plain.HoldsNewMembers,
            "blank, empty and default values, including no environment, are held as absent");
        var rich = Rich("Rich");
        Check(rich.Username == "ops" && rich.Tags!.SequenceEqual(["db", "web"]) && rich.HoldsNewMembers,
            "a username is trimmed and tags are de-duplicated and sorted as on profiles");
        Check(rich.Environment == "Production" && (plain with { Environment = "Test" }).HoldsNewMembers,
            "an environment is held by its listed name, whatever its case and spacing, and counts as a new member");
        Check(rich.DescribeExtras(copiedTags: 2) == rich.Extras &&
              rich.Extras == "username, 2 tags, local resources, display preferences, Production environment",
            "with every tag copied, the description is the template's own");
        Check(rich.DescribeExtras(copiedTags: 1) ==
              $"username, 1 of 2 tags (1 not added: a connection can have up to {ProfileTags.MaxCount} tags), local resources, display preferences, Production environment",
            $"tags that didn't fit are counted: {rich.DescribeExtras(copiedTags: 1)}");
        Check(rich.DescribeExtras(copiedTags: 0, alreadyAssignedTags: 2) ==
              "username, 0 of 2 tags (2 already assigned), local resources, display preferences, Production environment",
            "existing tags are not counted as additions or capacity exclusions");
        Check(rich.DescribeExtras(copiedTags: 0, alreadyAssignedTags: 1) ==
              $"username, 0 of 2 tags (1 already assigned, 1 not added: a connection can have up to {ProfileTags.MaxCount} tags), local resources, display preferences, Production environment",
            "a repeated copy distinguishes one existing tag from one excluded by the limit");
        store.Save([rich, plain]);
        using (var document = JsonDocument.Parse(File.ReadAllBytes(path)))
        {
            var root = document.RootElement;
            Check(root.GetProperty("Version").GetInt32() == 1, "the file keeps Version 1");
            var templates = root.GetProperty("Templates").EnumerateArray().ToArray();
            Check(Names(templates.Single(item => item.GetProperty("Name").GetString() == "Plain")).SequenceEqual(LegacyMembers),
                "a template with default values writes only 1.5.3's four members");
            Check(Names(templates.Single(item => item.GetProperty("Name").GetString() == "Rich"))
                    .SequenceEqual(["Display", "Environment", "Group", "Id", "LocalResources", "Name", "Port", "Tags", "Username"]),
                "a richer template writes each new member it holds");
            Check(!AllNames(root).Any(IsCredentialName), "no saved template member names a password, credential, secret or token");
        }
        var loaded = new TemplateStore(path).Load();
        Check(loaded.SequenceEqual([plain, rich]), "both templates load back equal, in name order");

        var before = File.ReadAllBytes(path);
        foreach (var invalid in new[]
                 {
                     plain with { Username = "line\nbreak" },
                     plain with { Username = new string('u', ConnectionTemplate.MaxUsernameLength + 1) },
                     plain with { Tags = Enumerable.Range(0, ProfileTags.MaxCount + 1).Select(index => $"tag{index}").ToArray() },
                     plain with { Tags = ["bad\ntag"] },
                     plain with { LocalResources = new RdpLocalResources { Drives = (RedirectionPreference)7 } },
                     plain with { Display = new ProfileDisplay { Width = -1, Height = 768 } },
                     plain with { Display = new ProfileDisplay { Width = 1024 } },
                     plain with { Environment = "QA" },
                     plain with { Environment = "None" }
                 })
        {
            Check(ConnectionTemplate.Validate(invalid) is not null, "an invalid template value is reported");
            Fails<InvalidDataException>(() => store.Save([invalid]));
        }
        Check(File.ReadAllBytes(path).SequenceEqual(before), "a refused template writes nothing");
    });

    private static void Checkpoint()
    {
        WithFolder(folder =>
        {
            var path = Path.Combine(folder, "templates.json");
            var id = Guid.NewGuid();
            File.WriteAllText(path, Legacy(id));
            var legacyBytes = File.ReadAllBytes(path);
            var store = new TemplateStore(path);
            var legacy = store.Load().Single();
            Check(legacy == new ConnectionTemplate(id, "Legacy", 3390, "Lab"), "a 1.5.3-format template file loads");
            Check(store.CheckpointPath == path + ".before-1.9.0.json", "the checkpoint sits beside the file under the store's name");
            store.Save([legacy with { Username = "ops" }]);
            Check(File.Exists(store.CheckpointPath) && File.ReadAllBytes(store.CheckpointPath).SequenceEqual(legacyBytes),
                "the first save with a new member keeps the 1.5.3 file it replaced, byte for byte");
            store.Save([legacy with { Username = "ops", Tags = ["web"] }]);
            var reopened = new TemplateStore(path);
            reopened.Load();
            reopened.Save([legacy]);
            reopened.Save([legacy with { Display = new ProfileDisplay { Width = 1280, Height = 720 } }]);
            Check(File.ReadAllBytes(store.CheckpointPath).SequenceEqual(legacyBytes) &&
                  Directory.GetFiles(folder, "templates.json.before-*").Length == 1,
                "the checkpoint is kept once and never replaced, by this or another store instance");
            File.Delete(store.CheckpointPath);
            reopened.Save([legacy with { Username = "other" }]);
            Check(!File.Exists(store.CheckpointPath), "a file that already has new members gets no misleading checkpoint");
        });

        WithFolder(folder =>
        {
            var path = Path.Combine(folder, "templates.json");
            var id = Guid.NewGuid();
            File.WriteAllText(path, Legacy(id));
            var store = new TemplateStore(path);
            var legacy = store.Load().Single();
            store.Save([legacy with { Port = 3391 }]);
            Check(!File.Exists(store.CheckpointPath), "a save without new members keeps no checkpoint");
            using (var document = JsonDocument.Parse(File.ReadAllBytes(path)))
            {
                Check(Names(document.RootElement).SequenceEqual(["Templates", "Version"]) &&
                      Names(document.RootElement.GetProperty("Templates")[0]).SequenceEqual(LegacyMembers),
                    "saving a 1.5.3 file without new members keeps 1.5.3's shape");
            }

            var fresh = new TemplateStore(Path.Combine(folder, "fresh", "templates.json"));
            fresh.Load();
            fresh.Save([Rich("Fresh")]);
            Check(!File.Exists(fresh.CheckpointPath), "a new file has nothing to keep");
        });
    }

    private static void Downgrade() => WithFolder(folder =>
    {
        var path = Path.Combine(folder, "templates.json");
        var id = Guid.NewGuid();
        File.WriteAllText(path, Legacy(id));
        var store = new TemplateStore(path);
        var legacy = store.Load().Single();
        store.Save([legacy with { Port = 3391 }]);
        store.Save([legacy with { Tags = ["web"], Display = new ProfileDisplay { StartFullScreen = true }, Environment = "Staging" }]);
        Check(new TemplateStore(path).Load().Single().Environment == "Staging", "this version reads the environment it wrote");
        Check(!StrictLegacyReads(path), "the 1.5.3 reader treats the richer file as unreadable, as TD-01 records");
        Check(StrictLegacyReads(path + ".bak") && StrictLegacyReads(store.CheckpointPath),
            "the backup it falls back to and the checkpoint are both readable by 1.5.3");

        // A member added after this version (no RDCM template has "Monitors"): the strict read refuses it, recovery uses the
        // backup, and the file is kept.
        var richer = File.ReadAllBytes(path);
        var node = JsonNode.Parse(richer)!;
        node["Templates"]![0]!["Monitors"] = 2;
        File.WriteAllText(path, node.ToJsonString());
        var newer = File.ReadAllBytes(path);
        var later = new TemplateStore(path);
        var recovered = later.Load().Single();
        Check(later.RecoveredFromBackup && recovered.Port == 3391 && recovered.Tags is null && recovered.Environment is null,
            "a template member this version doesn't know is detected and the backup is used");
        Check(File.ReadAllBytes(path).SequenceEqual(newer), "loading leaves the newer file unchanged");
        later.Save([recovered]);
        var kept = Directory.GetFiles(folder, "templates.json.corrupt-*");
        Check(kept.Length == 1 && File.ReadAllBytes(kept[0]).SequenceEqual(newer), "saving keeps the newer file byte for byte as a separate copy");

        var members = typeof(BackupTemplate).GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Select(property => property.Name).Order(StringComparer.Ordinal);
        Check(members.SequenceEqual(LegacyMembers), "workspace backups keep their four template members (TD-01 rule 4)");
    });

    private static void ApplyPlan() => WithFolder(folder =>
    {
        var store = new ProfileStore(Path.Combine(folder, "connections.json"));
        store.Load();
        var (alpha, beta, gamma) = Profiles();
        store.Save([alpha, beta, gamma]);
        var template = Web();
        var plan = store.PreviewApplyTemplate(store.Load(), [alpha.Id, beta.Id], template);
        Check(plan.Kind == ProfileChangeKind.ApplyTemplate && plan.CanApply && plan.ChangedIds.SequenceEqual([alpha.Id, beta.Id]) &&
              plan.TemplateName == "Web servers" && plan.Summary.Contains("“Web servers”", StringComparison.Ordinal) &&
              plan.Summary.Contains("Addresses, ports, names and notes aren't changed", StringComparison.Ordinal),
            "the review names the template and what it never changes");
        var (a, b) = (plan.After[0], plan.After[1]);
        Check(a.Group == "Web" && b.Group == "Web", "the template's group is applied");
        Check(a.Host == alpha.Host && a.Port == 3391 && b.Port == 3389 && a.Name == alpha.Name && a.Notes == "Keep these notes",
            "addresses, ports, names and notes are not changed");
        Check(a.Username == "alice" && b.Username == "", "a template without a username keeps each profile's username");
        Check(a.Tags!.SequenceEqual(["db", "web"]) && b.Tags!.SequenceEqual(["web"]), "the template's tags are added to each profile's own");
        Check(a.LocalResources == new RdpLocalResources { Clipboard = RedirectionPreference.Block, Drives = RedirectionPreference.Block } &&
              b.LocalResources == new RdpLocalResources { Clipboard = RedirectionPreference.Block },
            "resources the template sets change; resources it leaves at Default keep the profile's own");
        Check(a.Display == template.Display && b.Display == template.Display, "display preferences are copied");
        Check(a.Environment == "Staging" && b.Environment == "Staging" && plan.Rows[0].Reason.Contains("Environment: none → Staging.", StringComparison.Ordinal),
            "the template's environment is applied and the row shows it");
        var production = store.Load().Select(profile => profile.Copy()).ToList();
        production[0].Environment = "Production";
        var kept = ProfileChangePlan.ApplyTemplate(production, [alpha.Id], new ConnectionTemplate(Guid.NewGuid(), "No environment", 3389, "Alpha"));
        Check(!kept.CanApply && kept.After[0].Environment == "Production", "a template without an environment keeps each profile's own");
        Check(plan.After[2].Group == "Gamma" && plan.Before[0].Group == "Alpha", "an unselected profile and the reviewed originals are unchanged");
        Check(plan.Rows[0].Reason.Contains("Group:", StringComparison.Ordinal) &&
              plan.Rows[0].Reason.Contains("Display preferences for new tabs:", StringComparison.Ordinal),
            "each row lists the group and display changes");

        var named = ProfileChangePlan.ApplyTemplate(store.Load(), [alpha.Id], template with { Username = "ops" });
        Check(named.After[0].Username == "ops" && named.Rows[0].Reason.Contains("Username: “alice” → “ops”", StringComparison.Ordinal),
            "a template's username is applied only through the reviewed row that shows it");
        var plain = ProfileChangePlan.ApplyTemplate(store.Load(), [gamma.Id], new ConnectionTemplate(Guid.NewGuid(), "Plain", 3395, "Gamma"));
        Check(!plain.CanApply && plain.Rows.Single().Action == "Keep", "a template whose values already match can't be applied");
        Fails<ArgumentException>(() => ProfileChangePlan.ApplyTemplate(store.Load(), [alpha.Id], new ConnectionTemplate(Guid.NewGuid(), " ", 3389, "Lab")));

        Check(store.GetRecoveryPoints().Count == 0, "reviewing writes no recovery point");
        var point = store.Apply(plan);
        var saved = store.Load();
        Check(saved[0].Group == "Web" && saved[1].Display == template.Display && saved[2].Group == "Gamma", "Apply saves the reviewed change");
        Check(store.ReadRecoveryPoint(point).Select(profile => profile.Group).SequenceEqual(["Alpha", "Beta", "Gamma"]),
            "the recovery point holds the profiles before the template was applied");
        var again = store.PreviewApplyTemplate(store.Load(), [alpha.Id, beta.Id], template);
        Check(!again.CanApply && again.Rows.All(row => row.Action == "Keep"), "applying the same template again changes nothing");

        var stale = store.PreviewApplyTemplate(store.Load(), [gamma.Id], template);
        store.Save([.. store.Load(), new ConnectionProfile { Name = "Newer save", Host = "newer.example.invalid" }]);
        Fails<ProfileSourceChangedException>(() => store.Apply(stale));
        Check(store.Load().Count == 4 && store.Load()[2].Group == "Gamma" && store.GetRecoveryPoints().Count == 1,
            "a stale review is refused, writes nothing and keeps no recovery point");
    });

    /// <summary>The template editor's new fields, copying into a new profile, and Apply to selected through the review.</summary>
    public static void Desktop() => WithFolder(folder =>
    {
        var templates = new TemplateStore(Path.Combine(folder, "templates.json"));
        templates.Load();
        var manager = new TemplateManagerDialog(templates, []) { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            manager.Show();
            Idle(manager);
            Check(!Find<Button>(manager, "ApplyTemplateButton").IsVisible, "without a selection the manager offers no Apply");
            WithModal<TemplateEditorDialog>(manager, () => Click(manager, "NewTemplateButton"), editor =>
            {
                foreach (var name in new[] { "TemplateUsernameBox", "TemplateTagsBox", "TemplateClipboardBox", "TemplateDrivesBox",
                             "TemplatePrintersBox", "TemplateMicrophoneBox", "TemplateResolutionBox", "TemplateScaleBox", "TemplateFullScreenBox",
                             "TemplateEnvironmentBox" })
                {
                    Check(AutomationProperties.GetName(Find<FrameworkElement>(editor, name)).Length > 0, $"{name} is named for UI Automation");
                }
                Check(Find<ComboBox>(editor, "TemplateClipboardBox").SelectedItem is RedirectionPreference.Default &&
                      Equals(Find<ComboBox>(editor, "TemplateResolutionBox").SelectedItem, RemoteDisplayOptions.Resolutions[0]) &&
                      Equals(Find<ComboBox>(editor, "TemplateEnvironmentBox").SelectedItem, "None"),
                    "a new template starts with the defaults");
                Check(Find<ComboBox>(editor, "TemplateEnvironmentBox").Items.Cast<string>()
                        .SequenceEqual(["None", "Production", "Staging", "Test", "Development"]),
                    "the environment choices are None and the four listed environments");
                Find<ComboBox>(editor, "TemplateEnvironmentBox").SelectedItem = "Production";
                Find<TextBox>(editor, "TemplateNameBox").Text = "Synthetic rich";
                Find<TextBox>(editor, "TemplateUsernameBox").Text = "ops";
                Find<TextBox>(editor, "TemplateTagsBox").Text = "web; db";
                Find<ComboBox>(editor, "TemplateClipboardBox").SelectedItem = RedirectionPreference.Block;
                Find<ComboBox>(editor, "TemplateResolutionBox").SelectedItem = RemoteDisplayOptions.Resolutions.Single(item => item.Width == 1280);
                Find<CheckBox>(editor, "TemplateFullScreenBox").IsChecked = true;
                Click(editor, "TemplateSaveButton");
            });
            Idle(manager);
            var saved = templates.Load().Single();
            Check(saved.Username == "ops" && saved.Tags!.SequenceEqual(["db", "web"]) &&
                  saved.LocalResources == new RdpLocalResources { Clipboard = RedirectionPreference.Block } &&
                  saved.Display == new ProfileDisplay { Width = 1280, Height = 720, StartFullScreen = true } && saved.Environment == "Production",
                "the editor saves the username, tags, local resources, display preferences and environment");
            var list = Find<ListBox>(manager, "TemplatesList");
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            Check(AutomationProperties.GetName(row) == "Synthetic rich, port 3389, group General, username, 2 tags, local resources, display preferences, Production environment",
                $"the row names what the template copies: {AutomationProperties.GetName(row)}");
        }
        finally { manager.Close(); }

        // A display value this version doesn't offer is listed as saved and kept when the template is saved unchanged.
        var odd = new ConnectionTemplate(Guid.NewGuid(), "Odd display", 3389, "Lab") { Display = new ProfileDisplay { Width = 1000, Height = 700, Scale = 180 } };
        var oddEditor = new TemplateEditorDialog("Edit template", [odd], odd) { ShowInTaskbar = false };
        ShowModal(oddEditor, editor =>
        {
            Check(Find<ComboBox>(editor, "TemplateResolutionBox").SelectedItem is RemoteResolution { Label: var label } &&
                  label.EndsWith("(saved)", StringComparison.Ordinal), "an unoffered resolution is listed as saved");
            Click(editor, "TemplateSaveButton");
        });
        Check(oddEditor.Result == odd, "saving the template unchanged keeps its unoffered display values");

        // A new profile copies every value a template holds; a template without them keeps what was typed.
        var rich = templates.Load().Single();
        var plain = new ConnectionTemplate(Guid.NewGuid(), "Plain", 3390, "Lab");
        var profileEditor = new ProfileDialog(existingProfiles: [], templates: [plain, rich]) { ShowInTaskbar = false };
        ShowModal(profileEditor, editor =>
        {
            Find<TextBox>(editor, "UsernameBox").Text = "typed";
            var picker = Find<ComboBox>(editor, "ProfileTemplateBox");
            picker.SelectedItem = plain;
            Click(editor, "CopyTemplateButton");
            Check(Find<TextBox>(editor, "UsernameBox").Text == "typed" && Find<ItemsControl>(editor, "AssignedTags").Items.Count == 0 &&
                  !Find<TextBlock>(editor, "ProfileTemplateValues").Text.Contains("Also copied", StringComparison.Ordinal),
                "a template without a username or tags keeps what was typed");
            picker.SelectedItem = rich;
            Click(editor, "CopyTemplateButton");
            Check(Find<TextBox>(editor, "UsernameBox").Text == "ops" && Equals(Find<ComboBox>(editor, "EnvironmentBox").SelectedItem, "Production") &&
                  Find<TextBlock>(editor, "ProfileTemplateValues").Text.Contains(
                      "Also copied: username, 2 tags, local resources, display preferences, Production environment", StringComparison.Ordinal),
                "the preview says what else the template copied");
            Find<TextBox>(editor, "NameBox").Text = "Synthetic copy";
            Find<TextBox>(editor, "HostBox").Text = "copy.example.invalid";
            Click(editor, "SaveProfileButton");
        });
        var created = profileEditor.Profile;
        Check(profileEditor.DialogResult == true && created.Username == "ops" && created.Tags!.SequenceEqual(["db", "web"]) &&
              created.LocalResources == rich.LocalResources && created.Display == rich.Display && created.Port == 3389 && created.Group == "General" &&
              created.Environment == "Production",
            "the new profile holds copies of the template's values");

        // Tags beyond a connection's limit: only the ones that fit are added, and the preview and tag status say which weren't.
        var crowded = new ProfileDialog(existingProfiles: [], templates: [rich]) { ShowInTaskbar = false };
        ShowModal(crowded, editor =>
        {
            Find<Expander>(editor, "TagsExpander").IsExpanded = true;
            Idle(editor);
            for (var index = 1; index < ProfileTags.MaxCount; index++)
            {
                Find<ComboBox>(editor, "TagBox").Text = $"t{index:00}";
                Click(editor, "AddTagButton");
            }
            Find<ComboBox>(editor, "ProfileTemplateBox").SelectedItem = rich;
            Click(editor, "CopyTemplateButton");
            var assigned = Find<ItemsControl>(editor, "AssignedTags").Items.Cast<string>().ToArray();
            var preview = Find<TextBlock>(editor, "ProfileTemplateValues").Text;
            Check(assigned.Length == ProfileTags.MaxCount && assigned.Contains("db") && !assigned.Contains("web"),
                "only the template tags that fit are added");
            Check(preview.Contains($"1 of 2 tags (1 not added: a connection can have up to {ProfileTags.MaxCount} tags)", StringComparison.Ordinal) &&
                  !preview.Contains("2 tags,", StringComparison.Ordinal),
                $"the preview reports the tags actually copied: {preview}");
            Check(Find<TextBlock>(editor, "TagStatus").Text.Contains("Not added from the template: web", StringComparison.Ordinal),
                $"the tag status names the tag that wasn't added: {Find<TextBlock>(editor, "TagStatus").Text}");
            // The first copy filled the last slot with db. A second copy cannot add either tag.
            var templatePicker = Find<ComboBox>(editor, "ProfileTemplateBox");
            Check(Find<Button>(editor, "CopyTemplateButton").IsEnabled,
                $"the second copy is available; rich template selected: {Equals(templatePicker.SelectedItem, rich)}");
            Check(Equals(templatePicker.SelectedItem, rich),
                "the first copy keeps the rich template selected for the repeated copy");
            Click(editor, "CopyTemplateButton");
            var repeatedPreview = Find<TextBlock>(editor, "ProfileTemplateValues").Text;
            Check(Equals(templatePicker.SelectedItem, rich),
                $"the repeated copy keeps the rich template selected; preview: {repeatedPreview}");
            Check(Find<ItemsControl>(editor, "AssignedTags").Items.Cast<string>().SequenceEqual(assigned),
                "copying again keeps the full tag list unchanged without duplicating db");
            Check(repeatedPreview.Contains($"0 of 2 tags (1 already assigned, 1 not added: a connection can have up to {ProfileTags.MaxCount} tags)", StringComparison.Ordinal),
                $"the repeated copy distinguishes existing db from excluded web: {repeatedPreview}");
            Check(Find<TextBlock>(editor, "TagStatus").Text.Contains("Not added from the template: web", StringComparison.Ordinal),
                "the repeated copy keeps the capacity warning for web");
            Find<TextBox>(editor, "NameBox").Text = "Synthetic crowded";
            Find<TextBox>(editor, "HostBox").Text = "crowded.example.invalid";
            Click(editor, "SaveProfileButton");
        });
        Check(crowded.DialogResult == true && crowded.Profile.Tags!.Count == ProfileTags.MaxCount && crowded.Profile.Environment == "Production",
            "the crowded profile saves with the tags that fit and the template's environment");
        Check(ProfileTags.Contains(crowded.Profile.Tags, "db") && !ProfileTags.Contains(crowded.Profile.Tags, "web"),
            "saving after a repeated copy keeps db and excludes web");

        // Apply to selected: the manager offers it for the selection, Cancel in the review writes nothing, Apply saves a recovery point first.
        var store = new ProfileStore(Path.Combine(folder, "connections.json"));
        var (alpha, beta, gamma) = Profiles();
        store.Save([alpha, beta, gamma]);
        var owner = new MainWindow(store, new AppSettingsStore(Path.Combine(folder, "settings.json"))) { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            owner.Show();
            Idle(owner);
            var registry = (CommandRegistry)typeof(MainWindow).GetField("_commands", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;
            var apply = registry.Get("connection.applytemplate");
            Check(apply.MultiSelection == MultiSelectionBehaviour.AllSelected && apply.ShowInPalette && !apply.CanExecute(),
                "Apply a template to selected connections is a Go to… command for every selected connection");
            var connections = Find<ListBox>(owner, "ConnectionsList");
            connections.SelectedItems.Clear();
            foreach (var profile in owner.Profiles.Where(profile => profile.Id == alpha.Id || profile.Id == beta.Id)) connections.SelectedItems.Add(profile);
            Idle(owner);
            Check(apply.CanExecute(), "the command is available for the selection");
            var original = File.ReadAllBytes(store.FilePath);

            Drive(owner, apply.Execute,
                window =>
                {
                    var dialog = Expect<TemplateManagerDialog>(window);
                    Find<ListBox>(dialog, "TemplatesList").SelectedIndex = 0;
                    var button = Find<Button>(dialog, "ApplyTemplateButton");
                    Check(button.IsVisible && button.IsEnabled && AutomationProperties.GetName(button) == "Apply Synthetic rich to 2 selected connections",
                        $"Apply names the template and the selection: {AutomationProperties.GetName(button)}");
                    Click(dialog, "ApplyTemplateButton");
                },
                window =>
                {
                    var review = Expect<ProfileReviewDialog>(window);
                    Check(review.Title == "Review applying a template" && review.Plan is { Kind: ProfileChangeKind.ApplyTemplate, CanApply: true },
                        "the review is titled for a template and holds its plan");
                    review.DialogResult = false;
                });
            Check(File.ReadAllBytes(store.FilePath).SequenceEqual(original) && store.GetRecoveryPoints().Count == 0,
                "Cancel in the review writes nothing");

            Drive(owner, apply.Execute,
                window =>
                {
                    var dialog = Expect<TemplateManagerDialog>(window);
                    Find<ListBox>(dialog, "TemplatesList").SelectedIndex = 0;
                    Click(dialog, "ApplyTemplateButton");
                },
                window => Click(Expect<ProfileReviewDialog>(window), "ApplyButton"));
            var applied = store.Load();
            Check(applied[0].Username == "ops" && applied[1].Username == "ops" && applied[0].Group == "General" &&
                  applied[0].Display == rich.Display && applied[0].Environment == "Production" && applied[1].Environment == "Production" &&
                  applied[2].Group == "Gamma" && applied[2].Username == "" && applied[2].Environment is null,
                "Apply changes only the selected profiles");
            Check(store.GetRecoveryPoints().Count == 1, "Apply saved a recovery point first");
        }
        finally { owner.Close(); }
    });

    private static ConnectionTemplate Rich(string name) => new(Guid.NewGuid(), name, 3391, "Lab")
    {
        Username = " ops ",
        Tags = ["web", "db", "WEB"],
        LocalResources = new RdpLocalResources { Clipboard = RedirectionPreference.Block, Drives = RedirectionPreference.Allow },
        Display = new ProfileDisplay { Width = 1920, Height = 1080, Scale = 125, StartFullScreen = true },
        Environment = " production "
    };

    private static ConnectionTemplate Web() => new(Guid.NewGuid(), "Web servers", 3395, "Web")
    {
        Environment = "Staging",
        Tags = ["web"],
        LocalResources = new RdpLocalResources { Clipboard = RedirectionPreference.Block },
        Display = new ProfileDisplay { Width = 1280, Height = 720 }
    };

    private static (ConnectionProfile Alpha, ConnectionProfile Beta, ConnectionProfile Gamma) Profiles() =>
    (
        new ConnectionProfile
        {
            Name = "Synthetic alpha", Host = "alpha.example.invalid", Port = 3391, Group = "Alpha", Username = "alice",
            Notes = "Keep these notes", Tags = ["db"], LocalResources = new RdpLocalResources { Drives = RedirectionPreference.Block }
        },
        new ConnectionProfile { Name = "Synthetic beta", Host = "beta.example.invalid", Group = "Beta" },
        new ConnectionProfile { Name = "Synthetic gamma", Host = "gamma.example.invalid", Group = "Gamma" }
    );

    // The template file as 1.5.3 writes it: indented, four members per template.
    private static string Legacy(Guid id) => $$"""
        {
          "Version": 1,
          "Templates": [
            {
              "Id": "{{id}}",
              "Name": "Legacy",
              "Port": 3390,
              "Group": "Lab"
            }
          ]
        }
        """;

    // 1.5.3 reads templates strictly: a root of Version and Templates, and exactly four members per template.
    private static bool StrictLegacyReads(string file)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(file));
        var root = document.RootElement;
        return Names(root).SequenceEqual(["Templates", "Version"]) && root.GetProperty("Version").GetInt32() == 1 &&
               root.GetProperty("Templates").EnumerateArray().All(item => Names(item).SequenceEqual(LegacyMembers));
    }

    private static string[] Names(JsonElement element) =>
        element.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToArray();

    private static IEnumerable<string> AllNames(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().SelectMany(property => AllNames(property.Value).Prepend(property.Name)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(AllNames),
        _ => []
    };

    private static bool IsCredentialName(string name) =>
        new[] { "pass", "credential", "secret", "token" }.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));

    /// <summary>Opens a modal flow and runs one step on each dialog it shows, in order.</summary>
    private static void Drive(MainWindow owner, Action open, params Action<Window>[] steps)
    {
        var index = 0;
        var attempts = 0;
        var done = false;
        Window? last = null;
        ExceptionDispatchInfo? failure = null;
        void Next() => owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, Step);
        void Step()
        {
            if (done || failure is not null || index >= steps.Length) return;
            var modal = Application.Current.Windows.OfType<Window>().LastOrDefault(window => window.Owner == owner && window.IsVisible);
            if (modal is null || ReferenceEquals(modal, last))
            {
                if (++attempts < 500) Next();
                return;
            }
            last = modal;
            attempts = 0;
            try
            {
                steps[index++](modal);
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
                modal.Close();
                return;
            }
            if (index < steps.Length) Next();
        }
        Next();
        try
        {
            open();
            Idle(owner);
        }
        finally
        {
            done = true;
        }
        failure?.Throw();
        Check(index == steps.Length, $"the flow showed {index} of {steps.Length} expected dialogs");
    }

    private static void WithModal<T>(Window owner, Action open, Action<T> drive) where T : Window
    {
        var found = false;
        ExceptionDispatchInfo? failure = null;
        var interaction = owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var modal = owner.OwnedWindows.OfType<T>().SingleOrDefault(window => window.IsVisible);
            found = modal is not null;
            if (modal is null) return;
            try { drive(modal); }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
                modal.Close();
            }
        });
        open();
        interaction.Abort();
        failure?.Throw();
        Check(found, $"{typeof(T).Name} opened");
    }

    private static void ShowModal<T>(T dialog, Action<T> drive) where T : Window
    {
        ExceptionDispatchInfo? failure = null;
        var interaction = dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            try { drive(dialog); }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
                dialog.Close();
            }
        });
        dialog.ShowDialog();
        interaction.Abort();
        failure?.Throw();
    }

    private static T Expect<T>(Window window) where T : Window =>
        window as T ?? throw new InvalidOperationException($"Expected {typeof(T).Name}, found {window.GetType().Name} '{window.Title}'.");

    private static void Click(Window window, string name) =>
        Find<Button>(window, name).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    private static T Find<T>(FrameworkElement scope, string name) where T : class =>
        scope.FindName(name) as T ?? throw new InvalidOperationException($"{name} is missing or isn't a {typeof(T).Name}.");

    private static void Idle(FrameworkElement element) =>
        element.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, element.UpdateLayout);

    private static void WithFolder(Action<string> check)
    {
        var directory = Directory.CreateTempSubdirectory("rdcm-s17-");
        try { check(directory.FullName); }
        finally { directory.Delete(recursive: true); }
    }

    private static void Check(bool condition, string scenario)
    {
        if (!condition) throw new InvalidOperationException($"S17 check failed: {scenario}");
    }

    private static void Fails<TException>(Action action) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }
}
