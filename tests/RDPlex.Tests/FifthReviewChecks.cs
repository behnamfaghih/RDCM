using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using RDCM;
using Button = System.Windows.Controls.Button;
using Application = System.Windows.Application;
using CheckBox = System.Windows.Controls.CheckBox;
using Color = System.Windows.Media.Color;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using Size = System.Windows.Size;
using SystemColors = System.Windows.SystemColors;
using TextBox = System.Windows.Controls.TextBox;

/// <summary>What the fifth independent review of the interface's pictures found, each kept right by a check. Fictional data only.</summary>
internal static class FifthReviewChecks
{
    private static Color Role(string name) => ((SolidColorBrush)Application.Current.Resources[name]).Color;

    private static Color Ink(DependencyObject element) => ((SolidColorBrush)element.GetValue(TextElementForeground)).Color;

    private static readonly DependencyProperty TextElementForeground = System.Windows.Documents.TextElement.ForegroundProperty;

    /// <summary>The session toolbar and the page of a session that failed.</summary>
    public static void Session() => HomeChecks.WithWindow((window, open) =>
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        var tab = open("Alpha");
        var view = tab.View!;
        view.Apply(new RdpSessionSnapshot(1, RdpSessionState.Failed, RdpEndReason.ConnectFailed, "Synthetic", null, tab.Identity, new RdpFailureInfo(RdpFailureCategory.Unreachable, 516)));
        view.ShowRecovery(null, null, false, null, false);
        bool Says(ButtonBase button, string word) => HomeChecks.Descendants<TextBlock>(button).Any(text => text.IsVisible && text.Text == word);
        foreach (var width in new[] { 1280d, window.MinWidth, 1280d })
        {
            window.Width = width;
            HomeChecks.Idle(window);
            Expect(Says(view.DisplayButton, "Display") && Says(view.AppControlsButton, "Release keyboard"), $"{width:0} wide, the toolbar says Display and Release keyboard (the session is {view.ActualWidth:0} wide)");
            var name = view.SessionName;
            var whole = new TextBlock { Text = name.Text, FontWeight = name.FontWeight, FontSize = name.FontSize, FontFamily = name.FontFamily };
            whole.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Expect(name.ActualWidth >= whole.DesiredSize.Width - 1, $"{width:0} wide, the session's name is whole ({name.ActualWidth:0} of {whole.DesiredSize.Width:0})");
        }
        // A longer name takes the room back.
        view.SessionName.Text = string.Join(" ", Enumerable.Repeat("Reporting database", 7));
        view.SetEnvironment("Development");
        HomeChecks.Idle(window);
        Expect(!Says(view.AppControlsButton, "Release keyboard"), "beside a very long name the words give way");

        view.DisplayButton.IsChecked = true;
        HomeChecks.Idle(window);
        var off = Role("DisabledText");
        foreach (var (label, picker) in new[] { (view.ResolutionLabel, view.ResolutionPicker), (view.ScaleLabel, view.ScalePicker) })
        {
            picker.IsEnabled = false;
            Expect(Ink(label) == off, $"{label.Text} is faint while its list can't be used");
            picker.IsEnabled = true;
            Expect(Ink(label) != off, $"{label.Text} isn't faint once its list can be used");
        }
        view.DisplayButton.IsChecked = false;

        var fringed = HomeChecks.Descendants<TextBlock>(window).Where(text => text.FontFamily.Source.Contains("Icons", StringComparison.Ordinal) && text.Text.Length > 0 &&
            TextOptions.GetTextRenderingMode(text) != TextRenderingMode.Grayscale).Select(text => $"U+{(int)text.Text[0]:X4}").Distinct().ToArray();
        Expect(fringed.Length == 0, $"every icon is drawn without colour fringes, but not {string.Join(", ", fringed)}");
        Report(failed);
    });

    /// <summary>What a dialog says and offers depends on what it has.</summary>
    public static void Dialogs()
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        var plain = new ConnectionProfile { Name = "SQL 01", Host = "sql01.example.test" };
        var editor = new ProfileDialog(plain, [plain]);
        With(editor, () =>
        {
            T Find<T>(string name) where T : class => (T)editor.FindName(name);
            void Type(string box, string text) { Find<TextBox>(box).Text = text; HomeChecks.Idle(editor); }
            // What isn't on the screen yet learns that it can't be used when it gets there.
            foreach (var index in Enumerable.Range(0, Find<ListBox>("PageList").Items.Count).Reverse()) { Find<ListBox>("PageList").SelectedIndex = index; HomeChecks.Idle(editor); }
            bool[] Gateway() => [.. new[] { "GatewayBypassBox", "GatewayShareBox" }.Select(name => Find<UIElement>(name).IsEnabled)];
            Expect(Gateway().All(enabled => !enabled), "without an RD Gateway address its settings can't be used");
            Type("GatewayBox", "gateway.example.test");
            Expect(Gateway().All(enabled => enabled), "with one they can");
            var shared = Find<CheckBox>("GatewayShareBox").IsChecked;
            Find<CheckBox>("GatewayShareBox").IsChecked = true;
            Type("GatewayBox", "");
            Expect(Gateway().All(enabled => !enabled) && Find<CheckBox>("GatewayShareBox").IsChecked == true, "and what was set stays set while the address is empty");

            Expect(!Find<TextBox>("WakeBroadcastBox").IsEnabled, "without a MAC address there's nothing to broadcast");
            Type("WakeMacBox", "02:00:5E:10:00:01");
            Expect(Find<TextBox>("WakeBroadcastBox").IsEnabled, "with one there is");
            Type("WakeBroadcastBox", "192.0.2.255");
            Type("WakeMacBox", "");
            Find<ListBox>("PageList").SelectedItem = Find<ListBox>("PageList").Items.OfType<PageItem>().Single(page => page.Content is "Advanced");
            HomeChecks.Idle(editor);
            editor.Activate();
            if (Find<TextBox>("WakeBroadcastBox").Focus())
            {
                Type("WakeBroadcastBox", "");
                Expect(Find<TextBox>("WakeBroadcastBox").IsEnabled, "the broadcast address can be emptied and typed again");
                Find<TextBox>("WakeMacBox").Focus();
                HomeChecks.Idle(editor);
                Expect(!Find<TextBox>("WakeBroadcastBox").IsEnabled, "once it's left empty there's nothing to broadcast");
                Type("WakeBroadcastBox", "192.0.2.255");
            }
            else Console.WriteLine("  (not checked: emptying the broadcast address, because the window didn't get the keyboard)");
            Expect(Find<TextBox>("WakeBroadcastBox").IsEnabled, "a broadcast address without a MAC address can still be corrected");
            // As it was, so that closing asks nothing.
            Type("WakeBroadcastBox", "");
            Find<CheckBox>("GatewayShareBox").IsChecked = shared;
        });

        With(new ExportDialog([plain], [plain]), dialog =>
        {
            var said = string.Join(" ", HomeChecks.Descendants<TextBlock>(dialog).Select(text => text.Text));
            foreach (var part in new[] { "without group, environment, tags, notes, Wake-on-LAN, display or devices", "RDPlex can import them" }) Expect(said.Contains(part, StringComparison.Ordinal), $"exporting .rdp files says \"{part}\"");
        });

        var tagged = new ConnectionProfile { Name = "SQL 01", Host = "sql01.example.test", Tags = ["sql"] };
        var tags = new TagManagerDialog([tagged], (_, _) => false);
        With(tags, () =>
        {
            var (name, rename) = ((TextBox)tags.FindName("RenameTagBox"), (Button)tags.FindName("RenameTagButton"));
            Expect(name.Text == "sql" && !rename.IsEnabled, "a tag's own name is no new name");
            name.Text = "SQL";
            Expect(rename.IsEnabled, "another case is one");
        });

        // What the page promises about a .rdp file is what such a file holds.
        var full = new ConnectionProfile { Name = "SQL 01", Host = "sql01.example.test", Username = @"CORP\ops", Group = "Sydney", Tags = ["payments"], Notes = "Synthetic note", Environment = "Staging", WakeOnLan = new() { MacAddress = "02-00-5E-10-00-01" }, Gateway = new() { Host = "gateway.example.test" } };
        var file = RdpFileExport.Content(full);
        Expect(new[] { "sql01.example.test", "ops", "gateway.example.test" }.All(part => file.Contains(part, StringComparison.Ordinal)), "a .rdp file has the address, the user name and the gateway");
        Expect(!new[] { "Sydney", "payments", "Synthetic note", "Staging", "00-5E-10" }.Any(part => file.Contains(part, StringComparison.Ordinal)), "and no group, tag, note, environment or network card");

        var unset = new SecurityDetailsDialog(SecurityChecks.Usual(SessionIdentity.Capture(plain)));
        With(unset, () =>
        {
            var said = string.Join(" | ", HomeChecks.Descendants<TextBlock>(unset).Select(text => text.Text));
            Expect(said.Contains("Passing your sign-in on | No Windows policy is set. | Windows' own rules decide it.", StringComparison.Ordinal), $"a policy that isn't set decides nothing ({said})");
        });
        Report(failed);
    }

    /// <summary>In a contrast theme what matters is seen without telling two dark colours apart.</summary>
    public static void Contrast() => LayoutAuditChecks.With("HighContrast", 1, () =>
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        var plain = new ConnectionProfile { Name = "SQL 01", Host = "sql01.example.test", Tags = ["sql"] };
        var editor = new ProfileDialog(plain, [plain]);
        With(editor, () =>
        {
            editor.Activate();
            // The mouse pointer may rest over a field, which would light its edge up without the cursor.
            editor.IsHitTestVisible = false;
            System.Windows.Input.Mouse.Synchronize();
            foreach (var field in new FrameworkElement[] { (TextBox)editor.FindName("NameBox"), (ComboBox)editor.FindName("GroupBox"), HomeChecks.Descendants<TagField>(editor).Single() })
            {
                double Edge() => HomeChecks.Descendants<Border>(field).Where(border => border.IsVisible && border.BorderBrush is SolidColorBrush { Color: var colour } && colour == SystemColors.HighlightColor)
                    .Select(border => Math.Min(Math.Min(border.BorderThickness.Left, border.BorderThickness.Top), Math.Min(border.BorderThickness.Right, border.BorderThickness.Bottom))).DefaultIfEmpty().Max();
                ((TextBox)editor.FindName("HostBox")).Focus();
                HomeChecks.Idle(editor);
                var before = Edge();
                if (field is TagField tags) tags.Input.Focus(); else field.Focus();
                HomeChecks.Idle(editor);
                // Another program can have the foreground, and then nothing here gets the cursor.
                if (!field.IsKeyboardFocusWithin) Console.WriteLine($"  (not checked: the edge of {field.GetType().Name}, because the window didn't get the keyboard)");
                else Expect(before == 0 && Edge() == 2, $"{(field.Name.Length > 0 ? field.Name : "the tags")} with the cursor has an edge of 2 all round (it has {Edge()}, and {before} without the cursor)");
            }
            var tile = HomeChecks.Descendants<Border>(editor).First(border => border is { ActualWidth: 48, ActualHeight: 48 });
            Expect(tile.Background is SolidColorBrush { Color: var fill } && fill == SystemColors.WindowColor && tile.BorderThickness.Top > 0 && tile.BorderBrush is SolidColorBrush { Color: var line } && line == SystemColors.WindowTextColor &&
                   Ink(tile.Child) == SystemColors.WindowTextColor, "the editor's tile is an outline with its icon in the text's colour");
        });
        HomeChecks.WithWindow((window, open) =>
        {
            var tab = open("Alpha");
            tab.View!.SetEnvironment("Production");
            tab.View.Apply(new RdpSessionSnapshot(1, RdpSessionState.Failed, RdpEndReason.ConnectFailed, "Synthetic", null, tab.Identity, new RdpFailureInfo(RdpFailureCategory.Unreachable, 516)));
            tab.View.ShowRecovery(null, null, false, null, false);
            HomeChecks.Idle(window);
            Expect(Ink(tab.View.PanelCopyButton) == SystemColors.WindowTextColor, "an action in words has the text's colour inside its outline");
            Expect(tab.View.ProductionStripe.ActualHeight == 0 && tab.View.EnvironmentBadge.IsVisible, "Production has its word, and no line that could be taken for an edge");
        });
        With(new SettingsDialog("Dark", false, _ => { }, _ => { }, _ => { }), dialog => Expect(
            HomeChecks.Descendants<TextBlock>(dialog).Any(text => text.IsVisible && text.Text.Contains("contrast theme", StringComparison.Ordinal)), "Settings says when the theme applies"));
        Report(failed);
    });

    private static void With(Window dialog, Action act)
    {
        LayoutAuditWindows.AllowAnySize(dialog);
        try
        {
            dialog.Show();
            HomeChecks.Idle(dialog);
            act();
        }
        finally
        {
            dialog.Close();
        }
    }

    private static void With(Window dialog, Action<Window> act) => With(dialog, () => act(dialog));

    private static void Report(List<string> failed)
    {
        if (failed.Count > 0) throw new InvalidOperationException("Fifth review check failed: " + string.Join(". ", failed) + ".");
    }
}
