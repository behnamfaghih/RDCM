using System.Windows;
using System.Windows.Automation.Peers;

namespace RDCM;

public partial class SearchFiltersDialog : Window
{
    public string Filters { get; private set; } = "";

    public SearchFiltersDialog(string[] groups, string[] tags)
    {
        InitializeComponent();
        ThemeManager.TrackWindow(this);
        MonitorLayout.LimitHeightToMonitorWorkArea(this);
        FilterGroupBox.ItemsSource = groups;
        FilterTagBox.ItemsSource = tags;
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
        if (FilterFavourites.IsChecked == true) terms.Add("fav:true");
        if (FilterRecent.IsChecked == true) terms.Add("recent:true");
        Filters = string.Join(' ', terms);
        DialogResult = true;
    }
}
