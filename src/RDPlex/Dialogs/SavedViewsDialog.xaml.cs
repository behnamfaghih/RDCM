using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace RDCM;

public partial class SavedViewsDialog : Window
{
    private readonly SavedViewStore _store;
    private readonly SavedView _current;
    private readonly string[] _groups;
    private readonly string[] _tags;
    private readonly List<Guid> _pinned;

    public IReadOnlyList<SavedView> Views { get; private set; }
    /// <summary>A16: the views pinned to the sidebar, in the order pinned, after any changes made here.</summary>
    public IReadOnlyList<Guid> PinnedViews => _pinned;
    public SavedView? ChosenView { get; private set; }
    private SavedView? Selected => SavedViewsList.SelectedItem as SavedView;

    public SavedViewsDialog(SavedViewStore store, IReadOnlyList<SavedView> views, string search, ConnectionListMode mode,
        Guid? selected, string[] groups, string[] tags, IReadOnlyList<Guid> pinned)
    {
        _store = store;
        Views = views;
        _pinned = [.. pinned];
        _current = new(Guid.NewGuid(), "", search, mode);
        _groups = groups;
        _tags = tags;
        InitializeComponent();
        if (TextScale.Factor > TextScale.Large)
        {
            // The words need the room; without the icons the four actions still fit one row.
            foreach (DependencyObject action in ViewActions.Children) UiAssist.SetIcon(action, null);
        }
        ThemeManager.TrackWindow(this);
        WindowPlacer.TrackDialog(this);
        UpdateList(selected);
        Loaded += (_, _) => FocusSelection();
    }

    private void Open_Click(object sender, RoutedEventArgs e) => Open();

    private void List_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        Open();
        e.Handled = true;
    }

    private void Open()
    {
        if (Selected is not { } view) return;
        ChosenView = view;
        DialogResult = true;
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } view) return;
        if (_pinned.Remove(view.Id))
            Announce($"“{view.Name}” is no longer pinned to the sidebar.");
        else if (_pinned.Count < AppSettings.MaxPinnedViews)
        {
            _pinned.Add(view.Id);
            Announce($"“{view.Name}” is pinned to the sidebar.");
        }
        UpdateButtons();
    }

    private void Announce(string message)
    {
        SavedViewsStatus.Text = message;
        UIElementAutomationPeer.FromElement(SavedViewsStatus)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void New_Click(object sender, RoutedEventArgs e) => Edit("Save current view", _current with { Id = Guid.NewGuid() });
    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { } view) Edit("Edit saved view", view);
    }

    private void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } view) return;
        var length = Math.Min(view.Name.Length, 60);
        if (char.IsHighSurrogate(view.Name[length - 1])) length--;
        var name = ProfileValidation.CopyName(view.Name[..length], Views.Select(item => item.Name));
        Edit("Duplicate saved view", view with { Id = Guid.NewGuid(), Name = name });
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } view) return;
        var confirm = new ChoiceDialog("Delete saved view", $"Delete “{view.Name}”? Your connection profiles are kept.",
            [new("Delete view", "Remove this saved view"), new("Cancel", "Keep this saved view", true, true)]) { Owner = this };
        if (confirm.ShowDialog() == true && confirm.SelectedChoice == 0)
            Save(Views.Where(item => item.Id != view.Id).ToArray(), null);
    }

    private void Edit(string title, SavedView view)
    {
        var editor = new SavedViewEditorDialog(title, view, Views, _groups, _tags) { Owner = this };
        if (editor.ShowDialog() == true && editor.Result is { } result)
            Save(Views.Where(item => item.Id != result.Id).Append(result).ToArray(), result.Id);
    }

    private void Save(IReadOnlyList<SavedView> views, Guid? selected)
    {
        try { _store.Save(views); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            ChoiceDialog.ShowMessage(this, "Saved views could not be saved", StoreError(exception), ChoiceDialogKind.Warning);
            return;
        }
        Views = views.OrderBy(view => view.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        UpdateList(selected);
        FocusSelection();
    }

    internal static string StoreError(Exception exception) => exception is InvalidDataException or NotSupportedException
        ? exception.Message : "Check access to the local saved views file and try again.";

    private void FocusSelection()
    {
        if (Selected is not { } view)
        {
            SaveCurrentButton.Focus();
            return;
        }
        SavedViewsList.ScrollIntoView(view);
        SavedViewsList.UpdateLayout();
        if (SavedViewsList.ItemContainerGenerator.ContainerFromItem(view) is ListBoxItem row) row.Focus();
        else SavedViewsList.Focus();
    }

    private void UpdateList(Guid? selected)
    {
        SavedViewsList.ItemsSource = Views;
        // A deleted view's pin goes with it.
        _pinned.RemoveAll(id => Views.All(view => view.Id != id));
        SavedViewsList.SelectedItem = Views.FirstOrDefault(item => item.Id == selected) ?? Views.FirstOrDefault();
        SavedViewsStatus.Text = _store.RecoveredFromBackup ? "Saved views were recovered from the backup."
            : Views.Count == 0 ? "No saved views. Save your current search and connection list to use them again."
            : $"{Views.Count} saved {(Views.Count == 1 ? "view" : "views")}";
        UIElementAutomationPeer.FromElement(SavedViewsStatus)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        UpdateButtons();
    }

    private void Selection_Changed(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void UpdateButtons()
    {
        if (OpenViewButton is null) return;
        var selection = Selected;
        OpenViewButton.IsEnabled = EditViewButton.IsEnabled = DeleteViewButton.IsEnabled = selection is not null;
        SaveCurrentButton.IsEnabled = Views.Count < SavedViewStore.MaxViews;
        DuplicateViewButton.IsEnabled = selection is not null && SaveCurrentButton.IsEnabled;
        var pinned = selection is not null && _pinned.Contains(selection.Id);
        var full = !pinned && _pinned.Count >= AppSettings.MaxPinnedViews;
        PinViewButton.Content = pinned ? "Un_pin from sidebar" : "_Pin to sidebar";
        PinViewButton.IsEnabled = selection is not null && !full;
        var limit = full ? $"Up to {AppSettings.MaxPinnedViews} views can be pinned. Unpin one first." : null;
        PinViewButton.ToolTip = limit;
        AutomationProperties.SetHelpText(PinViewButton, limit ?? "");
        ViewDetails.Visibility = selection is null ? Visibility.Collapsed : Visibility.Visible;
        ViewDetailsName.Text = selection?.Name;
        ViewDetailsName.ToolTip = selection?.Name;
        ViewRows.ItemsSource = selection is null ? null : new DetailRow[]
        {
            new("Search and filters", selection.Search.Length > 0 ? selection.Search : "None"),
            new("List", selection.ListLabel),
            new("Order", selection.SortLabel),
            new("Sidebar", pinned ? "Pinned" : "Not pinned")
        };
    }
}
