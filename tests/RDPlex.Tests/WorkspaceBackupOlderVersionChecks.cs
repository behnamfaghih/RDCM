using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using RDCM;

/// <summary>
/// I8: what a published older version makes of today's backups, and today's code of the older version's. The older
/// version's own RDPlex.dll (RDCM.dll before 2.5) is loaded beside the current one and does the work, so nothing here
/// rests on reading its source. Opt-in: --backups-with-older-version &lt;its dll&gt; &lt;folder for the files&gt;.
/// The fixtures that every ordinary run reads were written by it. Fictional data only.
/// </summary>
internal static partial class WorkspaceBackupChecks
{
    public static void RunOlderFixtures(Action<string, Action> run) =>
        run("workspace backup I8: backups that the published 2.6.0 and 2.7.0 wrote still verify and come back", OlderFixtures);

    /// <summary>Runs the scenarios with one published version; 0 when all of them hold.</summary>
    public static int WithOlderVersion(string dll, string output)
    {
        var older = new OlderVersion(Path.GetFullPath(dll));
        Directory.CreateDirectory(output);
        var failures = 0;
        void Scenario(string name, Action check)
        {
            try
            {
                check();
                Console.WriteLine($"PASS {older.Version}: {name}");
            }
            catch (Exception exception)
            {
                failures++;
                Console.WriteLine($"FAIL {older.Version}: {name}: {(exception is TargetInvocationException { InnerException: { } inner } ? inner : exception).Message}");
            }
        }

        WithFolder(folder =>
        {
            string Backup(string name, WorkspaceFixture fixture, BackupPassphrase? passphrase = null)
            {
                var file = Path.Combine(folder, $"{name}.rdcmbackup");
                WorkspaceBackupArchive.Export(file, fixture.Capture(), true, CancellationToken.None, passphrase: passphrase);
                return file;
            }
            string New(string name) => Directory.CreateDirectory(Path.Combine(folder, name)).FullName;

            var plainFixture = new WorkspaceFixture(New("plain"));
            var plain = Backup("plain", plainFixture);
            Scenario("verifies a backup without the new fields", () => older.Verify(plain));

            var templated = new WorkspaceFixture(New("template"));
            templated.Template = templated.Template with { Username = "LAB\\Fictional", Environment = "Production" };
            templated.Templates.Save([templated.Template]);
            Scenario("refuses a backup whose template has more than name, port and group", () => older.Refuses(Backup("template", templated)));

            var preferring = new WorkspaceFixture(New("preferences"));
            preferring.Settings.PinnedViews = [preferring.View.Id];
            preferring.SettingsStore.Save(preferring.Settings);
            Scenario("refuses a backup with a pinned view", () => older.Refuses(Backup("preferences", preferring)));

            // What it refuses as a backup, it reads once the documented recovery, done with the current version, has put it back.
            var full = FullWorkspace(New("full"));
            var clean = Recover(Backup("full", full), folder, "recovered-by-current");
            Scenario("reads the recovered files, template and pinned view included", () => older.ReadsRecovered(clean, full.Template.Name));

            Scenario("writes a backup that the current version verifies and recovers, a template with name, port and group", () =>
            {
                var file = Path.Combine(output, $"workspace-{older.Version}.rdcmbackup");
                File.Delete(file);
                older.Export(Path.GetDirectoryName(full.ProfileStore.FilePath)!, file);
                RequireOlder(file, folder, older.Version);
                Console.WriteLine($"  Written by {older.Version}: {file}");
            });
        });
        Console.WriteLine(failures == 0 ? $"All scenarios hold with {older.Version}." : $"{failures} scenarios fail with {older.Version}.");
        return failures == 0 ? 0 : 1;
    }

    private static void OlderFixtures() => WithFolder(folder =>
    {
        foreach (var version in new[] { "2.6.0", "2.7.0" })
            RequireOlder(Path.Combine(ScreenshotTour.RepositoryRoot(), "tests", "RDPlex.Tests", "Fixtures", "workspace-backup", $"workspace-{version}.rdcmbackup"), folder, version);
    });

