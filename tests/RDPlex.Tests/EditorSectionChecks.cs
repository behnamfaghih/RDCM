using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;
using Point = System.Windows.Point;

/// <summary>
/// S12 (C3): the connection editor's sections. Synthetic profiles and templates only; no Remote Desktop control or host
/// is involved, and nothing outside a temporary folder is read or written.
/// </summary>
internal static class EditorSectionChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const double Tolerance = 0.5;

    // "General fits without scrolling at 100%": the smallest common display, 1280 × 720 at 100%, less a 48-pixel taskbar.
    private const double SmallWorkAreaHeight = 672;

    private static readonly string[] SectionNames = ["General", "Sign-in", "RD Gateway", "Wake-on-LAN", "Display", "Local resources", "Notes"];
    private static readonly int NotesIndex = Array.IndexOf(SectionNames, "Notes");

    private static readonly (string Section, string Target)[] Sections =
    [
        ("GeneralSection", "NameBox"), ("SignInSection", "UsernameBox"), ("GatewayExpander", "GatewayBox"), ("WakeExpander", "WakeMacBox"),
        ("DisplayExpander", "DisplayResolution"), ("LocalResourcesExpander", "ClipboardPreference"), ("NotesSection", "NotesBox")
    ];

    private static readonly (string Heading, string Text)[] TextHeadings =
        [("GeneralHeading", "General"), ("SignInHeading", "Sign-in"), ("NotesHeading", "Notes")];

    /// <summary>Headings, the section list, keyboard routes into every section, and General's fit, on each monitor scale.</summary>
    public static void SectionsAndHeadings()
    {
        foreach (var monitor in MonitorLayout.GetMonitors().DistinctBy(monitor => monitor.Dpi))
        {
            using var fixture = new Fixture(monitor);
            var owner = fixture.Owner;
            var context = $"on a {monitor.Dpi.Value} DPI monitor";
            var template = new ConnectionTemplate(Guid.NewGuid(), "Synthetic template", 3390, "Synthetic group");
            Modal<ProfileDialog>(owner,
                () => new ProfileDialog(existingProfiles: owner.Profiles.ToList(), templates: [template]) { Owner = owner }.ShowDialog(),
                editor =>
                {
                    var list = Find<ListBox>(editor, "SectionList");
                    Check((int)Math.Round(VisualTreeHelper.GetDpi(editor).PixelsPerInchX) == monitor.Dpi.Value,
                        $"the editor opens at its owner's DPI {context}");
                    Check(Find<FrameworkElement>(editor, "TemplatePanel").IsVisible,
                        $"a new connection with templates shows the template picker in General {context}");

                    // Announced as headings: the title at level 1, every section at level 2.
                    Check(HeadingLevel(Find<TextBlock>(editor, "HeadingText")) == AutomationHeadingLevel.Level1,
                        "the editor title is a level 1 heading");
                    foreach (var (name, text) in TextHeadings)
                    {
                        var heading = Find<TextBlock>(editor, name);
                        var peer = UIElementAutomationPeer.CreatePeerForElement(heading);
                        Check(heading.Text == text && heading.IsVisible && peer.IsControlElement() &&
                              peer.GetHeadingLevel() == AutomationHeadingLevel.Level2,
                            $"the {text} section starts with a visible level 2 heading");
                    }
                    foreach (var name in new[] { "GatewayExpander", "WakeExpander", "DisplayExpander", "LocalResourcesExpander" })
                    {
                        Check(HeadingLevel(Find<Expander>(editor, name)) == AutomationHeadingLevel.Level2,
                            $"{name} is its section's level 2 heading");
                    }

                    // The section list names the sections in form order.
                    Check(list.Items.OfType<ListBoxItem>().Select(row => row.Content as string).SequenceEqual(SectionNames),
                        "the section list shows General, Sign-in, Display, Local resources and Notes, in that order");
                    Check(new ListBoxAutomationPeer(list).GetName() == "Connection editor sections" &&
                          AutomationProperties.GetHelpText(list).Contains("Enter", StringComparison.Ordinal),
                        "the section list is named and says how to use it");
                    var panel = Find<StackPanel>(editor, "SectionsPanel");
                    Check(Sections.Select(entry => panel.Children.IndexOf(Find<UIElement>(editor, entry.Section)))
                            .SequenceEqual(Enumerable.Range(0, Sections.Length)),
                        "the form's sections are in the list's order");
                    Check(Find<TextBox>(editor, "NameBox").IsKeyboardFocused && list.SelectedIndex == 0,
                        $"the editor opens on General with focus in Name {context}");

                    RequireGeneralFits(editor, monitor, context);

                    // Keyboard: Shift+Tab from Name reaches the list; Enter on a row goes to that section.
                    MoveUntil(() => list.IsKeyboardFocusWithin, FocusNavigationDirection.Previous,
                        $"Shift+Tab from Name reaches the section list {context}");
                    for (var index = 0; index < Sections.Length; index++)
                    {
                        GoTo(editor, index);
                        var section = Find<FrameworkElement>(editor, Sections[index].Section);
                        var target = Find<Control>(editor, Sections[index].Target);
                        var scroller = Find<ScrollViewer>(editor, "EditorScroller");
                        var top = section.TranslatePoint(new Point(), scroller).Y;
                        Check(editor.IsVisible, $"Enter in the section list goes to {SectionNames[index]} and doesn't save");
                        Check(target.IsKeyboardFocusWithin && list.SelectedIndex == index,
                            $"Enter on {SectionNames[index]} moves focus to {Sections[index].Target} {context}");
                        Check(section is not Expander expander || expander.IsExpanded,
                            $"going to {SectionNames[index]} opens it");
                        Check(top >= -Tolerance && top < scroller.ViewportHeight,
                            $"{SectionNames[index]}'s heading is in view after Enter {context}: {top:0.#} of {scroller.ViewportHeight:0.#}");
                    }

                    // Tab, access keys and validation move focus without the list; the list follows the current section.
                    Find<TextBox>(editor, "HostBox").Focus();
                    Idle(editor);
                    Check(list.SelectedIndex == 0, "focus in Computer selects General in the list");
                    Find<TextBox>(editor, "UsernameBox").Focus();
                    Idle(editor);
                    Check(list.SelectedIndex == 1, "focus in Username selects Sign-in in the list");
                    Check(IsUnchanged(editor), "going to sections and opening them is not an unsaved change");
                    editor.Close();
                    Check(!editor.IsVisible, "closing after only moving between sections asks nothing");
                });
        }
    }

    /// <summary>Validation errors and the unsaved-changes prompt work as before, across sections.</summary>
    public static void ValidationAndUnsavedChanges()
    {
        var monitor = MonitorLayout.GetMonitors().OrderByDescending(monitor => monitor.IsPrimary).First();
        using var fixture = new Fixture(monitor);
        var owner = fixture.Owner;
        Find<ListBox>(owner, "ConnectionsList").SelectedItem = owner.Profiles.Single();
        var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(owner)!;
        Modal<ProfileDialog>(owner, commands.Get("connection.edit").Execute, editor =>
        {
            var list = Find<ListBox>(editor, "SectionList");
            var name = Find<TextBox>(editor, "NameBox");
            var username = Find<TextBox>(editor, "UsernameBox");
            var save = Find<Button>(editor, "SaveProfileButton");
            MoveUntil(() => list.IsKeyboardFocusWithin, FocusNavigationDirection.Previous, "Shift+Tab from Name reaches the section list");
            GoTo(editor, NotesIndex);

            name.Text = "";
            Invoke(save);
            Check(editor.IsVisible && Find<TextBlock>(editor, "NameError").Text == "Enter a connection name." &&
                  name.IsKeyboardFocused && list.SelectedIndex == 0,
                "an empty name is reported on Name, which takes focus, and the list returns to General");

            name.Text = "Synthetic edited";
            username.Text = "synthetic\nline";
            Invoke(save);
            Check(editor.IsVisible && Find<TextBlock>(editor, "UsernameError").Text == "Username cannot contain line breaks." &&
                  username.IsKeyboardFocused && list.SelectedIndex == 1,
                "a username error is reported on Username and the list shows Sign-in");
            username.Text = "";

            Modal<ChoiceDialog>(editor, () => Invoke(FindButton(editor, "Cancel")), confirm => Invoke(FindButton(confirm, "Keep editing")));
            Check(editor.IsVisible, "Cancel with unsaved changes still asks, and Keep editing keeps the form");
            Invoke(save);
        });
        Check(fixture.Profiles.Load().Single() is { Name: "Synthetic edited", Username: "" },
            "the corrected edit saves through the existing path");
    }

    // A14 fixtures. Line breaks typed in the editor arrive as CR LF and are kept as "\n"; older versions read one line.
    private const string TypedNotes = "Rack 4\r\n  Call ops first \r\n\r\nVLAN 12";
    private const string ExactNotes = "Rack 4\n  Call ops first \n\nVLAN 12";
    private const string OneLineNotes = "Rack 4 / Call ops first / VLAN 12";

    // The shape 1.5.3 wrote: a bare array with single-line Notes and no MultilineNotes member.
    private const string Release153 = """
        [{"Id":"0f8a3c52-1d2e-4b7a-9c61-5e2f4a7b8c90","Name":"Lab","Host":"lab.example.invalid","Port":3390,
          "Username":"LAB\\synthetic","Group":"Lab","Notes":"Synthetic","Tags":["SQL"],"LocalResources":{"Clipboard":2}}]
        """;

    /// <summary>
    /// A14 storage: several lines save as a single-line "Notes" that 1.5.3 accepts plus the exact MultilineNotes, round-trip
    /// through the store, exports and recovery points, keep the TD-01 checkpoint, and never make a profile invalid.
    /// </summary>
    public static void MultilineNotesStorage()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-a14-").FullName;
        try
        {
            var path = Path.Combine(folder, "connections.json");
            var checkpoints = Path.Combine(folder, "profile-recovery", "before-1.7.0");
            File.WriteAllText(path, Release153);
            var store = new ProfileStore(path, preserveUpgradeCheckpoint: true);
            var profiles = store.Load();
            Check(store.UnrecognisedField is null && profiles.Single().Notes == "Synthetic", "1.5.3 notes load unchanged");
            store.Save(profiles);
            var before = File.ReadAllBytes(path);
            var legacyNames = MemberNames(File.ReadAllText(path));
            // 1.5.3 also writes the computed Address last (see the 1.5.3-shaped fixtures in ForwardCompatibilityChecks).
            Check(legacyNames.SequenceEqual(["Id", "Name", "Host", "Port", "Username", "Group", "Notes", "Tags", "LocalResources", "Address"]),
                $"single-line notes keep 1.5.3's members in 1.5.3's order: {string.Join(", ", legacyNames)}");
            store.Save(store.Load());
            Check(File.ReadAllBytes(path).SequenceEqual(before) && !Directory.Exists(checkpoints),
                "saving single-line notes again changes nothing and keeps no checkpoint");

            profiles = store.Load();
            profiles[0].Notes = TypedNotes;
            Check(ProfileValidation.Validate(profiles[0], []) is null, "notes with line breaks are valid");
            store.Save(profiles);
            var text = File.ReadAllText(path);
            var entry = JsonDocument.Parse(text).RootElement[0];
            Check(entry.GetProperty("Notes").GetString() == OneLineNotes && entry.GetProperty("MultilineNotes").GetString() == ExactNotes &&
                  MemberNames(text).Where(name => name != "MultilineNotes").SequenceEqual(legacyNames) &&
                  MemberNames(text).SequenceEqual(["Id", "Name", "Host", "Port", "Username", "Group", "Notes", "Tags", "LocalResources",
                      "MultilineNotes", "Address"]),
                $"several lines save as one-line Notes in the same place plus the exact MultilineNotes, with every 1.5.3 member in order: {string.Join(", ", MemberNames(text))}");
            Check(File.ReadAllBytes(Directory.GetFiles(checkpoints).Single()).SequenceEqual(before),
                "the first save with several lines keeps the before-1.7.0 checkpoint of the file as it was");
            var reopened = new ProfileStore(path);
            Check(reopened.Load().Single().Notes == ExactNotes && reopened.UnrecognisedField is null,
                "the lines reload exactly, CR LF as \\n, and this version recognises every member");

            // 1.5.3 reads leniently and skips a profile only when Notes contain CR or LF (ProfileValidation in 1.5.3).
            var old = JsonSerializer.Deserialize<List<Release153Profile>>(text)!.Single();
            Check(old is { Name: "Lab", Host: "lab.example.invalid", Port: 3390, Group: "Lab", Notes: OneLineNotes, Tags: ["SQL"] } &&
                  !old.Notes.Contains('\r') && !old.Notes.Contains('\n'),
                "1.5.3 reads the profile with one-line Notes it accepts");
            File.WriteAllText(path, JsonSerializer.Serialize(new[] { old }));
            Check(new ProfileStore(path).Load().Single() is { Name: "Lab", Notes: OneLineNotes, Tags: ["SQL"] },
                "after a 1.5.3 save the profile and its note text remain, as one line");

            // Reading: Notes win when they no longer match the lines; invalid input stays invalid.
            static string Entry(string notes, string lines) =>
                $$"""[{"Id":"{{Guid.NewGuid()}}","Name":"Lab","Host":"lab.example.invalid","Port":3389,"Username":"","Group":"Lab","Notes":{{notes}},"MultilineNotes":{{lines}}}]""";
            Check(ProfileStore.Deserialize(Entry("\"Changed elsewhere\"", "\"Rack 4\\nVLAN 12\"")).Single().Notes == "Changed elsewhere",
                "Notes edited by a version without MultilineNotes win over the stale lines");
            Check(ProfileStore.Deserialize(Entry("\"Rack 4 / VLAN 12\"", "\"Rack 4\\r\\nVLAN 12\""), out var unknown).Single().Notes ==
                  "Rack 4\nVLAN 12" && unknown is null, "matching lines load with \\n line breaks");
            var missing = ProfileStore.Deserialize(Entry("null", "\"Rack 4\\nVLAN 12\"")).Single();
            Check(missing.Notes is null && ProfileValidation.Validate(missing, [])?.Field == "notes",
                "missing Notes stay invalid even with MultilineNotes");
            JsonException? damaged = null;
            try { ProfileStore.Deserialize(Entry("\"x\"", "5")); }
            catch (JsonException exception) { damaged = exception; }
            Check(damaged is not null, "MultilineNotes that aren't text are damaged data");

            // Copies, exports, recovery points and workspace backups.
            var lines = new ConnectionProfile { Name = "Lines", Host = "lines.example.invalid", Notes = ExactNotes };
            Check(lines.Copy().Notes == ExactNotes, "a profile copy keeps the lines");
            var export = Path.Combine(folder, "export.json");
            ProfileStore.Export(export, [lines]);
            Check(ProfileStore.ReadImport(export, out var exportUnknown).Single().Notes == ExactNotes && exportUnknown is null,
                "an export carries the lines and this version imports them");
            var plainPath = Path.Combine(folder, "plain.json");
            var plain = new ProfileStore(plainPath);
            plain.Load();
            plain.Save([lines]);
            var incoming = Path.Combine(folder, "incoming.json");
            ProfileStore.Export(incoming, [new ConnectionProfile { Name = "Other", Host = "other.example.invalid" }]);
            var reviewed = new ProfileStore(plainPath);
            var point = reviewed.Apply(reviewed.PreviewImport(reviewed.Load(), incoming));
            Check(reviewed.ReadRecoveryPoint(point).Single().Notes == ExactNotes, "a recovery point keeps the lines");
            Check(BackupProfile.Capture(lines).Notes == OneLineNotes,
                "a workspace backup keeps its schema and the one-line Notes every version restores");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// A14 keyboard: Enter in Notes adds a line, Tab leaves the box, validation and unsaved changes work as before, the
    /// lines save and reload through the existing edit path, and Ctrl+Enter from Notes saves and connects once.
    /// </summary>
    public static void MultilineNotesKeyboard()
    {
        var monitor = MonitorLayout.GetMonitors().OrderByDescending(monitor => monitor.IsPrimary).First();
        using var fixture = new Fixture(monitor);
        var owner = fixture.Owner;
        var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(owner)!;
        Find<ListBox>(owner, "ConnectionsList").SelectedItem = owner.Profiles.Single();
        Modal<ProfileDialog>(owner, commands.Get("connection.edit").Execute, editor =>
        {
            var notes = Find<TextBox>(editor, "NotesBox");
            var name = Find<TextBox>(editor, "NameBox");
            var save = Find<Button>(editor, "SaveProfileButton");
            Check(notes.AcceptsReturn && !notes.AcceptsTab &&
                  AutomationProperties.GetHelpText(notes).Contains("Ctrl+Enter", StringComparison.Ordinal),
                "Notes accept Enter, leave Tab to move focus, and say how Enter and Ctrl+Enter work");
            GoTo(editor, NotesIndex);
            Check(notes.IsKeyboardFocused, "going to Notes focuses the box");

            notes.Text = "Rack 4";
            notes.CaretIndex = notes.Text.Length;
            Check(!editor.HandleEditorKey(Key.Enter, ModifierKeys.None), "the form leaves plain Enter in Notes to the box");
            Press(notes, Key.Enter);
            Idle(editor);
            notes.AppendText("Call ops first");
            Check(editor.IsVisible && ConnectionProfile.NormalizeLineBreaks(notes.Text) == "Rack 4\nCall ops first",
                "Enter in Notes adds a line and doesn't save");
            Check(notes.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)) && !notes.IsKeyboardFocusWithin,
                "Tab moves focus out of Notes");

            name.Text = "";
            Invoke(save);
            Check(editor.IsVisible && Find<TextBlock>(editor, "NameError").Text == "Enter a connection name." && name.IsKeyboardFocused &&
                  ConnectionProfile.NormalizeLineBreaks(notes.Text) == "Rack 4\nCall ops first",
                "a validation error still focuses its field and keeps the lines");
            name.Text = "Synthetic edited";
            Modal<ChoiceDialog>(editor, () => Invoke(FindButton(editor, "Cancel")), confirm => Invoke(FindButton(confirm, "Keep editing")));
            Check(editor.IsVisible, "unsaved lines still ask before closing, and Keep editing keeps the form");
            Invoke(save);
        });
        Check(fixture.Profiles.Load().Single() is { Name: "Synthetic edited", Notes: "Rack 4\nCall ops first" },
            "the lines save through the existing edit path and reload");

        Find<ListBox>(owner, "ConnectionsList").SelectedItem = owner.Profiles.Single();
        Modal<ProfileDialog>(owner, commands.Get("connection.edit").Execute, editor =>
        {
            Check(IsUnchanged(editor), "saved lines shown again are not an unsaved change");
            editor.Close();
            Check(!editor.IsVisible, "closing an unedited profile with lines asks nothing");
        });

        // Opened directly, so Save & connect isn't followed by a session: nothing connects.
        ProfileDialog? connecting = null;
        var closings = 0;
        var linesBefore = "";
        Modal<ProfileDialog>(owner, () =>
        {
            connecting = new ProfileDialog(owner.Profiles.Single(), owner.Profiles.ToList()) { Owner = owner };
            connecting.Closing += (_, _) => closings++;
            connecting.ShowDialog();
        }, editor =>
        {
            var notes = Find<TextBox>(editor, "NotesBox");
            GoTo(editor, NotesIndex);
            notes.CaretIndex = notes.Text.Length;
            linesBefore = notes.Text;
            // Separate checks, so a failure says whether Notes lacked keyboard focus (and where focus was) or the form
            // didn't take Ctrl+Enter. Names are the form's own control names, never profile data.
            var focus = Keyboard.FocusedElement is FrameworkElement focused ? $"{focused.GetType().Name} '{focused.Name}'" : "none";
            Check(notes.IsKeyboardFocused,
                $"going to Notes focuses the box before Ctrl+Enter (focus: {focus}, form active: {editor.IsActive}, modifiers held: {Keyboard.Modifiers})");
            Check(editor.HandleEditorKey(Key.Enter, ModifierKeys.Control),
                "Ctrl+Enter in Notes is handled by the form before the box");
            Check(notes.Text == linesBefore, "Ctrl+Enter adds no line");
        });
        Check(connecting is { DialogResult: true, ConnectAfterSave: true } && closings == 1 &&
              connecting.Profile.Notes == "Rack 4\nCall ops first",
            $"Ctrl+Enter from Notes saves and connects exactly once with the lines (closed {closings} times)");
    }

    private static string[] MemberNames(string json) =>
        JsonDocument.Parse(json).RootElement[0].EnumerateObject().Select(member => member.Name).ToArray();

    /// <summary>The members 1.5.3 reads, leniently, from each profile.</summary>
    private sealed class Release153Profile
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public string Host { get; set; } = "";
        public int Port { get; set; } = 3389;
        public string Username { get; set; } = "";
        public string Group { get; set; } = "General";
        public string Notes { get; set; } = "";
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<string>? Tags { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public RdpLocalResources? LocalResources { get; set; }
    }

    private static void RequireGeneralFits(ProfileDialog editor, MonitorDescription monitor, string context)
    {
        var scroller = Find<ScrollViewer>(editor, "EditorScroller");
        var general = Find<FrameworkElement>(editor, "GeneralSection");
        var footer = Find<FrameworkElement>(editor, "EditorFooter");
        var root = (FrameworkElement)editor.Content;
        Check(Math.Abs(scroller.VerticalOffset) < Tolerance, $"the form opens at its top {context}");

        // Measured in device-independent units, so the budget is the same at every scale: title bar, title, General
        // (including the template picker) and the buttons must fit a 100% work area of 672 DIP.
        var generalBottom = general.TranslatePoint(new Point(0, general.ActualHeight), root).Y;
        var needed = (editor.ActualHeight - root.ActualHeight) + generalBottom + footer.ActualHeight;
        Check(needed <= SmallWorkAreaHeight,
            $"General, the title and the buttons need {needed:0} DIP, more than the {SmallWorkAreaHeight} DIP of a 720p display at 100%");

        // Where this monitor's work area is at least that tall, General is fully visible in the real window.
        var workArea = monitor.Dpi.ToLogical(monitor.WorkArea.Height);
        var inView = general.TranslatePoint(new Point(0, general.ActualHeight), scroller).Y;
        Check(workArea < SmallWorkAreaHeight || inView <= scroller.ViewportHeight + Tolerance,
            $"General is visible without scrolling {context}: it ends at {inView:0.#} of {scroller.ViewportHeight:0.#} DIP");
        Console.WriteLine($"S12 EDITOR dpi={monitor.Dpi.Value} general-budget={needed:0} work-area={workArea:0} viewport={scroller.ViewportHeight:0}");
    }

    // Arrow keys select a row (as SelectedIndex does here); Enter on the focused row goes to the section.
    private static void GoTo(ProfileDialog editor, int index)
    {
        var list = Find<ListBox>(editor, "SectionList");
        list.SelectedIndex = index;
        Idle(editor);
        var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(index);
        Check(row.Focus(), $"the {SectionNames[index]} row takes keyboard focus");
        Press(row, Key.Enter);
        Idle(editor);
    }

    private static AutomationHeadingLevel HeadingLevel(UIElement element) =>
        UIElementAutomationPeer.CreatePeerForElement(element).GetHeadingLevel();

    private static bool IsUnchanged(ProfileDialog editor) =>
        Equals(typeof(ProfileDialog).GetMethod("CurrentValues", NonPublicInstance)!.Invoke(editor, null),
            typeof(ProfileDialog).GetField("_initialValues", NonPublicInstance)!.GetValue(editor));

    private static void MoveUntil(Func<bool> target, FocusNavigationDirection direction, string context)
    {
        for (var attempt = 0; attempt < 18 && !target(); attempt++)
        {
            if (Keyboard.FocusedElement is not UIElement stop || !stop.MoveFocus(new TraversalRequest(direction))) break;
        }
        Check(target(), context);
    }

    private static void Press(FrameworkElement source, Key key)
    {
        var presentation = PresentationSource.FromVisual(source) ?? throw new InvalidOperationException("No presentation source.");
        var input = new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, presentation, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        source.RaiseEvent(input);
        if (!input.Handled)
        {
            input.RoutedEvent = Keyboard.KeyDownEvent;
            source.RaiseEvent(input);
        }
    }

    private static Button FindButton(DependencyObject root, string content)
    {
        var queue = new Queue<DependencyObject>([root]);
        while (queue.TryDequeue(out var node))
        {
            if (node is Button { Content: string text } button && text == content) return button;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) queue.Enqueue(VisualTreeHelper.GetChild(node, i));
        }
        throw new InvalidOperationException($"The {content} button was unavailable.");
    }

    private static void Modal<T>(Window owner, Action open, Action<T> drive) where T : Window
    {
        ExceptionDispatchInfo? failure = null;
        var found = false;
        var interaction = owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var window = owner.OwnedWindows.OfType<T>().SingleOrDefault(item => item.IsVisible);
            if (window is null) return;
            found = true;
            try { drive(window); }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
                if (window is ProfileDialog editor)
                {
                    var current = typeof(ProfileDialog).GetMethod("CurrentValues", NonPublicInstance)!.Invoke(editor, null);
                    typeof(ProfileDialog).GetField("_initialValues", NonPublicInstance)!.SetValue(editor, current);
                }
                window.Close();
            }
        });
        open();
        Idle(owner);
        interaction.Abort();
        failure?.Throw();
        Check(found, $"{typeof(T).Name} opened");
    }

    private static void Invoke(Button button)
    {
        ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
        button.Dispatcher.Invoke(DispatcherPriority.Background, () => { });
    }

    private static T Find<T>(FrameworkElement scope, string name) where T : class =>
        scope.FindName(name) as T ?? throw new InvalidOperationException($"Missing {name}.");

    private static void Idle(Window window) => window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);

    private static void Check(bool okay, string scenario)
    {
        if (!okay) throw new InvalidOperationException($"S12 editor check failed: {scenario}.");
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("rdcm-s12-");
        public ProfileStore Profiles => new(Path.Combine(_directory.FullName, "connections.json"));
        public MainWindow Owner { get; }

        public Fixture(MonitorDescription monitor)
        {
            Profiles.Save([new ConnectionProfile { Name = "Synthetic editor", Host = "editor.example.invalid", Group = "Synthetic" }]);
            var settings = new AppSettingsStore(Path.Combine(_directory.FullName, "settings.json"));
            settings.Save(new AppSettings { MainWindow = WindowPlacementSettings.CenteredOn(monitor, 900, 590), Appearance = "Light" });
            Owner = new MainWindow(Profiles, settings) { ShowActivated = false, ShowInTaskbar = false };
            Owner.Show();
            Idle(Owner);
            Check(Owner.Profiles.Count == 1, "the window loads the synthetic profile");
        }

        public void Dispose()
        {
            Owner.Close();
            _directory.Delete(recursive: true);
        }
    }
}
