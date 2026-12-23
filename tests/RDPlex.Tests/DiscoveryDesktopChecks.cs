using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;
using Color = System.Windows.Media.Color;

internal static class DiscoveryDesktopChecks
{
    public static void Desktop()
    {
        var monitors = MonitorLayout.GetMonitors().Where(monitor => monitor.Dpi.Value is 96 or 168)
            .DistinctBy(monitor => monitor.Dpi).ToArray();
        if (monitors.Length == 0) monitors = MonitorLayout.GetMonitors().Take(1).ToArray();
        foreach (var monitor in monitors)
        {
            using var fixture = new Fixture();
            var profile = new ConnectionProfile { Name = "Database", Host = "db.example.com", Group = " Lab ", Notes = " Keep spaces ", Tags = ["SQL"] };
            fixture.Profiles.Save([profile, new ConnectionProfile { Name = "Web", Host = "web.example.com", Group = "Lab" }]);
            fixture.Settings.Save(new AppSettings { SidebarWidth = 240, MainWindow = WindowPlacementSettings.CenteredOn(monitor, 970, 580) });
            var window = fixture.Open();
            try
            {
                var contrast = typeof(ThemeManager).GetMethod("HighContrastPalette", BindingFlags.Static | BindingFlags.NonPublic)!
                    .Invoke(null, null) as IReadOnlyDictionary<string, Color> ?? throw new InvalidOperationException("High Contrast palette unavailable.");
                foreach (var (name, colour) in contrast)
                    Application.Current.Resources[name] = new SolidColorBrush(colour);

                Check((int)Math.Round(VisualTreeHelper.GetDpi(window).PixelsPerInchX) == monitor.Dpi.Value, "monitor DPI");
                var search = Find<TextBox>(window, "SearchBox");
                var list = Find<ListBox>(window, "ConnectionsList");
                var filters = Find<Button>(window, "ConnectionFiltersButton");
                var views = Find<Button>(window, "SavedViewsButton");
                Check(new ButtonAutomationPeer(filters).GetName() == "Add connection search filters", "filter accessible name");
                Check(filters.FocusVisualStyle is not null && views.FocusVisualStyle is not null, "visible focus styles");
                var commands = Commands(window);

                Modal<SearchFiltersDialog>(window, () => Invoke(filters), dialog =>
                {
                    var group = Find<ComboBox>(dialog, "FilterGroupBox");
                    var tag = Find<ComboBox>(dialog, "FilterTagBox");
                    Check(new ComboBoxAutomationPeer(tag).GetName() == "Tag filter" && tag.Items.Count == 1, "filter suggestions and name");
                    group.SelectedItem = " Lab ";
                    tag.Text = "SQL";
                    Invoke(Find<Button>(dialog, "ApplyFiltersButton"));
                });
                Check(search.Text == "group:\" Lab \" tag:\"SQL\"" && list.Items.Count == 1, "combined filter for a legacy group");

                Modal<SavedViewsDialog>(window, () => Invoke(views), dialog =>
                {
                    Modal<SavedViewEditorDialog>(dialog, () => Invoke(Find<Button>(dialog, "SaveCurrentButton")), editor =>
                    {
                        Check(Find<TextBox>(editor, "ViewSearchBox").Text == search.Text, "save current preview");
                        Check(Find<TextBlock>(editor, "ViewSortText").Text == "Order: by name, or by group in the list beside a session.", "sort preview");
                        Find<TextBox>(editor, "ViewNameBox").Text = "Database view";
                        Invoke(Find<Button>(editor, "SaveViewButton"));
                    });
                    Check(dialog.Views.Count == 1, "view saved");
                    dialog.UpdateLayout();
                    var row = (ContentPresenter)Find<ItemsControl>(dialog, "ViewRows").ItemContainerGenerator.ContainerFromIndex(0);
                    var shown = (TextBox)row.ContentTemplate.FindName("ValueText", row);
                    shown.SelectAll();
                    Check(shown.IsReadOnly && shown.SelectedText == search.Text, "the view's search can be selected and copied");
                    Press(Find<ListBox>(dialog, "SavedViewsList"), Key.Enter);
                });
                Check(Find<TextBlock>(window, "CurrentSavedViewText").Text == "View: Database view", "active view");
                Check(window.Tabs.Count == 0 && list.Items.Count == 1, "projection has no session side effects");
                var palette = BuildPalette(window);
                Check(CommandPaletteSearch.Filter("Database view", palette).Any(item => item.Kind == PaletteItemKind.SavedView),
                    "palette saved view");
                Check(CommandPaletteSearch.Filter("tag:SQL", palette).Single().Kind == PaletteItemKind.Connection, "palette tagged connection");
                Check(CommandPaletteSearch.Filter("", palette).All(item => item.Kind != PaletteItemKind.SavedView), "suggestion order");
                commands.Get("view.search").Execute();
                Check(search.SelectionLength == search.Text.Length, "Ctrl+F search command");
                Press(search, Key.Escape);
                Check(search.Text.Length == 0 && list.Items.Count == 2, "Escape leaves saved view");

                list.SelectedItem = window.Profiles.Single(item => item.Id == profile.Id);
                Modal<ProfileDialog>(window, commands.Get("connection.duplicate").Execute, dialog =>
                {
                    var tags = Find<TagField>(dialog, "TagsField");
                    Idle(dialog);
                    Check(tags.Tags.SequenceEqual(["SQL"]), "duplicate inherits tags");
                    Check(UIElementAutomationPeer.CreatePeerForElement(tags.Input).GetName() == "Tags" && tags.Input.Items.Count == 1, "tag editor automation");
                    var input = (TextBox)tags.Input.Template.FindName("PART_EditableTextBox", tags.Input);
                    Check(new TextBoxAutomationPeer(input).GetName() == "Tags", "editable tag field announces its label");
                    tags.Input.Text = "Production";
                    Check(tags.HandleInputKey(Key.Enter, ModifierKeys.None) && tags.Tags.SequenceEqual(["Production", "SQL"]), "add typed tag");
                    var chip = tags.Chips.Last();
                    chip.Focus();
                    Press(chip, Key.Delete);
                    Check(tags.Tags.SequenceEqual(["Production"]), "keyboard remove");
                    Invoke(Find<Button>(dialog, "SaveProfileButton"));
                });
                Check(fixture.Profiles.Load().Count == 3, "duplicate saved");
                Check(window.Profiles.Single(item => item.Id == profile.Id).Tags!.SequenceEqual(["SQL"]), "original tags preserved");

                list.SelectedItem = window.Profiles.Single(item => item.Id == profile.Id);
                Modal<ProfileDialog>(window, commands.Get("connection.edit").Execute, dialog =>
                {
                    var tags = Find<TagField>(dialog, "TagsField");
                    Idle(dialog);
                    // A suggestion chosen but not added with Enter is still added when the form is saved.
                    tags.Input.SelectedItem = "Production";
                    Invoke(Find<Button>(dialog, "SaveProfileButton"));
                });
                var edited = fixture.Profiles.Load().Single(item => item.Id == profile.Id);
                Check(edited.Group == " Lab " && edited.Notes == " Keep spaces " && edited.Tags?.Contains("Production") == true,
                    "tag-only edit preserves the rest of a legacy profile");

                Modal<TagManagerDialog>(window, commands.Get("view.tags").Execute, dialog =>
                {
                    Find<TextBox>(dialog, "RenameTagBox").Text = "Production west";
                    Invoke(Find<Button>(dialog, "RenameTagButton"));
                    Check(window.Profiles.Any(item => item.Tags?.Contains("Production west") == true), "rename applies metadata");
                    Modal<ChoiceDialog>(dialog, () => Invoke(Find<Button>(dialog, "DeleteTagButton")), confirm =>
                        Invoke(FindButton(confirm, "Delete tag")));
                    Check(window.Profiles.Count == 3 && window.Profiles.All(item => item.Tags?.Contains("Production west") != true),
                        "delete removes only tag");
                    dialog.Close();
                });
                Check(window.Tabs.Count == 0 && fixture.Profiles.GetRecoveryPoints().Count == 2, "tag recovery points");
                Console.WriteLine($"DISCOVERY UI dpi={monitor.Dpi.Value} high-contrast-resources=True keyboard=True automation-peers=True");
            }
            finally { window.Close(); }

            var restarted = fixture.Open();
            try
            {
                Check(fixture.Views.Load().Single().Name == "Database view" && restarted.Profiles.Count == 3, "restart reads saved data");
                var saved = CommandPaletteSearch.Filter("Database view", BuildPalette(restarted)).Single(item => item.Kind == PaletteItemKind.SavedView);
                Check(!Commands(restarted).Get("view.sidebar").CanExecute(), "Home always shows its list");
                saved.Execute();
                Check(Find<Border>(restarted, "ProfileSidebar").Visibility == Visibility.Visible, "a view opens in Home's list");
                Check(Find<ListBox>(restarted, "ConnectionsList").Items.Count == 1 && restarted.Tabs.Count == 0, "restart activation");
                restarted.Profiles.Remove(restarted.Profiles.Single(item => item.Id == profile.Id));
                Check(Find<ListBox>(restarted, "ConnectionsList").Items.Count == 0 && restarted.Tabs.Count == 0, "view follows removed profiles");
                Modal<SavedViewsDialog>(restarted, Commands(restarted).Get("view.saved").Execute, dialog =>
                {
                    Modal<SavedViewEditorDialog>(dialog, () => Invoke(Find<Button>(dialog, "EditViewButton")), editor =>
                    {
                        Find<TextBox>(editor, "ViewNameBox").Text = "Renamed view";
                        Invoke(Find<Button>(editor, "SaveViewButton"));
                    });
                    Modal<SavedViewEditorDialog>(dialog, () => Invoke(Find<Button>(dialog, "DuplicateViewButton")), editor =>
                        Invoke(Find<Button>(editor, "SaveViewButton")));
                    Check(dialog.Views.Count == 2 && dialog.Views.Any(view => view.Name == "Renamed view (copy)"), "view duplicate");
                    Modal<ChoiceDialog>(dialog, () => Invoke(Find<Button>(dialog, "DeleteViewButton")), confirm =>
                        Invoke(FindButton(confirm, "Delete view")));
                    Check(dialog.Views.Single().Name == "Renamed view" && restarted.Profiles.Count == 2, "view deletion leaves profiles alone");
                    dialog.Close();
                });
            }
            finally { restarted.Close(); }
        }
    }

