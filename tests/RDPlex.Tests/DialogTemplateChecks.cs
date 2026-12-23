using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;
using Point = System.Windows.Point;

/// <summary>
/// S13 (C9, C5): every dialog follows one template, and Settings (Ctrl+,) holds appearance and list density.
/// Synthetic data in temporary folders only; no Remote Desktop control or host is involved.
/// </summary>
internal static class DialogTemplateChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const double Tolerance = 0.51;
    private const double DialogMargin = 24;

    // Copy rule 2: buttons name their outcome, so a footer never says only OK, Yes or No.
    private static readonly string[] VagueLabels = ["OK", "Yes", "No"];

    // Windows that aren't dialogs: the main window, the Go to… palette and a session's own window.
    private static readonly Type[] NotDialogs = [typeof(MainWindow), typeof(CommandPalette), typeof(SessionWindow)];

    public static void Template()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-s13-");
        try
        {
            var covered = new HashSet<Type>();
            foreach (var monitor in MonitorLayout.GetMonitors().DistinctBy(monitor => monitor.Dpi))
            {
                foreach (var (name, create) in Dialogs(folder.FullName))
                {
                    HcProgress.Mark($"template {name}: create");
                    var window = create();
                    covered.Add(window.GetType());
                    RequireTemplate(window, name, monitor);
                }
            }
            var dialogs = typeof(MainWindow).Assembly.GetTypes()
                .Where(type => type.IsSubclassOf(typeof(Window)) && !type.IsAbstract && !NotDialogs.Contains(type))
                .ToArray();
            var missing = dialogs.Where(type => !covered.Contains(type)).Select(type => type.Name).ToArray();
            Check(missing.Length == 0, $"every dialog type is checked against the template; missing: {string.Join(", ", missing)}");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    public static void ShortcutPaging()
    {
        var commands = Enumerable.Range(1, 40).Select(index => new AppCommand
        {
            Id = $"shortcut.{index}", Title = $"Shortcut {index}", Category = "Help", Shortcut = new(Key.F1)
        });
        var dialog = new ShortcutReferenceDialog(commands) { ShowInTaskbar = false };
        try
        {
            dialog.Show();
            Idle(dialog);
            var scroll = Logical(dialog).OfType<ScrollViewer>().Single();
            Check(scroll.ScrollableHeight > 0 && scroll.VerticalOffset == 0, "the reference starts at the top and overflows");
            Check(FocusManager.GetFocusedElement(dialog) == scroll, "F1 starts on the shortcut list");
            Check(new ScrollViewerAutomationPeer(scroll).GetName() == "Keyboard shortcut list", "the scrolling area has a name");
            Check(SendKey(scroll, Key.PageDown), "the focused list handles Page Down");
            Idle(dialog);
            Check(scroll.VerticalOffset > 0, "Page Down reveals more shortcuts");
            Check(SendKey(scroll, Key.PageUp), "the focused list handles Page Up");
            Idle(dialog);
            Check(scroll.VerticalOffset == 0, "Page Up returns to the top");
            var close = Logical(dialog).OfType<Button>().Single();
            Check(scroll.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)) &&
                  FocusManager.GetFocusedElement(dialog) == close && close.IsCancel && close.IsDefault,
                "Tab reaches Close, which still handles Esc and Enter");
        }
        finally
        {
            dialog.Close();
        }
    }

    public static void Settings()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-s13-settings-");
        var settingsPath = Path.Combine(folder.FullName, "settings.json");
        MainWindow? owner = null;
        try
        {
            var store = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
            store.Save([new ConnectionProfile { Name = "Synthetic settings", Host = "synthetic-settings.example.invalid", Group = "Synthetic" }]);
            new AppSettingsStore(settingsPath).Save(new AppSettings { Appearance = "Light" });
            owner = new MainWindow(store, new AppSettingsStore(settingsPath)) { ShowActivated = false, ShowInTaskbar = false };
            owner.Show();
            Idle(owner);
            Check(owner.Profiles.Count == 1 && !owner.IsCompactList, "the synthetic window loads one profile with the standard list");

            var registry = Registry(owner);
            var command = registry.Get("view.settings");
            Check(command.Title == "Settings…" && command.ShowInPalette && command.DisplayShortcut == "Ctrl+,",
                $"Settings is a registry command shown in Go to… with Ctrl+,: '{command.Title}' {command.DisplayShortcut}");
            Check(registry.FindByShortcut(Key.OemComma, ModifierKeys.Control, inTextInput: false)?.Id == "view.settings" &&
                  registry.FindByShortcut(Key.OemComma, ModifierKeys.Control, inTextInput: true)?.Id == "view.settings",
                "Ctrl+, opens Settings, including from the connection search box");
            var palette = ((IReadOnlyList<PaletteItem>)Invoke(owner, "BuildPaletteItems")!)
                .Where(item => item.Kind == PaletteItemKind.Command).Select(item => item.Title).ToHashSet();
            Check(palette.Contains("Settings…") && palette.Contains("Appearance: Dark") &&
                  palette.Contains("Turn compact connection list on or off"),
                "Go to… lists Settings… and keeps the appearance and density commands");
            Check(registry.Get("help.shortcuts").Shortcut?.ToString() == "F1", "F1 keeps Keyboard shortcuts");

            // C5: Appearance and density leave the command bar; the Settings button opens the dialog.
            var button = Find<Button>(owner, "SettingsButton");
            Check(button.ContextMenu is null && owner.FindName("SettingsMenu") is null &&
                  owner.FindName("AppearanceLightMenuItem") is null && owner.FindName("CompactListMenuItem") is null,
                "the command bar no longer holds Appearance or list density");
            foreach (var menu in new[] { "MoreButton" })
            {
                Check(Find<Button>(owner, menu).ContextMenu!.Items.OfType<MenuItem>()
                        .All(item => item.Tag is not string id || !id.StartsWith("view.appearance.", StringComparison.Ordinal) && id != "view.compact"),
                    $"{menu} holds no appearance or density item");
            }
            var peer = new ButtonAutomationPeer(button);
            Check(peer.GetName() == "Settings" && AutomationProperties.GetAcceleratorKey(button) == "Ctrl+," &&
                  !peer.GetHelpText().Contains("menu", StringComparison.OrdinalIgnoreCase) && (button.ToolTip as string)?.Contains("Ctrl+,") == true,
                "the Settings button keeps its name, shows Ctrl+, and no longer says it opens a menu");

            Modal(owner, () => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button)), dialog =>
            {
                Check(ReferenceEquals(dialog.Owner, owner) && dialog.Title == "Settings", "Settings opens owned by the main window");
                var theme = Find<Selector>(dialog, "ThemeBox");
                var density = Find<Selector>(dialog, "DensityBox");
                Check(Equals(theme.SelectedValue, "Light") && Equals(density.SelectedValue, "Standard"),
                    $"Settings shows the current appearance and density: {theme.SelectedValue}, {density.SelectedValue}");
                Check(theme.IsKeyboardFocusWithin, "Settings starts on Theme");
                Check(PageNavigator.AccessKeyTarget(dialog, 'T') == theme && PageNavigator.AccessKeyTarget(dialog, 'D') == density,
                    "Theme and Row density have access keys that move to them");
                Check(UIElementAutomationPeer.CreatePeerForElement(theme).GetName() == "Theme" &&
                      UIElementAutomationPeer.CreatePeerForElement(density).GetName() == "Row density",
                    "the choices are named for assistive technology");
                var pages = Find<ListBox>(dialog, "PageList");
                Check(pages.Items.OfType<PageItem>().Select(item => (string)item.Content).SequenceEqual(["Appearance", "Connections", "Help and diagnostics"]) &&
                      UIElementAutomationPeer.CreatePeerForElement(pages).GetName() == "Settings pages",
                    "Settings has three named pages");
                var size = (dialog.ActualWidth, dialog.ActualHeight);
                foreach (var page in new[] { 1, 2, 0 })
                {
                    pages.SelectedIndex = page;
                    Idle(dialog);
                    Check((dialog.ActualWidth, dialog.ActualHeight) == size && Find<ScrollViewer>(dialog, "PageScroller").ScrollableHeight < 0.5,
                        $"Settings page {page + 1} fits the window, which keeps its size");
                }
                Check(theme.Items.Cast<object>().Select(item => item.ToString()).SequenceEqual(["System", "Light", "Dark"]) &&
                      density.Items.Cast<object>().Select(item => item.ToString()).SequenceEqual(["Standard", "Compact"]),
                    "the choices are System, Light, Dark and Standard, Compact, announced by their labels");
                // Replaces the old menu's checked-item assertion: UI Automation reports the one selected appearance by name.
                var (selectedTheme, selectedDensity) = (SelectedName(theme), SelectedName(density));
                Check(selectedTheme == "Light" && selectedDensity == "Standard",
                    $"UI Automation reports the selected appearance and density: {selectedTheme ?? "(none)"}, {selectedDensity ?? "(none)"}");

                theme.SelectedValue = "Dark";
                Idle(dialog);
                Check(!registry.Get("view.appearance.dark").CanExecute() && registry.Get("view.appearance.light").CanExecute(),
                    "choosing Dark applies at once through the registry's appearance command");
                var darkTheme = SelectedName(theme);
                Check(darkTheme == "Dark", $"UI Automation reports Dark as the selected appearance: {darkTheme ?? "(none)"}");
                density.SelectedValue = "Compact";
                Idle(dialog);
                Check(owner.IsCompactList && Find<ToggleButton>(owner, "CompactListToggle").IsChecked == true,
                    "choosing Compact switches the list as the sidebar's density toggle does");

                ShortcutReferenceDialog? reference = null;
                dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
                {
                    reference = dialog.OwnedWindows.OfType<ShortcutReferenceDialog>().SingleOrDefault();
                    reference?.Close();
                });
                var shortcuts = Find<Button>(dialog, "ShortcutsButton");
                Check(new ButtonAutomationPeer(shortcuts).GetName() == "Show keyboard shortcuts" &&
                      AutomationProperties.GetAcceleratorKey(shortcuts) == "F1", "Keyboard shortcuts is named and shows F1");
                shortcuts.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, shortcuts));
                Idle(dialog);
                Check(reference is not null, "Keyboard shortcuts opens the reference above Settings");

                var close = Find<Button>(dialog, "CloseSettingsButton");
                Check(close.IsCancel && close.IsDefault && new ButtonAutomationPeer(close).GetName() == "Close settings",
                    "Close is the default and Esc button, named for assistive technology");
            });

            // Ctrl+, through the main window's own key handler, from the connection search box. Only the Ctrl state is
            // substituted, because a synthetic key event can't hold Ctrl down.
            var searchBox = Find<TextBox>(owner, "SearchBox");
            owner.ShortcutModifiers = () => ModifierKeys.Control;
            try
            {
                Modal(owner, () => Check(SendKey(searchBox, Key.OemComma), "the window's key handler takes Ctrl+, from the search box"), dialog =>
                {
                    Check(Equals(Find<Selector>(dialog, "ThemeBox").SelectedValue, "Dark") &&
                          Equals(Find<Selector>(dialog, "DensityBox").SelectedValue, "Compact") &&
                          SelectedName(Find<Selector>(dialog, "ThemeBox")) == "Dark",
                        "Ctrl+, reopens Settings with Dark and Compact");
                });
            }
            finally
            {
                owner.ShortcutModifiers = () => Keyboard.Modifiers;
            }

            // Go to…: the real palette lists the other appearances, Keyboard shortcuts and Settings…, and Enter on
            // Settings… opens the dialog after the palette closes.
            var paletteAppearances = Array.Empty<string>();
            Modal(owner, () =>
            {
                Invoke(owner, "ShowCommandPalette", "", false);
                var goTo = owner.OwnedWindows.OfType<CommandPalette>().Single();
                var query = Find<TextBox>(goTo, "QueryBox");
                var results = Find<ListBox>(goTo, "ResultsList");
                query.Text = "Appearance";
                paletteAppearances = Titles(results).Where(title => title.StartsWith("Appearance: ", StringComparison.Ordinal)).Order().ToArray();
                query.Text = "Keyboard shortcuts";
                Check(Titles(results).Contains("Keyboard shortcuts"), "Go to… finds Keyboard shortcuts");
                query.Text = "Settings";
                results.SelectedItem = results.Items.Cast<object>().Single(row => Title(row) == "Settings…");
                Check(SendKey(query, Key.Enter), "Enter in Go to… runs the selected Settings…");
            }, dialog =>
            {
                Check(Equals(Find<Selector>(dialog, "ThemeBox").SelectedValue, "Dark") &&
                      Equals(Find<Selector>(dialog, "DensityBox").SelectedValue, "Compact"),
                    "Go to… reopens Settings with Dark and Compact");
            });
            Check(paletteAppearances.SequenceEqual(["Appearance: Light", "Appearance: System"]),
                $"Go to… offers Light and System while Dark is in use: {string.Join(", ", paletteAppearances)}");
            Check(!owner.OwnedWindows.OfType<CommandPalette>().Any(), "Go to… closed before Settings opened");

            owner.Close();
            owner = null;
            var saved = new AppSettingsStore(settingsPath).Load();
            Check(saved.Appearance == "Dark" && saved.CompactConnectionList,
                $"Settings round-trip: the preferences file keeps Dark and Compact after exit: {saved.Appearance}, {saved.CompactConnectionList}");
        }
        finally
        {
            owner?.Close();
            ThemeManager.Apply("System");
            folder.Delete(recursive: true);
        }
    }

    // The connection editor's access keys, by the element each one reaches. Uniqueness alone can't catch a key that moved
    // to another control, so the keys people already use are pinned here. Since the editor has pages, Alt+A is Tags; the
    // keys of the tag buttons it replaced (Y, A for Add, R) are retired, and every other key kept its letter.
    private static readonly (string Target, char Key)[] EditorKeys =
    [
        ("HostBox", 'C'), ("PortBox", 'P'), ("OpenDuplicateButton", 'O'), ("NameBox", 'N'), ("UsernameBox", 'U'), ("GroupBox", 'G'), ("EnvironmentBox", 'V'),
        ("TemplateButton", 'M'),
        ("GatewayBox", 'Y'), ("GatewayBypassBox", 'B'), ("GatewayShareBox", 'I'),
        ("DisplayResolution", 'E'), ("DisplayScale", 'D'), ("DisplayStartFullScreen", 'F'), ("DisplayWindowsKeys", 'W'), ("DisplayMonitors", 'L'),
        ("WakeMacBox", 'K'), ("ReconnectAttemptsBox", 'X'), ("AdminSessionBox", 'S'), ("NotesBox", 'T')
    ];

    public static void EditorAccessKeys()
    {
        var dialog = new ProfileDialog(existingProfiles: [], templates: []) { ShowInTaskbar = false };
        Exception? failure = null;
        var seen = false;
        dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            try
            {
                seen = true;
                var list = Find<ListBox>(dialog, "PageList");
                var pages = (PageNavigator)typeof(ProfileDialog).GetField("_pages", NonPublicInstance)!.GetValue(dialog)!;
                var lost = EditorKeys.Where(expected => (PageNavigator.AccessKeyTarget(dialog, expected.Key) as FrameworkElement)?.Name != expected.Target)
                    .Select(expected => $"Alt+{expected.Key} → {expected.Target}").ToArray();
                Check(lost.Length == 0, $"the connection editor keeps its access keys; missing or moved: {string.Join(", ", lost)}");

                // The keys act. Access keys belong to the window's PresentationSource (the scope Windows keyboard input
                // uses), not to the Window object, so a key pressed with the Window as scope reaches nothing.
                var scope = PresentationSource.FromVisual(dialog) ?? throw new InvalidOperationException("The editor has no presentation source.");
                Check(!AccessKeyManager.IsKeyRegistered(dialog, "A"), "the Window object isn't an access key scope (minimal reproduction)");
                Check(AccessKeyManager.IsKeyRegistered(scope, "A"), "Alt+A is registered in the editor's window");
                var tags = Find<TagField>(dialog, "TagsField");
                Check(Find<TextBox>(dialog, "HostBox").Focus(), "precondition: the editor has keyboard focus on Computer");
                AccessKeyManager.ProcessKey(scope, "A", false);
                Idle(dialog);
                Check(tags.Input.IsKeyboardFocusWithin, "Alt+A moves focus to Tags");
                tags.Input.Text = "Synthetic";
                Check(tags.HandleInputKey(Key.Enter, ModifierKeys.None) && tags.Tags.SequenceEqual(["Synthetic"]) && tags.Input.Text == "" && dialog.IsVisible,
                    "Enter adds the typed tag and doesn't save");
                Check(!tags.HandleInputKey(Key.Enter, ModifierKeys.None), "Enter in an empty tag field is left to the form");
                Check(tags.HandleInputKey(Key.Back, ModifierKeys.None) && tags.Tags.Count == 0, "Backspace in an empty tag field removes the last tag");

                // Without a gateway its switches are off, and their keys lead to what turns them on, from every page.
                var address = Find<TextBox>(dialog, "GatewayBox");
                foreach (var key in "BI")
                    foreach (var page in new[] { pages.PageOf(address)!, pages.Pages[0] })
                    {
                        list.SelectedItem = page;
                        list.Focus();
                        Idle(dialog);
                        Check(pages.HandleKey(key - 'A' + Key.A, ModifierKeys.Alt) && address.IsKeyboardFocused, $"Alt+{key} leads from {page.Content} to the gateway's address while there is none");
                    }
                address.Text = "gateway.example.test";

                // A key for a field on another page opens that page first; from its own page WPF handles it.
                foreach (var (target, key) in EditorKeys.Where(item => item.Target is not ("OpenDuplicateButton" or "TemplateButton")))
                {
                    var element = Find<UIElement>(dialog, target);
                    list.SelectedItem = pages.Pages.First(item => item != pages.PageOf(element));
                    Idle(dialog);
                    Check(pages.HandleKey(key - 'A' + Key.A, ModifierKeys.Alt) && element.IsKeyboardFocusWithin, $"Alt+{key} opens the page of {target} and moves to it");
                }
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                // A true result closes without the unsaved-changes question; nothing is saved by this check.
                if (dialog.IsVisible) dialog.DialogResult = true;
            }
        });
        dialog.ShowDialog();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        Check(seen, "the connection editor opened");
    }

    /// <summary>The name UI Automation gives the picker's one selected item, through the Selection pattern.</summary>
    internal static string? SelectedName(Selector box)
    {
        ConnectToAutomation(Window.GetWindow(box)!);
        var peer = UIElementAutomationPeer.CreatePeerForElement(box);
        if (peer.GetPattern(PatternInterface.Selection) is not ISelectionProvider { CanSelectMultiple: false } selection ||
            selection.GetSelection() is not [{ } selected])
        {
            return null;
        }
        return selected.GetPropertyValue(AutomationElementIdentifiers.NameProperty.Id) as string;
    }

    /// <summary>
    /// Does what a screen reader does before it reads a control: sends WM_GETOBJECT, which makes the window a
    /// UI Automation root, then walks the tree down from it. Until a peer is reached that way it has no window, and
    /// WPF returns no provider for the item peer a selection request creates under it. A desktop usually has a
    /// client that has already walked the dialog, but a CI runner has none, so the first read came back empty there.
    /// </summary>
    private static void ConnectToAutomation(Window window)
    {
        SendMessage(new WindowInteropHelper(window).Handle, WmGetObject, IntPtr.Zero, UiaRootObjectId);
        Walk(UIElementAutomationPeer.CreatePeerForElement(window));

        static void Walk(AutomationPeer peer)
        {
            foreach (var child in peer.GetChildren() ?? []) Walk(child);
        }
    }

    private const uint WmGetObject = 0x003D;
    private static readonly IntPtr UiaRootObjectId = new(-25);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    /// <summary>Raises a key through the normal tunnelling then bubbling route from the element; true when something handled it.</summary>
    private static bool SendKey(FrameworkElement element, Key key)
    {
        var input = new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(element)!, Environment.TickCount, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        element.RaiseEvent(input);
        if (!input.Handled)
        {
            input.RoutedEvent = Keyboard.KeyDownEvent;
            element.RaiseEvent(input);
        }
        return input.Handled;
    }

    private static string Title(object row) => (string)row.GetType().GetProperty("Title")!.GetValue(row)!;

    private static string[] Titles(ListBox results) => results.Items.Cast<object>().Select(Title).ToArray();

    /// <summary>The access key WPF gives the text: the character after the first single underscore.</summary>
    internal static char? AccessKey(string text)
    {
        for (var index = 0; index < text.Length - 1; index++)
        {
            if (text[index] != '_') continue;
            if (text[index + 1] == '_')
            {
                index++;
                continue;
            }
            return char.ToUpperInvariant(text[index + 1]);
        }
        return null;
    }

    /// <summary>Every dialog with synthetic data; also used by the S14 accessibility audit.</summary>
    internal static (string Name, Func<Window> Create)[] Dialogs(string folder)
    {
        var profile = new ConnectionProfile { Name = "Synthetic web", Host = "synthetic-web.example.invalid", Group = "Synthetic" };
        var template = new ConnectionTemplate(Guid.NewGuid(), "Synthetic template", 3390, "Synthetic");
        var view = new SavedView(Guid.NewGuid(), "Synthetic view", "group:Synthetic", ConnectionListMode.All);
        var identity = SessionIdentity.Capture(profile);
        return
        [
            ("Message", () => ChoiceDialog.CreateMessage("Synthetic message", "Synthetic outcome. Synthetic next step.",
                ChoiceDialogKind.Information, "Synthetic details")),
            ("Confirmation", () => new ChoiceDialog("Save changes to the synthetic profile?", "Synthetic outcome.",
            [
                new("Save", "Save, and keep the open session unchanged", true),
                new("Save and reconnect", "Save and reconnect with the new settings"),
                new("Cancel", "Cancel the change")
            ])),
            ("Keyboard shortcuts", () => SurfaceCaptures.Shortcuts(folder)),
            ("Settings", () => new SettingsDialog("System", false, _ => { }, _ => { }, _ => { }, setConfirmProduction: _ => { }, setReopenSessions: _ => { }, setArrowKeysLeave: _ => { })),
            ("Quick Connect", () => new QuickConnectDialog()),
            ("Connection editor", () => new ProfileDialog(existingProfiles: [profile], templates: [template])),
            ("Edit selected connections", () => new BulkEditDialog(
            [
                profile,
                new ConnectionProfile { Name = "Synthetic db", Host = "synthetic-db.example.invalid", Group = "Synthetic other" }
            ], ["Synthetic", "Synthetic other"])),
            ("Move to group", () => new MoveToGroupDialog([profile], GroupPath.Tree(["Synthetic", "Synthetic/Child"]))),
            ("Check connections", () => new ConnectionCheckDialog(
            [
                profile,
                new ConnectionProfile { Name = "Synthetic db", Host = "synthetic-db.example.invalid", Port = 3390, Group = "Synthetic" }
            ], new SilentProbe())),
            ("Add several connections", () => new AddSeveralDialog(GroupPath.Tree(["Synthetic", "Synthetic/Child"]))),
            ("Export connections", () => new ExportDialog([profile], [profile])),
            ("Review import", () => new ProfileReviewDialog(ProfileChangePlan.Import([], [profile]))),
            ("Restore connections", () => new ProfileReviewDialog([], _ => throw new InvalidOperationException("No synthetic recovery point."))),
            ("Saved views", () => new SavedViewsDialog(new SavedViewStore(Path.Combine(folder, "savedviews.json")), [view], "",
                ConnectionListMode.All, view.Id, ["Synthetic"], ["web"], [])),
            ("Saved view editor", () => new SavedViewEditorDialog("Edit saved view", view, [view], ["Synthetic"], ["web"])),
            ("Filters", () => new SearchFiltersDialog(["Synthetic"], ["web"])),
            ("Connection security", () => new SecurityDetailsDialog(SecurityChecks.Usual(identity))),
            ("Manage tags", () => new TagManagerDialog([profile], (_, _) => false)),
            ("Template editor", () => new TemplateEditorDialog("New template", [template])),
            ("Templates", () => new TemplateManagerDialog(new TemplateStore(Path.Combine(folder, "templates.json")), [template])),
            ("Workspace backup", () => new WorkspaceBackupDialog(_ => throw new OperationCanceledException()))
        ];
    }

    /// <summary>Never answers: the Check connections dialog stays in its checking state, and closing it cancels the wait.</summary>
    private sealed class SilentProbe : IReachabilityProbe
    {
        public async Task<ReachabilityResult> CheckAsync(string host, int port, TimeSpan timeout, CancellationToken cancellation)
        {
            await Task.Delay(Timeout.Infinite, cancellation);
            throw new OperationCanceledException(cancellation);
        }
    }

    private static void RequireTemplate(Window window, string name, MonitorDescription monitor)
    {
        var context = $"{name} on a {monitor.Dpi.Value} DPI monitor";
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        try
        {
            HcProgress.Mark($"template {context}: show");
            window.Show();
            TestWindows.MoveWithoutResizing(new WindowInteropHelper(window).Handle, monitor.WorkArea.Left + 40, monitor.WorkArea.Top + 40);
            HcProgress.Mark($"template {context}: idle");
            Idle(window);
            Check((int)Math.Round(VisualTreeHelper.GetDpi(window).PixelsPerInchX) == monitor.Dpi.Value, $"window DPI for {context}");
            HcProgress.Mark($"template {context}: layout");
            RequireLayout(window, monitor, context);
            if (window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip)
            {
                if (window.MinWidth > 0) window.Width = window.MinWidth;
                if (window.MinHeight > 0) window.Height = window.MinHeight;
                HcProgress.Mark($"template {context}: min-size idle and layout");
                Idle(window);
                RequireLayout(window, monitor, $"{context} at its minimum size");
            }
        }
        finally
        {
            HcProgress.Mark($"template {context}: close");
            window.Close();
            HcProgress.Mark($"template {context}: closed");
        }
    }

    private static void RequireLayout(Window window, MonitorDescription monitor, string context)
    {
        var root = (FrameworkElement)window.Content;
        var all = Logical(window).ToArray();

        // On a short screen, such as this one at 175%, a dialog gives up space around its content (DialogSpacing). A message always fits.
        var isShort = monitor.WorkArea.Height / (monitor.Dpi.Value / 96d) < DialogSpacing.ShortScreen;
        var (titleTop, footerSpace) = (isShort && window is not ChoiceDialog ? 12 : 20, isShort ? 12 : 16);

        // A 22/28 SemiBold heading, 24 DIP from the left edge and 20 from the top. A message starts with its icon, and the two
        // editors with their connection or template tile.
        var heading = all.OfType<TextBlock>().FirstOrDefault(text => AutomationProperties.GetHeadingLevel(text) == AutomationHeadingLevel.Level1)
            ?? throw new InvalidOperationException($"{context}: no level 1 heading");
        Check(ReferenceEquals(heading.Style, window.FindResource("TitleText")) && Equals(heading.FontSize, window.FindResource("FontSizeTitle")) &&
              heading.FontWeight == FontWeights.SemiBold,
            $"{context}: the heading uses TitleText (22 SemiBold), not {heading.FontSize} {heading.FontWeight}");
        if (window is not (ProfileDialog or TemplateEditorDialog))
        {
            var at = heading.TranslatePoint(new Point(), root);
            var left = window is ChoiceDialog ? all.OfType<Glyph>().First().TranslatePoint(new Point(), root).X : at.X;
            Check(Math.Abs(at.Y - titleTop) <= Tolerance && Math.Abs(left - DialogMargin) <= Tolerance,
                $"{context}: the content starts at ({left:0.##}, {at.Y:0.##}) DIP, not (24, {titleTop})");
        }

        // One footer band at the bottom, full width, with 24/16 padding (24/12 on a short screen), a divider and the header background.
        var footerStyle = window.FindResource("DialogFooter");
        var footers = all.OfType<Border>().Where(border => ReferenceEquals(border.Style, footerStyle)).ToArray();
        Check(footers.Length == 1, $"{context}: one footer band with the DialogFooter style, found {footers.Length}");
        var footer = footers[0];
        Check(footer.Padding == new Thickness(24, footerSpace, 24, footerSpace) && footer.BorderThickness == new Thickness(0, 1, 0, 0) &&
              ReferenceEquals(footer.Background, window.FindResource("HeaderBackground")) &&
              ReferenceEquals(footer.BorderBrush, window.FindResource("DividerBrush")),
            $"{context}: the footer band has 24/{footerSpace} padding, a top divider and the header background");
        var band = Bounds(footer, root);
        Check(Math.Abs(band.Left) <= Tolerance && Math.Abs(band.Width - root.ActualWidth) <= Tolerance &&
              Math.Abs(band.Bottom - root.ActualHeight) <= Tolerance,
            $"{context}: the footer spans the bottom of the dialog: {band} in {root.ActualWidth:0.##} x {root.ActualHeight:0.##}");
        var workArea = monitor.Dpi.ToLogical(monitor.WorkArea.Height);
        Check(window.ActualHeight <= workArea + Tolerance, $"{context}: {window.ActualHeight:0.##} DIP tall, more than the {workArea:0.##} DIP work area");

        // Footer buttons: template styles, at least 96 DIP, inside the band, one primary at most, outcome labels.
        var minimum = (double)window.FindResource("DialogMinButtonWidth");
        var standard = window.FindResource("DialogButton");
        var primary = window.FindResource("DialogAccentButton");
        var buttons = Logical(footer).OfType<Button>().ToArray();
        Check(buttons.Length > 0, $"{context}: the footer has buttons");
        Check(buttons.Count(button => ReferenceEquals(button.Style, primary)) <= 1, $"{context}: at most one primary footer button");
        // The main action is last, at the right edge, and Cancel is before it.
        var shown = buttons.Where(button => button.IsVisible).OrderBy(button => Bounds(button, root).Left).ToArray();
        if (shown.FirstOrDefault(button => ReferenceEquals(button.Style, primary)) is { } main)
            Check(ReferenceEquals(shown[^1], main), $"{context}: '{main.Content}' is the main action, so it's the last button at the right");
        if (shown.Length > 0)
            Check(Math.Abs(Bounds(shown[^1], root).Right - (band.Right - footer.Padding.Right)) <= Tolerance, $"{context}: the last button ends at the right margin");
        foreach (var button in buttons)
        {
            var label = button.Content as string ?? "";
            Check(ReferenceEquals(button.Style, standard) || ReferenceEquals(button.Style, primary),
                $"{context}: footer button '{label}' uses DialogButton or DialogAccentButton");
            Check(button.MinWidth >= minimum, $"{context}: footer button '{label}' has a minimum width of {button.MinWidth}, below {minimum}");
            Check(!VagueLabels.Contains(label.Replace("_", ""), StringComparer.OrdinalIgnoreCase),
                $"{context}: footer button '{label}' should name its outcome (copy rule 2)");
            if (!button.IsVisible) continue;
            var bounds = Bounds(button, root);
            Check(bounds.Width >= minimum - Tolerance &&
                  bounds.Left >= band.Left + footer.Padding.Left - Tolerance && bounds.Right <= band.Right - footer.Padding.Right + Tolerance &&
                  bounds.Top >= band.Top + footer.Padding.Top - Tolerance && bounds.Bottom <= band.Bottom - footer.Padding.Bottom + Tolerance,
                $"{context}: footer button '{label}' is narrower than {minimum} or outside the band: {bounds} in {band}");
        }

        // Unique access keys across the dialog, including collapsed sections; every labelled key moves to its field.
        var keyed = all.OfType<FrameworkElement>()
            .Select(element => (Element: element, Text: element switch
            {
                HeaderedContentControl { Header: string header } => header,
                SettingRow row => row.Title,
                ContentControl { Content: string content } => content,
                _ => null
            }))
            .Where(item => item.Text is not null && AccessKey(item.Text) is not null)
            .ToArray();
        var repeats = keyed.GroupBy(item => AccessKey(item.Text!))
            .Where(group => group.Count() > 1)
            .Select(group => $"{group.Key}: {string.Join(", ", group.Select(item => item.Text))}")
            .ToArray();
        Check(repeats.Length == 0, $"{context}: access keys repeat: {string.Join("; ", repeats)}");
        var untargeted = keyed.Select(item => item.Element).OfType<Label>().Where(label => label.Target is null).ToArray();
        Check(untargeted.Length == 0, $"{context}: labels with access keys but no target: {string.Join(", ", untargeted.Select(label => label.Content))}");

        // Copy rule 1: nothing starts with "Error:".
        var errors = all.OfType<TextBlock>().Where(text => text.Text.TrimStart().StartsWith("Error", StringComparison.OrdinalIgnoreCase)).ToArray();
        Check(errors.Length == 0, $"{context}: text starts with Error: {string.Join("; ", errors.Select(text => text.Text))}");
    }

    private static void Modal(MainWindow owner, Action open, Action<SettingsDialog> interact)
    {
        Exception? failure = null;
        var seen = false;
        owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var dialog = owner.OwnedWindows.OfType<SettingsDialog>().SingleOrDefault();
            try
            {
                if (dialog is null) throw new InvalidOperationException("Settings didn't open.");
                seen = true;
                Idle(dialog);
                interact(dialog);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                if (dialog is { IsVisible: true }) dialog.Close();
            }
        });
        open();
        Idle(owner);
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        Check(seen, "Settings opened as a dialog owned by the main window");
    }

    private static IEnumerable<DependencyObject> Logical(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var descendant in Logical(child)) yield return descendant;
        }
    }

    private static CommandRegistry Registry(MainWindow owner) =>
        (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(owner)!;

    private static Rect Bounds(FrameworkElement element, Visual relativeTo) =>
        new(element.TranslatePoint(new Point(), (UIElement)relativeTo), new System.Windows.Size(element.ActualWidth, element.ActualHeight));

    private static T Find<T>(FrameworkElement scope, string name) where T : class =>
        scope.FindName(name) as T ?? throw new InvalidOperationException($"Missing {name}.");

    private static object? Invoke(object target, string method, params object?[] arguments) =>
        target.GetType().GetMethod(method, NonPublicInstance)!.Invoke(target, arguments);

    private static void Idle(FrameworkElement window) =>
        window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);

    private static void Check(bool okay, string scenario)
    {
        if (!okay) throw new InvalidOperationException(scenario);
    }
}