    private static void RequireOlder(string file, string folder, string version)
    {
        var manifest = WorkspaceBackupArchive.Verify(file, CancellationToken.None);
        Require(manifest.CreatedByVersion == version, $"The backup says {manifest.CreatedByVersion}, not {version}.");
        Require(SchemaOf(file, "templates.json") == 1 && SchemaOf(file, "preferences.json") == 1, $"{version} writes templates and preferences as schema 1.");
        var clean = Recover(file, folder, $"recovered-{version}");
        var profile = new ProfileStore(Path.Combine(clean, "connections.json")).Load().Single();
        var expected = FullProfile();
        Require(profile.Name == expected.Name && profile.Notes == expected.Notes && profile.Environment == expected.Environment &&
                profile.Display == expected.Display && profile.Gateway == expected.Gateway && profile.LocalResources == expected.LocalResources,
            $"A connection of a {version} backup didn't come back.");
        var template = new TemplateStore(Path.Combine(clean, "templates.json")).Load().Single();
        Require(template == new ConnectionTemplate(template.Id, "Fictional full template", 3391, "Lab/Sydney"), $"A template of a {version} backup didn't come back.");
        Require(new SavedViewStore(Path.Combine(clean, "savedviews.json")).Load().Single().Name == "Fictional view", $"A saved view of a {version} backup didn't come back.");
        var settings = new AppSettingsStore(Path.Combine(clean, "settings.json")).Load();
        Require(settings.FavoriteProfileIds.SequenceEqual([profile.Id]) && settings.PinnedViews is null && settings.ConfirmProductionConnections,
            $"The preferences of a {version} backup didn't come back.");
    }

    /// <summary>A published version's own storage code, called by name because its types aren't ours.</summary>
    private sealed class OlderVersion
    {
        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private readonly Assembly _assembly;

        public OlderVersion(string dll)
        {
            _assembly = new AssemblyLoadContext("older version").LoadFromAssemblyPath(dll);
            Require(_assembly != typeof(WorkspaceBackupArchive).Assembly, "The older version is the one under test.");
        }

        public string Version => _assembly.GetName().Version!.ToString(3);

        private Type Find(string name) => _assembly.GetType($"RDCM.{name}", throwOnError: true)!;

        public void Verify(string file) => Call(Find("WorkspaceBackupArchive"), null, "Verify", typeof(string), file, CancellationToken.None);

        public void Refuses(string file)
        {
            try { Verify(file); }
            catch (TargetInvocationException exception) when (exception.InnerException is { } inner && inner.GetType().Name == nameof(WorkspaceBackupException))
            {
                Console.WriteLine($"  It says: {inner.Message}");
                Require(inner.GetType().GetProperty("Problem")!.GetValue(inner)!.ToString() == nameof(BackupProblem.Verification), "It refuses it for another reason.");
                return;
            }
            throw new InvalidOperationException("It accepts the file.");
        }

        public void ReadsRecovered(string folder, string template)
        {
            var templates = (System.Collections.IEnumerable)Load("TemplateStore", folder, "templates.json").Value;
            var read = templates.Cast<object>().Single();
            Require((string)read.GetType().GetProperty("Name")!.GetValue(read)! == template && read.GetType().GetProperty("Username")!.GetValue(read) is string,
                "It doesn't read the template's username.");
            var (store, settings) = Load("AppSettingsStore", folder, "settings.json");
            Require(store.GetType().GetProperty("UnrecognisedField", Any)!.GetValue(store) is null, "It doesn't know a setting.");
            Require(settings.GetType().GetProperty("PinnedViews")!.GetValue(settings) is System.Collections.ICollection { Count: 1 }, "It doesn't read the pinned view.");
        }

        /// <summary>Loads the four files as that version's window does, and has it capture and write the backup.</summary>
        public void Export(string folder, string file)
        {
            var (profiles, inventory) = Load("ProfileStore", folder, "connections.json");
            var (settings, preferences) = Load("AppSettingsStore", folder, "settings.json");
            var templates = Create("TemplateStore", Path.Combine(folder, "templates.json"));
            var (views, saved) = Load("SavedViewStore", folder, "savedviews.json");
            object Setting(string name) => preferences.GetType().GetProperty(name)!.GetValue(preferences)!;
            var snapshot = Call(Find("WorkspaceBackupCapture"), null, "Take", Find("ProfileStore"), profiles, settings, templates, views, inventory, saved,
                Setting("Appearance"), Setting("CompactConnectionList"), Setting("SidebarCollapsed"), Setting("CollapsedGroups"), Setting("FavoriteProfileIds"),
                CancellationToken.None);
            Call(Find("WorkspaceBackupArchive"), null, "Export", typeof(string), file, snapshot!, true, CancellationToken.None);
        }

        private (object Store, object Value) Load(string store, string folder, string file)
        {
            var created = Create(store, Path.Combine(folder, file));
            return (created, Call(created.GetType(), created, "Load", null)!);
        }

        private object Create(string type, string path) => Activator.CreateInstance(Find(type), path)!;

        /// <summary>Calls a method with the values given and the defaults of the parameters after them.</summary>
        private static object? Call(Type type, object? target, string name, Type? first, params object[] values)
        {
            var method = type.GetMethods(Any).Single(candidate => candidate.Name == name && candidate.GetParameters() is var parameters &&
                parameters.Length >= values.Length && parameters.FirstOrDefault()?.ParameterType == first &&
                parameters.Skip(values.Length).All(parameter => parameter.HasDefaultValue));
            return method.Invoke(target, [.. values, .. method.GetParameters().Skip(values.Length).Select(parameter => parameter.DefaultValue)]);
        }
    }
}
