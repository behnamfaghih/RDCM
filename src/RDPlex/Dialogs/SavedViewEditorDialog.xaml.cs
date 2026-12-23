using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace RDCM;

public partial class SavedViewEditorDialog : Window
{
    private readonly SavedView _seed;
    private readonly IReadOnlyList<SavedView> _views;
    private readonly string[] _groups;
    private readonly string[] _tags;
    private sealed record Choice(ConnectionListMode Mode, string Label);

    public SavedView? Result { get; private set; }

    public SavedViewEditorDialog(string title, SavedView seed, IReadOnlyList<SavedView> views, string[] groups, string[] tags)
    {
        _seed = seed;
        _views = views;
        _groups = groups;
        _tags = tags;
        InitializeComponent();
        Title = title;
        ThemeManager.TrackWindow(this);
        WindowPlacer.TrackDialog(this);
        ViewNameBox.Text = seed.Name;
        ViewSearchBox.Text = seed.Search;
        ViewModeBox.ItemsSource = Enum.GetValues<ConnectionListMode>()
            .Select(mode => new Choice(mode, (seed with { Mode = mode }).ListLabel)).ToArray();
        ViewModeBox.SelectedValue = seed.Mode;
        Loaded += (_, _) => { ViewNameBox.Focus(); ViewNameBox.SelectAll(); };
    }

    private void Mode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ViewSortText is not null && ViewModeBox.SelectedValue is ConnectionListMode mode)
            ViewSortText.Text = mode == ConnectionListMode.Recent ? "Order: most recent first." : "Order: by name, or by group in the list beside a session.";
    }

    private void Filters_Click(object sender, RoutedEventArgs e)
    {
        var picker = new SearchFiltersDialog(_groups, _tags) { Owner = this };
        if (picker.ShowDialog() == true && picker.Filters.Length > 0)
            ViewSearchBox.Text = $"{ViewSearchBox.Text.Trim()} {picker.Filters}".TrimStart();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModeBox.SelectedValue is not ConnectionListMode mode) return;
        var view = _seed with { Name = ViewNameBox.Text.Trim(), Search = ViewSearchBox.Text.Trim(), Mode = mode };
        var issue = SavedView.Validate(view);
        if (issue is null && _views.Any(item => item.Id != view.Id &&
            string.Equals(item.Name, view.Name, StringComparison.OrdinalIgnoreCase)))
            issue = "A saved view already has this name.";
        if (issue is not null)
        {
            ViewEditorError.Text = issue;
            UIElementAutomationPeer.CreatePeerForElement(ViewEditorError)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            if (SearchQuery.Parse(view.Search).Error is not null || view.Search.Length > SavedView.MaxSearchLength ||
                view.Search.Any(char.IsControl)) ViewSearchBox.Focus();
            else ViewNameBox.Focus();
            return;
        }
        Result = view;
        DialogResult = true;
    }
}
