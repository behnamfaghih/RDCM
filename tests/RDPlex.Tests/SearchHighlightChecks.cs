using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;

/// <summary>A19: the connection list shows why a row matched the search. Synthetic data; nothing connects.</summary>
internal static class SearchHighlightChecks
{
    /// <summary>Which characters are highlighted: as the search matches them, merged where they touch.</summary>
    public static void Ranges()
    {
        Require(SearchHighlight.Ranges("web-prod-01.example.com", ["prod"]).SequenceEqual([(4, 4)]), "One match is one range.");
        Require(SearchHighlight.Ranges("PROD and prod", ["Prod"]).SequenceEqual([(0, 4), (9, 4)]), "Matches ignore case and every occurrence counts.");
        Require(SearchHighlight.Ranges("database", ["data", "tab"]).SequenceEqual([(0, 5)]) &&
                SearchHighlight.Ranges("aaa", ["aa"]).SequenceEqual([(0, 3)]) &&
                SearchHighlight.Ranges("abab", ["ab"]).SequenceEqual([(0, 4)]),
            "Overlapping and adjacent matches are one range.");
        Require(SearchHighlight.Ranges("web", []).Count == 0 && SearchHighlight.Ranges("", ["a"]).Count == 0 &&
                SearchHighlight.Ranges(null, ["a"]).Count == 0 && SearchHighlight.Ranges("web", ["", "x"]).Count == 0,
            "No terms, no text, an empty term or no match highlights nothing.");
    }

    /// <summary>The rows: matches in bold on the match colours, the same text and names, updated as the search changes.</summary>
    public static void Desktop()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-a19-desktop-");
        var profiles = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
        profiles.Save([
            new ConnectionProfile { Name = "Web prod", Host = "web-prod.example.invalid", Username = "ops" },
            new ConnectionProfile { Name = "Database", Host = "db.example.invalid", Username = "dba" },
            new ConnectionProfile { Name = "Jump host", Host = "jump.example.invalid" }]);
        var window = new MainWindow(profiles, new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")))
            { ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        window.ShowConnections(home: false);
        try
        {
            var search = (TextBox)window.FindName("SearchBox");
            var list = (ListBox)window.FindName("ConnectionsList");
            Idle(window);
            Require(Matches(Row(list, "Web prod", "RowName")).Length == 0, "Without a search nothing is highlighted.");

            search.Text = "PROD";
            Idle(window);
            var name = Row(list, "Web prod", "RowName");
            var subtitle = Row(list, "Web prod", "Subtitle");
            Require(Matches(name) is [{ Text: "prod" } match] && match.FontWeight == FontWeights.Bold &&
                    match.Background == window.FindResource("SearchMatchBackground") &&
                    match.Foreground == window.FindResource("SearchMatchText"),
                $"The name's match is bold on the match colours ({Describe(name)}).");
            Require(name.Text == "Web prod" && subtitle.Text == "web-prod.example.invalid" && Row(list, "Web prod", "SubtitleUser").Text == "  ·  ops" &&
                    Matches(subtitle) is [{ Text: "prod" }],
                $"The texts are unchanged and the address match is highlighted too ({Describe(subtitle)}).");
            Require(new TextBlockAutomationPeer(name).GetName() == "Web prod", "The name's accessible text is unchanged.");

            // The same rows still match, so the view isn't refreshed and the rows aren't recreated: the highlight follows anyway.
            search.Text = "PRO";
            Idle(window);
            Require(Matches(Row(list, "Web prod", "RowName")) is [{ Text: "pro" }],
                $"A search that keeps the same rows updates their highlights ({Describe(Row(list, "Web prod", "RowName"))}).");

            search.Text = "host:db";
            Idle(window);
            Require(Matches(Row(list, "Database", "Subtitle")).Length == 0 && Matches(Row(list, "Database", "RowName")).Length == 0,
                "A filter such as host: matches one field, so it highlights nothing.");

            search.Text = "JUMP";
            Idle(window);
            var jump = Row(list, "Jump host", "Subtitle");
            Require(jump.Text == "jump.example.invalid" && !Row(list, "Jump host", "SubtitleUser").IsVisible && Matches(jump) is [{ Text: "jump" }],
                $"A connection without a user name shows its address alone, highlighted ({Describe(jump)}).");

            search.Text = "\"unclosed";
            Idle(window);
            search.Text = "";
            Idle(window);
            Require(Matches(Row(list, "Database", "Subtitle")).Length == 0 && Matches(Row(list, "Web prod", "RowName")).Length == 0,
                "Clearing the search removes the highlights.");

            ((System.Windows.Controls.Primitives.ToggleButton)window.FindName("CompactListToggle")).IsChecked = true;
            search.Text = "example";
            Idle(window);
            var inline = Row(list, "Database", "InlineAddress");
            Require(inline.IsVisible && Matches(inline) is [{ Text: "example" }],
                $"The compact list's inline address is highlighted ({Describe(inline)}).");
            // Every row still matches, so clearing doesn't recreate them: the same text blocks must drop their highlights.
            search.Text = "";
            Idle(window);
            Require(ReferenceEquals(inline, Row(list, "Database", "InlineAddress")) && Matches(inline).Length == 0 &&
                    inline.Text == "db.example.invalid" && new TextBlockAutomationPeer(inline).GetName() == "db.example.invalid" &&
                    Matches(Row(list, "Web prod", "RowName")).Length == 0 && Row(list, "Web prod", "RowName").Text == "Web prod",
                $"Clearing a search that kept every row removes the highlights in place ({Describe(inline)}).");
            ((System.Windows.Controls.Primitives.ToggleButton)window.FindName("CompactListToggle")).IsChecked = false;
        }
        finally
        {
            window.Close();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            folder.Delete(recursive: true);
        }
    }

    private static Run[] Matches(TextBlock block) =>
        block.Inlines.OfType<Run>().Where(run => run.FontWeight == FontWeights.Bold).ToArray();

    private static string Describe(TextBlock block) =>
        string.Join("|", block.Inlines.OfType<Run>().Select(run => run.FontWeight == FontWeights.Bold ? $"[{run.Text}]" : run.Text));

    private static TextBlock Row(ListBox list, string profileName, string part)
    {
        var profile = list.Items.OfType<ConnectionProfile>().Single(item => item.Name == profileName);
        list.ScrollIntoView(profile);
        list.UpdateLayout();
        var container = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(profile);
        var presenter = Descendants<ContentPresenter>(container).First();
        return (TextBlock)presenter.ContentTemplate.FindName(part, presenter);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Idle(FrameworkElement window) =>
        window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Search highlight check failed: {message}");
    }
}