    public static void TagAccessibility()
    {
        var monitors = MonitorLayout.GetMonitors().Where(monitor => monitor.Dpi.Value is 96 or 168)
            .DistinctBy(monitor => monitor.Dpi).ToArray();
        if (monitors.Length == 0) monitors = MonitorLayout.GetMonitors().Take(1).ToArray();
        foreach (var monitor in monitors)
        {
            using var fixture = new Fixture();
            var profile = new ConnectionProfile { Name = "Synthetic tags", Host = "tag.example.com", Tags = ["Production", "SQL"] };
            fixture.Profiles.Save([profile]);
            fixture.Settings.Save(new AppSettings { MainWindow = WindowPlacementSettings.CenteredOn(monitor, 970, 580) });
            var owner = fixture.Open();
            try
            {
                var contrast = (IReadOnlyDictionary<string, Color>)typeof(ThemeManager)
                    .GetMethod("HighContrastPalette", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null)!;
                foreach (var (key, colour) in contrast) Application.Current.Resources[key] = new SolidColorBrush(colour);
                Find<ListBox>(owner, "ConnectionsList").SelectedItem = owner.Profiles[0];
                Modal<ProfileDialog>(owner, Commands(owner).Get("connection.edit").Execute, editor =>
                {
                    var tags = Find<TagField>(editor, "TagsField");
                    var input = (TextBox)tags.Input.Template.FindName("PART_EditableTextBox", tags.Input);
                    TabUntil(() => input.IsKeyboardFocused, FocusNavigationDirection.Next, "reach the tag field by Tab");
                    var editPeer = new TextBoxAutomationPeer(input);
                    Check(System.Windows.Automation.AutomationProperties.GetName(input) == "Tags" && editPeer.GetName() == "Tags" &&
                        editPeer.GetAutomationControlType() == AutomationControlType.Edit && editPeer.IsControlElement() && editPeer.IsContentElement(),
                        "field name and edit semantics in both UIA views");
                    Check(editPeer.GetPattern(PatternInterface.Value) is IValueProvider, "field has an editable Value pattern");
                    var value = (IValueProvider)editPeer.GetPattern(PatternInterface.Value);
                    value.SetValue("Lab");
                    Check(value.Value == "Lab" && editPeer.GetName() == "Tags" && !editPeer.IsOffscreen(), "typed value remains distinct from the visible name");
                    value.SetValue("");
                    Check(tags.Chips.All(chip => !chip.IsTabStop) && input.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)) && !tags.IsKeyboardFocusWithin,
                        "the tags are one Tab stop: the next Tab leaves the field");
                    input.Focus();

                    // Left goes from the empty text to the tags; each says what pressing it does.
                    Check(tags.HandleInputKey(Key.Left, ModifierKeys.None), "Left in the empty field goes to the tags");
                    var chip = Keyboard.FocusedElement as Button;
                    var chipPeer = new ButtonAutomationPeer(chip!);
                    Check(ReferenceEquals(chip, tags.Chips.Last()) && chipPeer.GetName() == "Remove tag SQL" && chipPeer.GetPattern(PatternInterface.Invoke) is IInvokeProvider &&
                        !chipPeer.IsOffscreen() && chip!.FocusVisualStyle is not null, "the last tag has focus, a visible focus ring, and names its removal");
                    Press(chip!, Key.Left);
                    Check((Keyboard.FocusedElement as Button)?.Content as string == "Production", "Left moves to the tag before");
                    Press((FrameworkElement)Keyboard.FocusedElement, Key.Right);
                    Press((FrameworkElement)Keyboard.FocusedElement, Key.Right);
                    Check(input.IsKeyboardFocusWithin || tags.Input.IsKeyboardFocusWithin, "Right after the last tag returns to the text");
                    Check(tags.HandleInputKey(Key.Left, ModifierKeys.None), "back to the tags");
                    Invoke((Button)Keyboard.FocusedElement);
                    Check(tags.Tags.SequenceEqual(["Production"]) && tags.IsKeyboardFocusWithin, "pressing a tag removes it and keeps focus in the field");
                    tags.Input.Focus();
                    Check(tags.HandleInputKey(Key.Back, ModifierKeys.None) && tags.Tags.Count == 0 && tags.Input.IsKeyboardFocusWithin,
                        "Backspace removes the last tag and keeps focus in the text");
                    tags.Input.Text = new string('x', 200);
                    Check(tags.HandleInputKey(Key.Enter, ModifierKeys.None) && tags.Error == ProfileTags.Limits && tags.Input.IsKeyboardFocusWithin,
                        "a tag that can't be used says why and keeps focus");
                    tags.Input.Text = "";

                    Modal<ChoiceDialog>(editor, () => Invoke(FindButton(editor, "Cancel")), confirm =>
                        Invoke(FindButton(confirm, "Keep editing")));
                    Check(editor.IsVisible && tags.Tags.Count == 0, "cancel preserves the current unsaved edit when the user keeps editing");
                    Modal<ChoiceDialog>(editor, editor.Close, confirm => Invoke(FindButton(confirm, "Discard changes")));
                });
                Check(fixture.Profiles.Load().Single().Tags!.SequenceEqual(["Production", "SQL"]),
                    "discard leaves both saved tags intact");
            }
            finally { owner.Close(); }
        }
    }

    private static void TabUntil(Func<bool> target, FocusNavigationDirection direction, string context)
    {
        for (var attempt = 0; attempt < 18 && !target(); attempt++)
        {
            if (Keyboard.FocusedElement is not UIElement stop || !stop.MoveFocus(new TraversalRequest(direction))) break;
        }
        Check(target(), context);
    }

    public static void Scale(bool largeOnly = false)
    {
        foreach (var (count, tagsPerProfile, views, unique) in new[]
        {
            (0, 0, 0, 500), (100, 0, 0, 500), (1000, 0, 0, 500), (1000, 3, 20, 500),
            (5000, 3, 100, 500), (5000, 10, 100, 500), (10000, 10, 100, 500), (25000, 10, 500, 500),
            (5000, 3, 20, 15000)
        })
        {
            if (largeOnly && count < 5000) continue;
            using var fixture = new Fixture();
            var tags = Enumerable.Range(0, unique).Select(index => $"Tag {index:D3}").ToArray();
            var profiles = Enumerable.Range(0, count).Select(index => new ConnectionProfile
            {
                Name = $"Worker {index:D5}", Host = $"worker-{index}.example.com", Group = $"Group {index % 32:D2}",
                Tags = Enumerable.Range(0, tagsPerProfile)
                    .Select(offset => tags[(unique == 500 ? index + 47 * offset : index * tagsPerProfile + offset) % tags.Length]).ToArray()
            }).ToArray();
            fixture.Profiles.Save(profiles);
            var definitions = Enumerable.Range(0, views).Select(index =>
                new SavedView(Guid.NewGuid(), $"Inventory view {index:D3}", $"tag:\"{tags[index]}\"", ConnectionListMode.All)).ToArray();
            fixture.Views.Save(definitions);
            var bytes = GC.GetAllocatedBytesForCurrentThread();
            var clock = Stopwatch.StartNew();
            var window = fixture.Open();
            try
            {
                var startupMs = clock.Elapsed.TotalMilliseconds;
                var startupAllocated = (GC.GetAllocatedBytesForCurrentThread() - bytes) / (1024d * 1024);
                var list = Find<ListBox>(window, "ConnectionsList");
                var search = Find<TextBox>(window, "SearchBox");
                var realized = CountRows(list);
                Check(list.Items.Count == count, "all profiles loaded");
                Check(count < 100 || realized < count, "virtualized list");
                if (count > 0)
                {
                    var last = list.Items[^1];
                    list.ScrollIntoView(last);
                    Idle(window);
                    Check(list.ItemContainerGenerator.ContainerFromItem(last) is ListBoxItem, "virtualized last row");
                    list.ScrollIntoView(list.Items[0]);
                    Idle(window);
                }
                var searchMs = Median(() =>
                {
                    search.Text = "\"Worker 000\"";
                    Check(list.Items.Count == Math.Min(100, count), "search count");
                }, () => { search.Clear(); Idle(window); });
                var searchLayoutMs = Median(() =>
                {
                    search.Text = "\"Worker 000\"";
                    window.UpdateLayout();
                }, () => { search.Clear(); Idle(window); });
                var expectedTagCount = profiles.Count(profile => profile.Tags?.Contains("Tag 007") == true);
                var tagMs = Median(() =>
                {
                    search.Text = "tag:\"Tag 007\"";
                    Check(list.Items.Count == expectedTagCount, "filter count");
                }, () => { search.Clear(); Idle(window); });

                var viewMethod = typeof(MainWindow).GetMethod("OpenSavedView", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var viewMs = views == 0 ? 0 : Median(() =>
                {
                    viewMethod.Invoke(window, [definitions[0]]);
                }, () => { search.Clear(); Idle(window); });

                clock.Restart();
                var candidates = BuildPalette(window);
                var palette = new CommandPalette(candidates, count) { Owner = window, ShowActivated = false };
                palette.PlaceOver((FrameworkElement)window.Content);
                palette.Show();
                Idle(window);
                var paletteMs = clock.Elapsed.TotalMilliseconds;
                palette.Close();
                var paletteSearchMs = Median(() => CommandPaletteSearch.Filter("worker 000", candidates));
                Check(CommandPaletteSearch.Filter("tag:\"Tag 007\"", candidates).All(item => item.Kind == PaletteItemKind.Connection),
                    "palette qualifier restricts candidates");
                double editorMs = 0;
                double suggestMs = 0;
                double selectTagMs = 0;
                clock.Restart();
                Modal<ProfileDialog>(window, Commands(window).Get("connection.new").Execute, editor =>
                {
                    editorMs = clock.Elapsed.TotalMilliseconds;
                    Idle(editor);
                    var tagBox = Find<TagField>(editor, "TagsField").Input;
                    Check(tagBox.Items.Count == (tagsPerProfile == 0 ? 0 : unique), "tag catalogue");
                    clock.Restart();
                    tagBox.Text = "Tag 00";
                    if (tagBox.Items.Count > 0) tagBox.IsDropDownOpen = true;
                    Idle(editor);
                    suggestMs = clock.Elapsed.TotalMilliseconds;
                    if (tagBox.Items.Count > 0)
                    {
                        var popup = (System.Windows.Controls.Primitives.Popup)tagBox.Template.FindName("PART_Popup", tagBox);
                        var containers = CountItems<ComboBoxItem>(popup.Child);
                        Check(containers > 0 && containers < 100, "virtualized tag suggestions");
                        var first = FindItem<ComboBoxItem>(popup.Child);
                        Check(first is not null && UIElementAutomationPeer.CreatePeerForElement(first)?.GetName() is { Length: > 0 },
                            "a realized suggestion retains its accessible name");
                        clock.Restart();
                        tagBox.SelectedIndex = tagBox.Items.Count - 1;
                        editor.UpdateLayout();
                        selectTagMs = clock.Elapsed.TotalMilliseconds;
                    }
                    tagBox.IsDropDownOpen = false;
                    tagBox.SelectedItem = null;
                    tagBox.Text = "";
                    editor.DialogResult = false;
                });
                var fileMiB = new FileInfo(fixture.Profiles.FilePath).Length / (1024d * 1024);
                if (count == 25000)
                {
                    var export = fixture.Profiles.FilePath + ".export";
                    ProfileStore.Export(export, profiles);
                    var roundTrip = ProfileStore.ReadImport(export);
                    Check(roundTrip.Count == count && roundTrip[^1].Tags!.SequenceEqual(profiles[^1].Tags!), "stress inventory export/import");
                }
                Console.WriteLine(FormattableString.Invariant(
                    $"DISCOVERY SCALE n={count} tags/profile={tagsPerProfile} unique={unique} views={views} rows={realized} startup={startupMs:F1} search={searchMs:F1} search-layout={searchLayoutMs:F1} tag={tagMs:F1} view={viewMs:F1} palette-open={paletteMs:F1} palette-search={paletteSearchMs:F1} editor={editorMs:F1} suggestions={suggestMs:F1} tag-select={selectTagMs:F1} startup-MiB={startupAllocated:F1} file-MiB={fileMiB:F1}"));
            }
            finally { window.Close(); }
        }
    }

    private static void VisitAutomationTree(AutomationPeer peer)
    {
        foreach (var child in peer.GetChildren() ?? []) VisitAutomationTree(child);
    }

    private static double Median(Action action, Action? reset = null)
    {
        var times = new double[5];
        for (var i = 0; i < times.Length; i++)
        {
            reset?.Invoke();
            var clock = Stopwatch.StartNew();
            action();
            times[i] = clock.Elapsed.TotalMilliseconds;
        }
        Array.Sort(times);
        return times[times.Length / 2];
    }

    private static int CountRows(DependencyObject root) => CountItems<ListBoxItem>(root);

    private static int CountItems<T>(DependencyObject root)
    {
        var count = root is T ? 1 : 0;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            count += CountItems<T>(VisualTreeHelper.GetChild(root, i));
        return count;
    }

    private static T? FindItem<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T result) return result;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            if (FindItem<T>(VisualTreeHelper.GetChild(root, index)) is { } child) return child;
        }
        return null;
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
                    var type = typeof(ProfileDialog);
                    var current = type.GetMethod("CurrentValues", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(editor, null);
                    type.GetField("_initialValues", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(editor, current);
                }
                window.Close();
            }
        });
        open();
        // Button automation schedules Click at Input, so process that dispatch before checking the modal result.
        Idle(owner);
        interaction.Abort();
        failure?.Throw();
        Check(found, $"opened {typeof(T).Name}");
    }

    private static Button FindButton(DependencyObject root, string content)
    {
        var queue = new Queue<DependencyObject>([root]);
        while (queue.TryDequeue(out var node))
        {
            if (node is Button { Content: string text } button && text == content) return button;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) queue.Enqueue(VisualTreeHelper.GetChild(node, i));
        }
        throw new InvalidOperationException("Expected confirmation button was unavailable.");
    }

    private static void Press(FrameworkElement source, Key key)
    {
        var presentation = PresentationSource.FromVisual(source) ?? throw new InvalidOperationException("No presentation source.");
        source.RaiseEvent(new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, presentation, 0, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    }

    private static void Invoke(Button button)
    {
        ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
        button.Dispatcher.Invoke(DispatcherPriority.Background, () => { });
    }
    private static T Find<T>(FrameworkElement root, string name) where T : FrameworkElement => (T)root.FindName(name);
    private static void Idle(Window window) => window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);
    private static CommandRegistry Commands(MainWindow window) => (CommandRegistry)typeof(MainWindow)
        .GetField("_commands", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
    private static IReadOnlyList<PaletteItem> BuildPalette(MainWindow window) => (IReadOnlyList<PaletteItem>)typeof(MainWindow)
        .GetMethod("BuildPaletteItems", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!;

    private static void Check(bool expected, string context)
    {
        if (!expected) throw new InvalidOperationException($"Discovery desktop check failed: {context}.");
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("rdcm-discovery-desktop-");
        public ProfileStore Profiles => new(Path.Combine(_folder.FullName, "connections.json"));
        public AppSettingsStore Settings => new(Path.Combine(_folder.FullName, "settings.json"));
        public SavedViewStore Views => new(Path.Combine(_folder.FullName, "savedviews.json"));

        public MainWindow Open()
        {
            var window = new MainWindow(Profiles, Settings) { ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            Idle(window);
            return window;
        }

        public void Dispose() => _folder.Delete(recursive: true);
    }
}
