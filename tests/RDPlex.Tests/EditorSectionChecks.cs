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
using Size = System.Windows.Size;

/// <summary>
/// S12 (C3), Phase 10: the connection editor's pages. Synthetic profiles and templates only; no Remote Desktop control or
/// host is involved, and nothing outside a temporary folder is read or written.
/// </summary>
internal static class EditorSectionChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const double Tolerance = 0.5;

    // The smallest common display, 1280 × 720 at 100%, less a 48-pixel taskbar: the whole editor has to fit it.
    private const double SmallWorkAreaHeight = 672;

    private static readonly (string Name, string Page, string First)[] Pages =
    [
        ("Connection", "ConnectionPage", "HostBox"), ("RD Gateway", "GatewayPage", "GatewayBox"), ("Display", "DisplayPage", "DisplayResolution"),
        ("Devices", "DevicesPage", "ClipboardPreference"), ("Advanced", "AdvancedPage", "WakeMacBox"), ("Notes", "NotesPage", "NotesBox")
    ];
    private static readonly int NotesIndex = Array.FindIndex(Pages, page => page.Name == "Notes");

    /// <summary>Six pages in one window size, none of which scrolls, with keyboard routes to each, on each monitor scale.</summary>
    public static void PagesAndKeyboard()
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
                    var list = Find<ListBox>(editor, "PageList");
                    var scroller = Find<ScrollViewer>(editor, "PageScroller");
                    Check((int)Math.Round(VisualTreeHelper.GetDpi(editor).PixelsPerInchX) == monitor.Dpi.Value,
                        $"the editor opens at its owner's DPI {context}");
                    Check(Find<Button>(editor, "TemplateButton").IsVisible, $"a new connection with templates offers them in the header {context}");
                    Check(HeadingLevel(Find<TextBlock>(editor, "HeadingText")) == AutomationHeadingLevel.Level1, "the editor title is a level 1 heading");
                    Check(list.Items.OfType<PageItem>().Select(row => row.Content as string).SequenceEqual(Pages.Select(page => page.Name)),
                        "the list shows Connection, RD Gateway, Display, Devices, Advanced and Notes, in that order");
                    Check(new ListBoxAutomationPeer(list).GetName() == "Connection editor pages", "the list of pages is named");
                    Check(Find<TextBox>(editor, "HostBox").IsKeyboardFocused && list.SelectedIndex == 0,
                        $"a new connection opens on Connection with focus in Computer {context}");

                    Check(editor.ActualHeight <= SmallWorkAreaHeight, $"the editor is {editor.ActualHeight:0} DIP tall, more than a 720p display at 100% has");
                    Check(editor.ResizeMode == ResizeMode.NoResize, "the editor has one size");
                    var size = new Size(editor.ActualWidth, editor.ActualHeight);
                    var fits = monitor.Dpi.ToLogical(monitor.WorkArea.Height) >= editor.Height;

                    // Shift+Tab from the first field reaches the list; Enter on a row goes to that page's first field.
                    MoveUntil(() => list.IsKeyboardFocusWithin, FocusNavigationDirection.Previous, $"Shift+Tab from Computer reaches the pages {context}");
                    for (var index = 0; index < Pages.Length; index++)
                    {
                        GoTo(editor, index);
                        var (name, page, first) = Pages[index];
                        Check(editor.IsVisible, $"Enter in the list goes to {name} and doesn't save");
                        Check(Find<UIElement>(editor, first).IsKeyboardFocusWithin && list.SelectedIndex == index,
                            $"Enter on {name} moves focus to {first} {context}");
                        Check(Pages.All(other => Find<FrameworkElement>(editor, other.Page).IsVisible == (other.Page == page)), $"only {name} is shown");
                        Check(!fits || scroller.ScrollableHeight < Tolerance, $"{name} doesn't scroll {context}: {scroller.ScrollableHeight:0.#} DIP too tall");
                        Check(new Size(editor.ActualWidth, editor.ActualHeight) == size, $"the window keeps its size on {name} {context}");
                    }

                    // Ctrl+Tab and Ctrl+Page Up change page from anywhere, and Alt+letter reaches a field on another page.
                    var pages = (PageNavigator)typeof(ProfileDialog).GetField("_pages", NonPublicInstance)!.GetValue(editor)!;
                    Check(pages.HandleKey(Key.Tab, ModifierKeys.Control) && list.SelectedIndex == 0 && Find<TextBox>(editor, "HostBox").IsKeyboardFocused,
                        "Ctrl+Tab after the last page returns to the first and its first field");
                    Check(pages.HandleKey(Key.PageUp, ModifierKeys.Control) && list.SelectedIndex == NotesIndex, "Ctrl+Page Up goes to the page before");
                    Check(pages.HandleKey(Key.F, ModifierKeys.Alt) && list.SelectedIndex == 2 && Find<CheckBox>(editor, "DisplayStartFullScreen").IsKeyboardFocused,
                        "Alt+F opens Display and moves to Start in full screen");
                    Check(!pages.HandleKey(Key.F, ModifierKeys.Alt), "an access key on the page shown is left to WPF");
                    list.SelectedIndex = 0;
                    Check(Find<CheckBox>(editor, "DisplayStartFullScreen").IsChecked == true && pages.HandleKey(Key.F, ModifierKeys.Alt) &&
                          Find<CheckBox>(editor, "DisplayStartFullScreen").IsChecked == false, "from another page an access key does what it does on its own page");
                    list.SelectedIndex = 1;
                    Check(!pages.HandleKey(Key.O, ModifierKeys.Alt) && list.SelectedIndex == 1, "a key for something the page hides does nothing");
                    ((PageItem)list.Items[1]).IsSelected = false;
                    Check(list.SelectedIndex == 1, "the list always has its page, also after Ctrl+click");

                    // A click on a setting's name lands on the text itself, which isn't a Visual.
                    list.SelectedIndex = 2;
                    Idle(editor);
                    var fullScreen = Find<CheckBox>(editor, "DisplayStartFullScreen");
                    var before = fullScreen.IsChecked;
                    DependencyObject part = fullScreen;
                    while (part is not SettingRow) part = VisualTreeHelper.GetParent(part);
                    part = (DependencyObject)((SettingRow)part).Template.FindName("Title", (SettingRow)part);
                    while (part is not TextBlock) part = VisualTreeHelper.GetChild(part, 0);
                    ((TextBlock)part).Inlines.FirstInline.RaiseEvent(
                        new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.MouseUpEvent });
                    Check(fullScreen.IsChecked != before && fullScreen.IsKeyboardFocused, "a click on a setting's name turns its switch");
                    fullScreen.IsChecked = before;
                    Check(IsUnchanged(editor), "looking at pages is not an unsaved change");
                    editor.Close();
                    Check(!editor.IsVisible, "closing after only looking at pages asks nothing");
                });
        }
    }

    /// <summary>Validation opens the page with the problem and marks every page that has one; unsaved changes still ask.</summary>
    public static void ValidationAndUnsavedChanges()
    {
        var monitor = MonitorLayout.GetMonitors().OrderByDescending(monitor => monitor.IsPrimary).First();
        using var fixture = new Fixture(monitor);
        var owner = fixture.Owner;
        Find<ListBox>(owner, "ConnectionsList").SelectedItem = owner.Profiles.Single();
        var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(owner)!;
        Modal<ProfileDialog>(owner, commands.Get("connection.edit").Execute, editor =>
        {
            var list = Find<ListBox>(editor, "PageList");
            var name = Find<TextBox>(editor, "NameBox");
            var username = Find<TextBox>(editor, "UsernameBox");
            var gateway = Find<TextBox>(editor, "GatewayBox");
            var save = Find<Button>(editor, "SaveProfileButton");
            Check(name.IsKeyboardFocused, "editing starts on Name");
            GoTo(editor, NotesIndex);

            name.Text = "";
            Invoke(save);
            Check(editor.IsVisible && Find<TextBlock>(editor, "NameError").Text == "Enter a connection name." &&
                  name.IsKeyboardFocused && list.SelectedIndex == 0,
                "an empty name is reported on Name, and its page opens with focus there");

            // Two pages with a problem: both are marked, in the list and for a screen reader, and the first one opens.
            name.Text = "Synthetic edited";
            username.Text = "synthetic\nline";
            gateway.Text = "not a gateway";
            GoTo(editor, NotesIndex);
            Invoke(save);
            Check(editor.IsVisible && Find<TextBlock>(editor, "UsernameError").Text == "Username cannot contain line breaks." &&
                  username.IsKeyboardFocused && list.SelectedIndex == 0,
                "the first page with a problem opens, with focus on the field");
            Check(list.Items.OfType<PageItem>().Where(item => item.HasProblem).Select(item => (string)item.Content).SequenceEqual(["Connection", "RD Gateway"]) &&
                  AutomationProperties.GetName((PageItem)list.Items[1]) == "RD Gateway, needs attention" &&
                  Find<TextBlock>(editor, "GatewayError").Text.Length > 0,
                "every page with a problem is marked, and says so to a screen reader");
            username.Text = "";
            Invoke(save);
            Check(editor.IsVisible && gateway.IsKeyboardFocused && list.SelectedIndex == 1, "saving again opens the next page with a problem");
            gateway.Text = "";

            // A tag that can't be added is one of the problems: it doesn't hide the others, and its page is marked.
            var tags = Find<TagField>(editor, "TagsField");
            tags.Input.Text = new string('x', 200);
            gateway.Text = "not a gateway";
            GoTo(editor, NotesIndex);
            Invoke(save);
            Check(editor.IsVisible && tags.Input.IsKeyboardFocusWithin && tags.Error == ProfileTags.Limits && Find<TextBlock>(editor, "GatewayError").Text.Length > 0 &&
                  list.Items.OfType<PageItem>().Where(item => item.HasProblem).Select(item => (string)item.Content).SequenceEqual(["Connection", "RD Gateway"]),
                "a tag that can't be used is reported with the other problems");
            tags.Input.Text = "";
            gateway.Text = "";
            Check(list.Items.OfType<PageItem>().All(item => !item.HasProblem), "correcting the fields clears every mark");

            Modal<ChoiceDialog>(editor, () => Invoke(FindButton(editor, "Cancel")), confirm => Invoke(FindButton(confirm, "Keep editing")));
            Check(editor.IsVisible, "Cancel with unsaved changes still asks, and Keep editing keeps the form");
            Invoke(save);
        });
        Check(fixture.Profiles.Load().Single() is { Name: "Synthetic edited", Username: "", Gateway: null },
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

    // Arrow keys select a row (as SelectedIndex does here); Enter on the focused row goes to the page.
    private static void GoTo(ProfileDialog editor, int index)
    {
        var list = Find<ListBox>(editor, "PageList");
        list.SelectedIndex = index;
        Idle(editor);
        var row = (PageItem)list.Items[index];
        Check(row.Focus(), $"the {Pages[index].Name} row takes keyboard focus");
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
