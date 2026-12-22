using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using ComboBox = System.Windows.Controls.ComboBox;
using Control = System.Windows.Controls.Control;

namespace RDCM;

/// <summary>A local resource choice in the bulk editor; null keeps each connection's preference.</summary>
public sealed record BulkResourceChoice(RedirectionPreference? Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// A3: collects one change for several selected connections. It saves nothing: the caller reviews the change in
/// <see cref="ProfileReviewDialog"/>, which saves a recovery point before applying it.
/// </summary>
public partial class BulkEditDialog : Window
{
    private readonly (ComboBox Box, RdpResource Resource)[] _resources;
    private readonly PageNavigator _pages;

    /// <summary>The change to review, set only when the user chooses Review changes with a valid change.</summary>
    public BulkProfileEdit? Edit { get; private set; }

    public BulkEditDialog(IReadOnlyList<ConnectionProfile> selected, IEnumerable<string> groups)
    {
        InitializeComponent();
        ThemeManager.TrackWindow(this);
        WindowPlacer.TrackDialog(this);
        _pages = new PageNavigator(this, PageList, PageScroller, DetailsPage, DevicesPage);
        var shared = SharedProfileValues.From(selected);
        string[] names = [.. selected.Select(profile => profile.Name)];
        SelectionSummary.ToolTip = ChosenConnections.List(names);
        SelectionSummary.Text = $"{selected.Count} connections: {ChosenConnections.Describe(names)}. Fields you leave unchanged keep each connection's own value. " +
            "You review every change before it's saved.";

        GroupBox.ItemsSource = groups.Select(group => group.Trim()).Where(group => group.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        GroupCurrent.Text = shared.Group is { } group
            ? $"All are in {Quote(string.Join(" / ", GroupPath.Segments(group)))}."
            : "Groups are mixed.";
        UsernameCurrent.Text = shared.Username switch
        {
            null => "Usernames are mixed.",
            "" => "None of them has a username.",
            var name => $"All use {Quote(name)}."
        };
        TagsCurrent.Text = (shared.CommonTags.Count == 0 ? "No tag is on every selected connection." : $"On every selected connection: {Join(shared.CommonTags)}.") +
            (shared.AnyTags.Count > shared.CommonTags.Count
                ? $" On some: {Join(shared.AnyTags.Where(tag => !ProfileTags.Contains(shared.CommonTags, tag)))}."
                : "");
        AutomationProperties.SetHelpText(GroupBox, $"{GroupCurrent.Text} Leave empty to keep each connection's group.");
        AutomationProperties.SetHelpText(ChangeUsername, UsernameCurrent.Text);
        RemoveTagsField.MaxTags = int.MaxValue;
        UiAssist.SetPlaceholder(RemoveTagsField.Input, "Remove a tag");
        foreach (var (field, name) in new[] { (AddTagsField, "Add tags"), (RemoveTagsField, "Remove tags") })
        {
            field.Input.ItemsSource = shared.AnyTags;
            AutomationProperties.SetName(field.Input, name);
            AutomationProperties.SetHelpText(field.Input, $"Type a tag and press Enter, or several separated by commas. {TagsCurrent.Text}");
            field.Changed += (_, _) => ShowProblem(null, null);
        }

        _resources =
        [
            (ClipboardChoice, RdpResource.Clipboard), (DrivesChoice, RdpResource.Drives),
            (PrintersChoice, RdpResource.Printers), (MicrophoneChoice, RdpResource.Microphone)
        ];
        foreach (var (box, resource) in _resources)
        {
            box.ItemsSource = Choices(resource, shared.Resources[resource]);
            box.SelectedIndex = 0;
            box.SelectionChanged += (_, _) => _pages.Pages[1].IsInUse = _resources!.Any(item => item.Box.SelectedIndex > 0);
        }
        Loaded += (_, _) => GroupBox.Focus();
    }

    /// <summary>Keep current first, naming the shared value or "mixed", then the editor's three preferences.</summary>
    internal static IReadOnlyList<BulkResourceChoice> Choices(RdpResource resource, RedirectionPreference? shared) =>
    [
        new(null, shared is { } value ? $"Keep current ({PreferenceLabel(resource, value)})" : "Keep current (mixed)"),
        new(RedirectionPreference.Default, "Default"),
        new(RedirectionPreference.Allow, PreferenceLabel(resource, RedirectionPreference.Allow)),
        new(RedirectionPreference.Block, "Block")
    ];

    private static string PreferenceLabel(RdpResource resource, RedirectionPreference preference) =>
        resource == RdpResource.Drives && preference == RedirectionPreference.Allow ? "Allow all" : preference.ToString();

    private static string Quote(string value) => $"“{(value.Length <= 80 ? value : value[..79] + "…")}”";

    private static string Join(IEnumerable<string> tags) => string.Join(", ", tags.Select(Quote));

    private void ChangeUsername_Changed(object sender, RoutedEventArgs e)
    {
        UsernameBox.IsEnabled = ChangeUsername.IsChecked == true;
        UiAssist.SetPlaceholder(UsernameBox, UsernameBox.IsEnabled ? "Empty removes the username" : "Keep current");
        if (UsernameBox.IsEnabled && IsLoaded) UsernameBox.Focus();
    }

    /// <summary>Tags typed with commas or semicolons; blanks are ignored.</summary>
    internal static string[] SplitTags(string text) =>
        text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private void Review_Click(object sender, RoutedEventArgs e)
    {
        ShowProblem(null, null);
        foreach (var field in new[] { AddTagsField, RemoveTagsField })
        {
            if (field.Commit()) continue;
            _pages.GoTo(field.Input);
            return;
        }
        var add = AddTagsField.Tags.ToArray();
        var remove = RemoveTagsField.Tags.ToArray();
        if (add.Any(tag => remove.Contains(tag, ProfileTags.Comparer)))
        {
            ShowProblem("A tag can't be added and removed in the same change.", RemoveTagsField.Input);
            return;
        }
        var group = GroupBox.Text.Trim();
        var edit = new BulkProfileEdit
        {
            Group = group.Length == 0 ? null : group,
            Username = ChangeUsername.IsChecked == true ? UsernameBox.Text.Trim() : null,
            AddTags = add,
            RemoveTags = remove,
            Resources = _resources
                .Where(item => item.Box.SelectedItem is BulkResourceChoice { Value: not null })
                .ToDictionary(item => item.Resource, item => ((BulkResourceChoice)item.Box.SelectedItem).Value!.Value)
        };
        if (edit.IsEmpty)
        {
            ShowProblem("Change at least one value, or choose Cancel.", GroupBox);
            return;
        }
        Edit = edit;
        DialogResult = true;
    }

    private void ShowProblem(string? message, Control? field)
    {
        EditProblem.Text = message ?? "";
        if (message is null || field is null) return;
        _pages.GoTo(field);
        UIElementAutomationPeer.CreatePeerForElement(EditProblem)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
