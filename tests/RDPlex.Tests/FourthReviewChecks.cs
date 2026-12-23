using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using RDCM;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;
using SystemColors = System.Windows.SystemColors;
using TextBox = System.Windows.Controls.TextBox;

/// <summary>What the fourth independent review of the interface's pictures found, each kept right by a check. Fictional data only.</summary>
internal static class FourthReviewChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>A failed session's list says only what is known: an IP address has no name to look up, and a port that didn't answer says nothing about the name.</summary>
    public static void Facts() => HomeChecks.WithWindow((window, open) =>
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        var tab = open("Alpha");
        var sequence = 0;
        string[] Rows(string host, RdpFailureCategory failure, ReachabilityResult? check = null, bool checking = false)
        {
            var results = check is null ? null : ConnectionRecovery.Describe(check, 3389);
            tab.View!.Apply(new RdpSessionSnapshot(++sequence, RdpSessionState.Failed, RdpEndReason.ConnectFailed, "Synthetic", null, tab.Identity with { Host = host }, new RdpFailureInfo(failure, 516)));
            tab.View.ShowRecovery(results, null, checking, null, false, check: check);
            return [.. ((IEnumerable<RecoveryCheckRow>)tab.View.CheckRows.ItemsSource).Select(row => $"{row.Label}: {row.Value}")];
        }
        void Same(string[] actual, string when, params string[] expected) => Expect(actual.SequenceEqual(expected), $"{when} the list says {string.Join(", ", actual)}");
        foreach (var address in new[] { "192.0.2.10", "[2001:db8::1]" })
        {
            Same(Rows(address, RdpFailureCategory.Unreachable), $"{address} didn't answer:", "Port 3389: No answer");
            Expect(tab.View!.CheckHint.Text == "Tries the port once.", $"{address}: a check looks nothing up ({tab.View.CheckHint.Text})");
            Same(Rows(address, RdpFailureCategory.Unreachable, checking: true), $"{address} is checked:", "Port 3389: Checking…");
            Same(Rows(address, RdpFailureCategory.Unreachable, new(NameCheck.Literal, PortCheck.Refused)), $"{address} refused:", "Port 3389: Refused");
            Expect(!tab.View.RecoveryResults.Text.Contains("name", StringComparison.OrdinalIgnoreCase), $"{address}: nothing is said about a name ({tab.View.RecoveryResults.Text})");
        }
        Same(Rows("print01.example.test", RdpFailureCategory.Unreachable), "a computer didn't answer:", "Port 3389: No answer");
        Expect(tab.View!.CheckHint.Text == "Looks up the name and tries the port once.", $"a check of a name says so ({tab.View.CheckHint.Text})");
        // These say that no session came about, not what became of the name.
        foreach (var failure in new[] { RdpFailureCategory.TimedOut, RdpFailureCategory.NetworkInterrupted, RdpFailureCategory.ClientError, RdpFailureCategory.Unknown })
            Same(Rows("print01.example.test", failure), $"after {failure}:", "Port 3389: Not checked");
        Same(Rows("print01.example.test", RdpFailureCategory.AddressNotFound), "a name wasn't found:", "Computer name: Not found", "Port 3389: Not checked");
        Same(Rows("print01.example.test", RdpFailureCategory.Unreachable, new(NameCheck.Resolved, PortCheck.TimedOut)), "after a check:", "Computer name: Found", "Port 3389: No answer");
        Expect(ConnectionRecovery.Waiting(1, TimeSpan.Zero) == "Checked once so far. Stops after 30 minutes.", "one check is \"once\", and says no time that it took");
        foreach (var (seconds, said) in new[] { (1, "1 second"), (59, "59 seconds"), (60, "1 minute"), (119, "1 minute"), (150, "2 minutes") })
            Expect(ConnectionRecovery.Waiting(12, TimeSpan.FromSeconds(seconds)) == $"Checked 12 times in {said}. Stops after 30 minutes.", $"{seconds} seconds of waiting are {said} ({ConnectionRecovery.Waiting(12, TimeSpan.FromSeconds(seconds))})");

        // The next check is of the saved connection, whose address and port can have been edited since the failure.
        var saved = window.Profiles.Single(profile => profile.Id == tab.Identity.ProfileId);
        void Show() => typeof(MainWindow).GetMethod("ShowRecovery", NonPublicInstance)!.Invoke(window, [tab, false]);
        string[] Now() => [.. ((IEnumerable<RecoveryCheckRow>)tab.View!.CheckRows.ItemsSource).Select(row => $"{row.Label}: {row.Value}")];
        tab.Snapshot = new RdpSessionSnapshot(++sequence, RdpSessionState.Failed, RdpEndReason.ConnectFailed, "Synthetic", null, tab.Identity with { Host = "print01.example.test" }, new RdpFailureInfo(RdpFailureCategory.Unreachable, 516));
        tab.View!.Apply(tab.Snapshot);
        Show();
        (saved.Host, saved.Port) = ("192.0.2.10", 3390);
        Show();
        Expect(tab.View.CheckHint.Text == "Tries the port once.", $"the hint follows an edited address ({tab.View.CheckHint.Text})");
        Same(Now(), "with an edited port, what failed is still about the old one:", "Port 3389: No answer");
        var answer = new TaskCompletionSource<ReachabilityResult>();
        window.ReachabilityProbe = new Probe(() => answer.Task);
        typeof(MainWindow).GetMethod("CheckConnection", NonPublicInstance)!.Invoke(window, [tab]);
        Same(Now(), "an edited address is checked:", "Port 3390: Checking…");
        // Edited again while its answer is awaited: the answer is still about the port that was tried.
        saved.Port = 3391;
        answer.SetResult(new(NameCheck.Literal, PortCheck.Refused));
        HomeChecks.Idle(window);
        Same(Now(), "after a check of an edited address:", "Port 3390: Refused");
        Expect(tab.View.RecoveryResults.Text.Contains("Port 3390", StringComparison.Ordinal), $"the result names the port that was tried ({tab.View.RecoveryResults.Text})");
        saved.Host = "print02.example.test";
        Show();
        Expect(tab.View.CheckHint.Text == "Looks up the name and tries the port once.", $"after a check, too, the hint is about the next one ({tab.View.CheckHint.Text})");
        Same(Now(), "and the answer stays about what was tried:", "Port 3390: Refused");
        // A check that is cancelled has no answer, and the one before it was about another port.
        window.ReachabilityProbe = new Probe(() => new TaskCompletionSource<ReachabilityResult>().Task);
        typeof(MainWindow).GetMethod("CheckConnection", NonPublicInstance)!.Invoke(window, [tab]);
        typeof(MainWindow).GetMethod("CancelCheckByUser", NonPublicInstance)!.Invoke(window, [tab]);
        Same(Now(), "after a cancelled check:", "Port 3389: No answer");
        saved.Host = "192.0.2.10";
        window.ReachabilityProbe = new Probe(() => throw new InvalidOperationException("Synthetic"));
        typeof(MainWindow).GetMethod("CheckConnection", NonPublicInstance)!.Invoke(window, [tab]);
        HomeChecks.Idle(window);
        Same(Now(), "a check of an address that couldn't run:", "Port 3391: Couldn't be checked");
        Report(failed);
    });

    private sealed class Probe(Func<Task<ReachabilityResult>> answer) : IReachabilityProbe
    {
        public Task<ReachabilityResult> CheckAsync(string host, int port, TimeSpan timeout, CancellationToken cancellation) => answer();
    }

    /// <summary>Go to… marks every favourite as the other lists do, in one place, also one that was used recently.</summary>
    public static void Favourites() => HomeChecks.WithWindow((window, _) =>
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        Guid Id(string name) => window.Profiles.Single(profile => profile.Name == name).Id;
        var settings = (AppSettings)typeof(MainWindow).GetField("_settings", NonPublicInstance)!.GetValue(window)!;
        settings.RecentConnections = [new() { ProfileId = Id("Alpha"), LastConnected = DateTimeOffset.Now }, new() { ProfileId = Id("Bravo"), LastConnected = DateTimeOffset.Now }];
        ((ISet<Guid>)typeof(MainWindow).GetField("_favoriteIds", NonPublicInstance)!.GetValue(window)!).UnionWith([Id("Alpha"), Id("Charlie")]);
        // Words of different widths.
        foreach (var (name, environment) in new[] { ("Alpha", "Production"), ("Bravo", "Development"), ("Charlie", "Test"), ("Delta", "Staging") }) window.Profiles.Single(profile => profile.Name == name).Environment = environment;
        typeof(MainWindow).GetMethod("UpdateRecentRanks", NonPublicInstance)!.Invoke(window, []);
        typeof(MainWindow).GetMethod("ShowCommandPalette", NonPublicInstance)!.Invoke(window, ["a", false]);
        var palette = window.OwnedWindows.OfType<CommandPalette>().Single();
        try
        {
            HomeChecks.Idle(palette);
            var results = (ListBox)palette.FindName("ResultsList");
            var (dots, stars) = (new List<double>(), new List<double>());
            foreach (var (name, favourite, recent) in new[] { ("Alpha", true, true), ("Bravo", false, true), ("Charlie", true, false), ("Delta", false, false) })
            {
                var item = results.Items.Cast<PaletteItem>().Single(entry => entry.Kind == PaletteItemKind.Connection && entry.Title == name);
                results.ScrollIntoView(item);
                HomeChecks.Idle(palette);
                var row = (ListBoxItem)results.ItemContainerGenerator.ContainerFromItem(item);
                var star = HomeChecks.Descendants<TextBlock>(row).SingleOrDefault(text => text.Name == "FavouriteStar");
                Expect(star?.IsVisible == favourite, $"{name} has {(favourite ? "a" : "no")} star");
                Expect(item.AutomationName.Contains("Favourite", StringComparison.Ordinal) == favourite, $"{name} is read as \"{item.AutomationName}\"");
                Expect(item.Label.Contains("Recent", StringComparison.Ordinal) == recent && !item.Label.Contains("Favourite", StringComparison.Ordinal), $"{name}: \"{item.Label}\"");
                if (favourite && star is not null) stars.Add(star.TranslatePoint(default, results).X);
                dots.Add(HomeChecks.Descendants<EnvironmentBadge>(row).Single().TranslatePoint(default, results).X);
            }
            Expect(stars.Count == 2 && stars.Max() - stars.Min() <= 1, $"the stars stand in one column ({string.Join(", ", stars.Select(star => $"{star:0}"))})");
            Expect(dots.Max() - dots.Min() <= 1, $"the environments stand in one column ({string.Join(", ", dots.Select(dot => $"{dot:0}"))})");
        }
        finally
        {
            palette.Close();
        }
        Report(failed);
    });

    /// <summary>One name for each of the two computers, one meaning for the shield, a setting that is off looks off, and a backup says what it leaves out.</summary>
    public static void Words()
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        void With(Window dialog, Action act)
        {
            dialog.ShowActivated = false;
            LayoutAuditWindows.AllowAnySize(dialog);
            try { dialog.Show(); HomeChecks.Idle(dialog); act(); }
            finally { dialog.Close(); }
        }
        var profile = new ConnectionProfile { Name = "Web 01", Host = "web01.example.test" };
        var editor = new ProfileDialog(profile, [profile]);
        With(editor, () =>
        {
            var pages = ((ListBox)editor.FindName("PageList")).Items.OfType<PageItem>().ToArray();
            var shield = UiAssist.GetIcon((Button)new SessionView().FindName("SecurityButton"));
            Expect(shield == "\uEA18" && pages.All(page => page.Icon != shield), "the shield is for security only, not for RD Gateway");
            var texts = pages.SelectMany(page => { page.IsSelected = true; HomeChecks.Idle(editor); return HomeChecks.Descendants<TextBlock>(page.Page!).Select(text => text.Text).ToArray(); }).ToArray();
            Expect(!texts.Any(text => text.Contains("this computer", StringComparison.OrdinalIgnoreCase)), $"\"this computer\" is said nowhere ({string.Join(" | ", texts.Where(text => text.Contains("this computer", StringComparison.OrdinalIgnoreCase)))})");
            Expect(texts.Contains("This PC"), "the Windows keys can go to \"This PC\"");
        });

        var template = new TemplateEditorDialog("New template", []);
        With(template, () =>
        {
            ((ListBox)template.FindName("PageList")).SelectedIndex = 1;
            HomeChecks.Idle(template);
            var off = ((SolidColorBrush)template.FindResource("DisabledText")).Color;
            var rows = HomeChecks.Descendants<SettingRow>((DependencyObject)template.FindName("DisplayPage")).ToArray();
            string[] Strong() => [.. rows.SelectMany(row => HomeChecks.Descendants<TextBlock>(row)).Where(text => text.IsVisible && text.Text.Length > 0 && (text.Foreground as SolidColorBrush)?.Color != off).Select(text => text.Text).Distinct()];
            Expect(rows.Length == 5 && Strong().Length == 0, $"every word and icon of a setting that is off is faint, but not {string.Join(", ", Strong())}");
        });
        Report(failed);
    }

    /// <summary>
    /// Keyboard shortcuts has three columns in its usual size, also beside a scroll bar. Two would be so much longer that
    /// they need the scroll bar themselves, and then the third never comes back.
    /// </summary>
    public static void Columns()
    {
        var folder = Directory.CreateTempSubdirectory("rdplex-shortcuts-");
        var dialog = SurfaceCaptures.Shortcuts(folder.FullName);
        (dialog.ShowActivated, dialog.ShowInTaskbar) = (false, false);
        LayoutAuditWindows.AllowAnySize(dialog);
        try
        {
            dialog.Show();
            HomeChecks.Idle(dialog);
            var list = HomeChecks.Descendants<ScrollViewer>(dialog).Single(viewer => AutomationProperties.GetName(viewer) == "Keyboard shortcut list");
            var (all, room) = (list.ExtentHeight, list.ViewportHeight);
            list.VerticalScrollBarVisibility = ScrollBarVisibility.Visible;
            HomeChecks.Idle(dialog);
            // Fonts and Windows' own frame differ a little between versions of Windows.
            if (all > room - 6 || list.ExtentHeight > all + 1)
                throw new InvalidOperationException($"Fourth review check failed: the shortcuts are {all:0} high in {room:0}, and {list.ExtentHeight:0} beside a scroll bar.");
        }
        finally
        {
            dialog.Close();
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// A field with a long text takes the width it has. Asking for a rounded-up unit more, or for the whole text, would lose its
    /// right edge or a tag field's arrow.
    /// </summary>
    public static void Fields()
    {
        var failed = new List<string>();
        const string text = "A long text that is wider than the field it's in, whatever the size of the text, so it scrolls inside";
        foreach (var size in new[] { 1, TextScale.Largest }) LayoutAuditChecks.With("Light", size, () =>
        {
            TagField Tags(string typed)
            {
                var field = new TagField();
                foreach (var tag in new[] { "payments", "sql" }) field.Insert(tag);
                field.Input.Items.Add("production");
                field.Input.Text = typed;
                return field;
            }
            var fields = new (string Name, FrameworkElement Field)[]
            {
                ("a text field", new TextBox { Text = text }), ("a password field", new PasswordBox { Password = text }),
                ("a list with a typed text", new ComboBox { IsEditable = true, Text = text }),
                ("a list", new ComboBox { Items = { text }, SelectedIndex = 0 }),
                ("an empty tag field", Tags("")), ("a tag field", Tags("production-reporting-east"))
            };
            var page = new Grid { ColumnDefinitions = { new(), new() { Width = new GridLength(16) }, new() } };
            foreach (var (_, field) in fields)
            {
                // Under its label, beside another field, as in a form.
                page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                foreach (var (column, content) in new (int, UIElement)[] { (0, new TextBox { Text = text }), (2, field) })
                {
                    var place = new StackPanel { Children = { new TextBlock { Text = "Label" }, content } };
                    Grid.SetColumn(place, column);
                    Grid.SetRow(place, page.RowDefinitions.Count - 1);
                    page.Children.Add(place);
                }
            }
            var window = new Window { Style = (Style)Application.Current.FindResource("AppWindowStyle"), Content = page, Height = 700, ShowActivated = false, ShowInTaskbar = false };
            LayoutAuditWindows.AllowAnySize(window);
            try
            {
                window.Show();
                foreach (var (dpi, width) in from dpi in new[] { 96, 120, 144, 168 } from width in Enumerable.Range(600, 8) select (dpi, width))
                {
                    page.Width = width;
                    HomeChecks.Idle(window);
                    LayoutAuditWindows.SetDpi(window, dpi);
                    foreach (var (name, field) in fields)
                    {
                        var shown = field is TagField tags ? tags.Input : field;
                        if (System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(shown) is { } clip)
                            failed.Add($"{name} on a page {width} wide at {dpi * 100 / 96}%, text size {size}: {shown.ActualWidth:0.#} wide, of which {clip.Bounds.Width:0.#} is seen");
                    }
                    failed.AddRange(LayoutAudit.Problems(page).Where(problem => problem.StartsWith("border", StringComparison.Ordinal)).Select(problem => $"a page {width} wide at {dpi * 100 / 96}%, text size {size}: {problem}"));
                }
            }
            finally
            {
                window.Close();
            }
        });
        // The field is as high as its rows at every width, also just after a tag has moved to the next one.
        var host = new Window { Style = (Style)Application.Current.FindResource("AppWindowStyle"), Width = 600, Height = 400, ShowActivated = false, ShowInTaskbar = false };
        var narrow = new TagField { HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
        foreach (var tag in new[] { "customer portal", "iis", "web" }) narrow.Insert(tag);
        host.Content = narrow;
        try
        {
            host.Show();
            for (var width = 180; width < 420; width++)
            {
                narrow.Width = width;
                narrow.UpdateLayout();
                var rows = (System.Windows.Controls.Panel)VisualTreeHelper.GetParent(narrow.Input);
                var end = narrow.Input.TranslatePoint(new System.Windows.Point(0, narrow.Input.ActualHeight), rows).Y;
                if (rows.ActualHeight - end > 4) failed.Add($"a tag field {width} wide is {rows.ActualHeight:0.#} high inside, and its last row ends at {end:0.#}");
            }
        }
        finally
        {
            host.Close();
        }
        Report(failed);
    }

    /// <summary>Workspace backup says which preferences it has and what it doesn't hold.</summary>
    public static void Backup() => HomeChecks.WithWindow((window, _) =>
    {
        var failed = new List<string>();
        var dialog = new WorkspaceBackupDialog(window.CaptureWorkspaceBackup) { Owner = window, ShowActivated = false };
        try
        {
            dialog.Show();
            for (var wait = 0; wait < 50 && ((UIElement)dialog.FindName("Review")).Visibility != Visibility.Visible; wait++) LiveLabChecks.Pump(TimeSpan.FromMilliseconds(100));
            var excluded = (TextBlock)dialog.FindName("ExcludedData");
            var included = (TextBlock)dialog.FindName("PortablePreferences");
            void Says(TextBlock text, params string[] parts)
            {
                foreach (var part in parts)
                    if (!text.Text.Contains(part, StringComparison.OrdinalIgnoreCase) || !AutomationProperties.GetName(text).Contains(part, StringComparison.OrdinalIgnoreCase)) failed.Add($"a backup's page doesn't say \"{part}\" ({text.Text})");
            }
            // WorkspaceBackupChecks.EveryFieldIsKept holds the list of what's left out; a template is whole since 2.8, and so
            // are the three choices on Settings' Connections page, which are named together.
            Says(included, "theme", "row density", "whether the list is shown", "collapsed groups", "pinned views", "your choices on the Connections page of Settings");
            Says(excluded, "recent history", "open sessions", "window sizes and positions", "recovery points", "diagnostic log");
            if (excluded.Text.Contains("template", StringComparison.OrdinalIgnoreCase)) failed.Add($"a backup's page says that something of a template is left out ({excluded.Text})");
        }
        finally
        {
            dialog.Close();
        }
        Report(failed);
    });

    /// <summary>
    /// A contrast theme takes fills and tints away, so what they showed needs a line, Windows' own colour or a word: tags, the
    /// sections beside a session, actions in words, settings that are off, selected text, the field with the cursor, and "None".
    /// </summary>
    public static void Contrast() => LayoutAuditChecks.With("HighContrast", 1, () =>
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        static bool Has(System.Windows.Media.Brush? brush, System.Windows.Media.Color colour) => brush is SolidColorBrush solid && solid.Color == colour;
        static IEnumerable<Border> Borders(DependencyObject root) => HomeChecks.Descendants<Border>(root).Where(border => border.IsVisible && border.BorderThickness != default && border.BorderBrush is SolidColorBrush { Color.A: > 0 });
        void With(Window dialog, Action act)
        {
            LayoutAuditWindows.AllowAnySize(dialog);
            try { dialog.Show(); HomeChecks.Idle(dialog); act(); }
            finally { dialog.Close(); }
        }

        var sql = new ConnectionProfile { Name = "SQL 01", Host = "sql01.example.test", Tags = ["payments", "sql"] };
        var editor = new ProfileDialog(sql, [sql]);
        With(editor, () =>
        {
            var chips = HomeChecks.Descendants<TagField>(editor).Single().Chips.ToArray();
            Expect(chips.Length == 2 && chips.All(chip => Borders(chip).Any(border => Has(border.BorderBrush, SystemColors.WindowTextColor))), "each tag has an outline");
            var dots = HomeChecks.Descendants<ListBoxItem>((DependencyObject)editor.FindName("EnvironmentBox")).Select(item => (Name: item.Content?.ToString(), Dot: HomeChecks.Descendants<EnvironmentDot>(item).Any(dot => dot.IsVisible))).ToArray();
            Expect(dots.Length == 5 && dots.All(item => item.Dot == (item.Name != "None")), $"\"None\" has no dot, the others have ({string.Join(", ", dots.Select(item => $"{item.Name}: {item.Dot}"))})");

            var box = (TextBox)editor.FindName("NameBox");
            editor.Activate();
            box.Focus();
            box.SelectAll();
            HomeChecks.Idle(editor);
            // Only the characters: the box's own edge has the selection's colour too.
            var characters = box.GetRectFromCharacterIndex(0);
            characters.Union(box.GetRectFromCharacterIndex(box.Text.Length));
            characters.Inflate(0, -1);
            var colours = Colours(box, characters);
            // Thin letters are smoothed, so their colour can fall a little short of the exact one.
            static bool Near(System.Windows.Media.Color one, System.Windows.Media.Color other) => Math.Abs(one.R - other.R) + Math.Abs(one.G - other.G) + Math.Abs(one.B - other.B) < 120;
            Expect(colours[0] == SystemColors.HighlightColor && colours.Any(colour => Near(colour, SystemColors.HighlightTextColor)) && !colours.Any(colour => Near(colour, SystemColors.WindowTextColor)),
                $"selected text has Windows' own colours ({string.Join(", ", colours.Take(6))})");
            if (box.IsKeyboardFocused) Expect(Borders(box).Any(border => Has(border.BorderBrush, SystemColors.HighlightColor) && border.BorderThickness.Top > 0), "the field with the cursor has the selection's colour all round");
        });

        var template = new TemplateEditorDialog("New template", []);
        With(template, () =>
        {
            ((ListBox)template.FindName("PageList")).SelectedIndex = 1;
            HomeChecks.Idle(template);
            foreach (var row in HomeChecks.Descendants<SettingRow>((DependencyObject)template.FindName("DisplayPage")))
                foreach (var border in Borders((DependencyObject)row.Content).Where(border => !Has(border.BorderBrush, SystemColors.GrayTextColor)))
                    Expect(false, $"{row.Title}: an outline of a control that is off is {((SolidColorBrush)border.BorderBrush).Color}, not Windows' colour for that");
        });

        HomeChecks.WithWindow((window, open) =>
        {
            var view = open("Alpha").View!;
            var sections = (FrameworkElement)window.FindName("PaneSections");
            Expect(sections.IsVisible && VisualTreeHelper.GetParent(sections) is Border { BorderThickness.Left: > 0 } track && Has(track.BorderBrush, SystemColors.WindowTextColor), "the sections beside a session stand in an outline");
            view.Apply(new RdpSessionSnapshot(1, RdpSessionState.Failed, RdpEndReason.ConnectFailed, "Synthetic", null, SessionIdentity.Capture(sql), new RdpFailureInfo(RdpFailureCategory.Unreachable, 516)));
            view.ShowRecovery(null, null, false, null, false);
            HomeChecks.Idle(window);
            foreach (var button in new[] { view.CheckConnectionButton, view.PanelCopyButton })
                Expect(button.IsVisible && Borders(button).Any(border => Has(border.BorderBrush, SystemColors.WindowTextColor)), $"{button.Content} has an outline");
        });
        Report(failed);
    });

    /// <summary>The colours a part of an element is drawn in, the most used first.</summary>
    private static System.Windows.Media.Color[] Colours(FrameworkElement element, Rect part)
    {
        var picture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        // Rendered through a brush: on its own, an element is drawn where it stands in its window, mostly outside the picture.
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen()) context.DrawRectangle(new VisualBrush(element) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, picture.PixelWidth, picture.PixelHeight));
        picture.Render(drawing);
        var area = Int32Rect.Empty;
        (area.X, area.Y, area.Width, area.Height) = ((int)Math.Ceiling(part.X), (int)Math.Ceiling(part.Y), (int)part.Width - 1, (int)part.Height - 1);
        var pixels = new int[area.Width * area.Height];
        picture.CopyPixels(area, pixels, area.Width * 4, 0);
        return [.. pixels.GroupBy(pixel => pixel).OrderByDescending(group => group.Count()).Select(group => System.Windows.Media.Color.FromArgb((byte)(group.Key >> 24), (byte)(group.Key >> 16), (byte)(group.Key >> 8), (byte)group.Key))];
    }

    private static void Report(List<string> failed)
    {
        if (failed.Count > 0) throw new InvalidOperationException("Fourth review check failed: " + string.Join(". ", failed) + ".");
    }
}
