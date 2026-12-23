using System.Windows;
using System.Windows.Automation.Peers;

namespace RDCM;

public partial class SearchFiltersDialog : Window
{
    private const string AnyEnvironment = "Any environment";
    private const string NoEnvironment = "No environment";

    public string Filters { get; private set; } = "";

    public SearchFiltersDialog(string[] groups, string[] tags)
    {
        InitializeComponent();
        ThemeManager.TrackWindow(this);
        WindowPlacer.TrackDialog(this);
        FilterGroupBox.ItemsSource = groups;
        FilterTagBox.ItemsSource = tags;
        string[] environments = [AnyEnvironment, .. ProfileEnvironment.All, NoEnvironment];
        FilterEnvironmentBox.ItemsSource = environments;
        FilterEnvironmentBox.SelectedIndex = 0;
        Loaded += (_, _) => FilterGroupBox.Focus();
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        var terms = new List<string>();
        var group = FilterGroupBox.Text;
        if (!string.IsNullOrWhiteSpace(group)) terms.Add("group:" + SearchQuery.Quote(group));
        var tag = FilterTagBox.Text;
        if (!string.IsNullOrWhiteSpace(tag))
        {
            if (!ProfileTags.TryNormalizeName(tag, out var normalized))
            {
                FilterError.Text = ProfileTags.Limits;
                UIElementAutomationPeer.CreatePeerForElement(FilterError)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                FilterTagBox.Focus();
                return;
            }
            terms.Add("tag:" + SearchQuery.Quote(normalized));
        }
        if (FilterEnvironmentBox.SelectedItem is string environment and not AnyEnvironment)
            terms.Add("env:" + (environment == NoEnvironment ? ProfileEnvironment.NoneLabel : environment).ToLowerInvariant());
        if (FilterFavourites.IsChecked == true) terms.Add("fav:true");
        if (FilterRecent.IsChecked == true) terms.Add("recent:true");
        Filters = string.Join(' ', terms);
        DialogResult = true;
    }
}
