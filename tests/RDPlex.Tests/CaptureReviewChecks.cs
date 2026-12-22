using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using RDCM;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using Point = System.Windows.Point;

/// <summary>What the independent review of the interface's pictures found, each kept right by a check. Fictional data only.</summary>
internal static class CaptureReviewChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>One thing to do on a failed session, and it's in view.</summary>
    public static void SessionPage()
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        var view = new SessionView();
        // Something after the page to go to, as the tabs' buttons are in the main window; nothing of it shows.
        var after = new Button { Name = "AfterThePage", Width = 1, Height = 1, Opacity = 0, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        var window = new SessionWindow(new Grid { Children = { view, after } }, "Payments database", null) { Width = 900, Height = 760, ShowActivated = false, ShowInTaskbar = false };
        LayoutAuditWindows.AllowAnySize(window);
        var identity = new SessionIdentity(Guid.NewGuid(), Guid.NewGuid(), "Payments database", "payments-database-01.example.test", 3389, "", "") { Environment = "Production" };
        window.Show();
        try
        {
            view.SetIdentity(identity.Name, identity);
            view.Apply(new RdpSessionSnapshot(1, RdpSessionState.Failed, RdpEndReason.None, "Synthetic", null, identity, new RdpFailureInfo(RdpFailureCategory.Unreachable, 516)));
            string Filled() => string.Join(", ", new[] { view.PanelPrimaryButton, view.EditProfileButton }
                .Where(button => ReferenceEquals(button.Style, view.FindResource("DialogAccentButton"))).Select(button => button.Content));
            view.ShowRecovery(null, null, false, null, false);
            LayoutAuditWindows.Idle(window);
            Expect(Filled() == "Try again", $"after a failure Try again is the filled button ({Filled()})");
            view.ShowRecovery(null, null, false, null, false, check: new ReachabilityResult(NameCheck.NotFound, PortCheck.NotChecked));
            LayoutAuditWindows.Idle(window);
            Expect(view.StateTitle.Text == RdpFailureClassifier.Describe(RdpFailureCategory.AddressNotFound, RdpEndReason.None, 3389).Title &&
                   !view.StateMessage.Text.Contains("turned on", StringComparison.Ordinal), $"when the name isn't found the page says so and doesn't suggest that the computer is off ({view.StateTitle.Text}: {view.StateMessage.Text})");
            Expect(Filled() == "Edit connection", $"and the filled button changes the connection ({Filled()})");
            view.ShowRecovery(null, null, false, "It's open in another window.", false, check: new ReachabilityResult(NameCheck.NotFound, PortCheck.NotChecked));
            Expect(Filled() == "Try again", $"a connection that can't be edited keeps Try again filled ({Filled()})");

            // Windows' own words are on the page before the check, and one click away once its advice has taken their place.
            const string windowsWords = "Synthetic words from Windows.";
            view.Apply(new RdpSessionSnapshot(2, RdpSessionState.Failed, RdpEndReason.None, "Synthetic", windowsWords, identity, new RdpFailureInfo(RdpFailureCategory.Unknown, 516)));
            view.ShowRecovery(null, null, false, null, false);
            Expect(view.StateMessage.Text == windowsWords && view.ReportedText.Text.Length == 0, $"an unknown failure is told in Windows' own words ({view.StateMessage.Text}, {view.ReportedText.Text})");
            view.ShowRecovery(null, null, false, null, false, check: new ReachabilityResult(NameCheck.NotFound, PortCheck.NotChecked));
            Expect(view.StateMessage.Text != windowsWords && view.ReportedText.Text == windowsWords && view.ReportedDetail.Visibility == Visibility.Visible,
                $"they stay available when the check's advice replaces them ({view.StateMessage.Text}, {view.ReportedText.Text})");

            // The filled button belongs to that failure: after a later session Reconnect is the filled one again.
            view.Apply(new RdpSessionSnapshot(3, RdpSessionState.Disconnected, RdpEndReason.UserDisconnected, "Synthetic", null, identity, null));
            Expect(Filled() == "Reconnect", $"after a disconnect Reconnect is the filled button ({Filled()})");

            // Tab goes on from the toolbar through the page as it's drawn: the card first, or the buttons in a low window.
            view.Apply(new RdpSessionSnapshot(4, RdpSessionState.Failed, RdpEndReason.None, "Synthetic", null, identity, new RdpFailureInfo(RdpFailureCategory.Unreachable, 516)));
            view.ShowRecovery(null, null, false, null, false);
            window.Activate();
            void ExpectTabOrder(string where, params FrameworkElement[] order)
            {
                LayoutAuditWindows.Idle(window);
                order[0].Focus();
                foreach (var next in order.Skip(1))
                {
                    if (System.Windows.Input.Keyboard.FocusedElement is UIElement from)
                        from.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next));
                    var at = System.Windows.Input.Keyboard.FocusedElement as FrameworkElement;
                    Expect(ReferenceEquals(at, next), $"{where} Tab reaches {next.Name} (it's at {at?.Name ?? "nothing"})");
                }
            }
            view.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First));
            Expect(view.DisplayButton.IsKeyboardFocused, "the toolbar comes before the page");
            ExpectTabOrder("in a normal window", view.MoreButton, view.CheckConnectionButton, view.PanelPrimaryButton);

            // The smallest session window (SessionWindow): what to do next is in view without scrolling, and Tab reaches it before the card.
            (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
            ExpectTabOrder("in a low window", view.MoreButton, view.PanelPrimaryButton);
            var bottom = view.PanelPrimaryButton.TranslatePoint(new Point(0, view.PanelPrimaryButton.ActualHeight), view).Y;
            Expect(view.PanelPrimaryButton.IsVisible && bottom <= view.ActualHeight - 8, $"in a low window Try again is in view ({bottom:0} of {view.ActualHeight:0})");
            var problems = LayoutAudit.Problems(view);
            Expect(problems.Count == 0, $"the low page keeps the layout rules ({string.Join("; ", problems)})");

            // The address in the toolbar is whole, or it isn't there: "payments-dat…" names no computer.
            var address = HomeChecks.Descendants<TextBlock>(view.SessionTitle).FirstOrDefault(block => block.Text.Trim() == identity.Address);
            Expect(address is not null, "the toolbar has the address in a text of its own");
            for (var width = 1200; width >= 420 && address is not null; width -= 60)
            {
                window.Width = width;
                LayoutAuditWindows.Idle(window);
                var whole = new TextBlock { Text = identity.Address, FontSize = address.FontSize, FontFamily = address.FontFamily };
                whole.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                if (width == 1200) Expect(address.Opacity == 1, "a wide toolbar shows the address");
                Expect(address.Opacity == 0 || address.RenderSize.Width >= whole.DesiredSize.Width - 1, $"at {width} the address is cut ({address.RenderSize.Width:0} of {whole.DesiredSize.Width:0})");
            }
        }
        finally { window.Close(); }
        Report(failed);
    }

    /// <summary>Titles that stay, buttons without "…", examples that say they are one, and a sign on what failed.</summary>
    public static void Dialogs()
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        var folder = Directory.CreateTempSubdirectory("rdplex-capture-review-");
        try
        {
            foreach (var (name, create) in DialogTemplateChecks.Dialogs(folder.FullName))
            {
                With(create(), dialog =>
                {
                    foreach (var button in HomeChecks.Descendants<Button>(dialog).Where(button => button.IsVisible && button.Content is string text && text.EndsWith('…')))
                        failed.Add($"{name}: the button '{button.Content}' ends in …");
                    foreach (var field in HomeChecks.Descendants<System.Windows.Controls.Control>(dialog))
                    {
                        // An example that isn't marked as one looks like a value that's already there.
                        if (UiAssist.GetPlaceholder(field) is { Length: > 0 } text && (text.Contains(".example", StringComparison.Ordinal) || text.Contains('\\') || text.Contains("01", StringComparison.Ordinal)))
                            Expect(text.Contains("e.g.", StringComparison.Ordinal), $"{name}: '{text}' doesn't say that it's an example");
                    }
                    // A message is one short text with its buttons; when it's very long, all of it scrolls.
                    if (dialog is ChoiceDialog) return;
                    foreach (var title in HomeChecks.Descendants<TextBlock>(dialog).Where(block => ReferenceEquals(block.Style, dialog.FindResource("TitleText"))))
                    {
                        for (DependencyObject? parent = title; parent is not null; parent = System.Windows.Media.VisualTreeHelper.GetParent(parent))
                            if (parent is ScrollViewer) failed.Add($"{name}: its title scrolls away");
                    }
                    foreach (var close in HomeChecks.Descendants<Button>(dialog).Where(button => button.IsCancel && button.Content is "Done" or "Close"))
                        Expect(close.Content is "Close" && !ReferenceEquals(close.Style, dialog.FindResource("DialogAccentButton")), $"{name}: the button that only closes it is '{close.Content}', filled: {ReferenceEquals(close.Style, dialog.FindResource("DialogAccentButton"))}");
                });
            }

            ConnectionProfile[] profiles =
            [
                new() { Name = "Answers", Host = "answers.example.test", Group = "Lab" },
                new() { Name = "Silent", Host = "silent.example.test", Group = "Lab" },
                new() { Name = "Behind a gateway", Host = "behind.example.test", Group = "Lab", Gateway = new ProfileGateway { Host = "gateway.example.test" } }
            ];
            With(new ConnectionCheckDialog(profiles, new Probe()), dialog =>
            {
                var list = (ListBox)dialog.FindName("ResultsList");
                var marked = profiles.Select((_, index) => HomeChecks.Descendants<Glyph>((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(index))
                    .Any(glyph => glyph.IsVisible && glyph.Text == "\uE7BA")).ToArray();
                Expect(marked.SequenceEqual([false, true, false]), $"only the computer that didn't answer has the warning sign ({string.Join(", ", marked)})");
            });

            // Connection security never states a setting as if it were a result, and says that a failed check can be passed over.
            var identity = new SessionIdentity(Guid.NewGuid(), Guid.NewGuid(), "Payments database", "payments-database-01.example.test", 3389, "", "");
            var security = SecurityDetails.For(SecurityChecks.Usual(identity)).ToDictionary(row => row.Name);
            Expect(security["Computer's identity"] is { Value: "You're asked when it can't be proved." } check && check.Explanation.Contains("You can still connect", StringComparison.Ordinal), $"the identity row says that you can still connect ({security["Computer's identity"].Description})");
            Expect(security["Network Level Authentication"] is { Value: "Requested." } nla && nla.Explanation.Contains("Whether the connection used it", StringComparison.Ordinal), $"Network Level Authentication is what was asked for ({security["Network Level Authentication"].Description})");
            Expect(security.TryGetValue("Reported identity method", out var method) && method.Explanation.Contains("doesn't say whether the computer proved its identity", StringComparison.Ordinal), $"the reported method isn't called proof ({string.Join(", ", security.Keys)})");

            // Which connection, in one line, instead of the same sentence on every row.
            var web = new ConnectionProfile { Name = "Web 01", Host = "web-01.example.test", Port = 3390, Group = "Sydney/Production", Tags = ["iis", "web"] };
            With(new ProfileReviewDialog(ProfileChangePlan.Import([], [web])), dialog =>
            {
                var row = (ListBoxItem)((ListBox)dialog.FindName("ChangeRows")).ItemContainerGenerator.ContainerFromIndex(0);
                var texts = HomeChecks.Descendants<TextBlock>(row).Select(block => block.Text).ToArray();
                Expect(texts.Contains("web-01.example.test:3390 · Sydney / Production · iis, web"), $"an added connection is named by its address, group and tags ({string.Join(" | ", texts)})");
                Expect(AutomationProperties.GetName(row) == "Web 01. Add. web-01.example.test:3390 · Sydney / Production · iis, web", $"and is read so ({AutomationProperties.GetName(row)})");
            });
        }
        finally { folder.Delete(recursive: true); }
        Report(failed);
    }

    /// <summary>The template editor offers what the connection editor offers, and says what its Display page copies.</summary>
    public static void Templates() => HomeChecks.WithWindow((window, _) =>
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;
        ProductivityChecks.WithModal<TemplateManagerDialog>(window, commands.Get("connection.templates").Execute, manager =>
        {
            ProductivityChecks.WithModal<TemplateEditorDialog>(manager, () => ((Button)manager.FindName("NewTemplateButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)), editor =>
            {
                var groups = (editor.FindName("TemplateGroupBox") as ComboBox)?.Items.Cast<string>().ToArray() ?? [];
                Expect(groups.SequenceEqual(["Melbourne", "Sydney", "Sydney/Production"]), $"the editor offers the groups in use ({string.Join(", ", groups)})");
                var display = (FrameworkElement)editor.FindName("DisplayPage");
                var words = LogicalTexts(display).ToArray();
                Expect(!words.Any(text => text.Contains("keeps each connection's own", StringComparison.Ordinal)) && words.Any(text => text.Contains("All five below", StringComparison.Ordinal)),
                    $"Display says that its values are copied together ({string.Join(" | ", words)})");
                editor.Close();
            });
            manager.Close();
        });
        Report(failed);
    });

    /// <summary>Icons with one meaning, chosen rows that are marked in every list, counts in one column, and names in narrow tabs.</summary>
    public static void Home() => HomeChecks.WithWindow((window, open) =>
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        T Find<T>(string name) where T : class => window.FindName(name) as T ?? throw new InvalidOperationException($"Capture review check failed: {name} is missing.");
        var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;
        var list = Find<ListBox>("ConnectionsList");
        foreach (var item in Find<ContextMenu>("MoreMenu").Items.OfType<MenuItem>())
            Expect(UiAssist.GetIcon(item) == commands.Get((string)item.Tag).Icon, $"'{item.Header}' has one icon in the menu and another in Go to…");
        var icons = list.ContextMenu!.Items.OfType<MenuItem>().GroupBy(UiAssist.GetIcon).Where(group => group.Key is { Length: > 0 })
            .ToDictionary(group => group.Key!, group => string.Join(", ", group.Select(item => item.Header)));
        Expect(!icons.Values.Any(titles => titles.Contains("Copy", StringComparison.Ordinal) && titles.Contains("Duplicate", StringComparison.Ordinal)), "Copy address and Duplicate have one icon");

        list.SelectedIndex = 0;
        HomeChecks.Idle(window);
        var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
        Expect((row.Template.FindName("Pill", row) as FrameworkElement)?.IsVisible == true, "a chosen connection has the bar that every chosen row has");

        // Every number in Home's side pane ends in the same place, also when the groups below need a scroll bar: with
        // many groups, or here in a window lower than it can really be.
        (window.MinHeight, window.Height) = (0, 380);
        HomeChecks.Idle(window);
        double Right(FrameworkElement element) => element.TranslatePoint(new Point(element.ActualWidth, 0), window).X;
        Expect(Find<ScrollViewer>("GroupsScroller").ScrollableHeight > 0, "the groups need their scroll bar");
        var groups = (ListBoxItem)Find<ListBox>("GroupsList").ItemContainerGenerator.ContainerFromIndex(0);
        var section = Find<FrameworkElement>("HomeSections");
        Expect(Math.Abs(Right(groups) - Right(section)) < 1, $"the groups are as wide as the sections above them ({Right(groups):0} and {Right(section):0})");

        // A tab that is short of room: its name also gets the place of the close button that isn't shown.
        foreach (var name in new[] { "Alpha", "Bravo", "Charlie", "Delta", "Alpha", "Bravo", "Charlie", "Delta", "Alpha", "Bravo" })
            open(name).HeaderLabel.FullName = $"{name} application server in the second data centre";
        HomeChecks.Idle(window);
        var tabs = Find<TabControl>("WorkspaceTabs");
        var chosen = window.Tabs.Single(tab => ReferenceEquals(tab.Container, tabs.SelectedItem));
        // A strip with room for one tab gives it all of that, so its name isn't short of room; how wide that is depends on
        // the title bar.
        for (window.Width = 900; window.Width < 1100; window.Width += 20)
        {
            HomeChecks.Idle(window);
            if (chosen.Container.ActualWidth < 230) break;
        }
        Expect(chosen.Container.ActualWidth < 230, $"the tabs are narrow in a window {window.Width:0} wide ({chosen.Container.ActualWidth:0})");
        var other = window.Tabs.Where(tab => tab != chosen && Math.Abs(tab.Container.ActualWidth - chosen.Container.ActualWidth) < 1).ToArray();
        Expect(other.Length > 0 && other.All(tab => tab.HeaderLabel.ActualWidth > chosen.HeaderLabel.ActualWidth + 16),
            $"the other tabs' names have more room than the chosen one's ({string.Join(", ", other.Select(tab => $"{tab.HeaderLabel.ActualWidth:0}"))} and {chosen.HeaderLabel.ActualWidth:0}, in tabs of {chosen.Container.ActualWidth:0})");
        Report(failed);
    });

    private static IEnumerable<string> LogicalTexts(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is TextBlock { Text.Length: > 0 } block) yield return block.Text;
            if (child is SettingRow { Description: { } description }) yield return description;
            foreach (var text in LogicalTexts(child)) yield return text;
        }
    }

    private static void With(Window dialog, Action<Window> look)
    {
        dialog.ShowActivated = dialog.ShowInTaskbar = false;
        dialog.Show();
        try
        {
            LayoutAuditWindows.Idle(dialog);
            LiveLabChecks.Pump(TimeSpan.FromMilliseconds(60));
            look(dialog);
        }
        finally { dialog.Close(); }
    }

    private static void Report(List<string> failed)
    {
        if (failed.Count > 0) throw new InvalidOperationException("Capture review check failed: " + string.Join(". ", failed) + ".");
    }

    private sealed class Probe : IReachabilityProbe
    {
        public Task<ReachabilityResult> CheckAsync(string host, int port, TimeSpan timeout, CancellationToken cancellation) =>
            Task.FromResult(new ReachabilityResult(NameCheck.Resolved, host.StartsWith("silent", StringComparison.Ordinal) ? PortCheck.TimedOut : PortCheck.Open));
    }
}
