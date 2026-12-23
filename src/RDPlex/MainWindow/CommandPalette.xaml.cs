using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using ItemsControl = System.Windows.Controls.ItemsControl;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ListBoxItem = System.Windows.Controls.ListBoxItem;
using Point = System.Windows.Point;

namespace RDCM;

/// <summary>
/// Keyboard-first launcher for connections, open sessions, and commands. Focus stays in the search box;
/// the arrow keys move the selection and Enter runs it. The chosen item runs after the palette has closed,
/// so any dialog it opens is owned by the main window.
/// </summary>
public partial class CommandPalette : Window
{
    private const int PageSize = 8;
    private readonly IReadOnlyList<PaletteItem> _candidates;
    private readonly int _connectionCount;
    private readonly Func<IReadOnlyList<PaletteSession>>? _readSessions;
    private readonly ObservableCollection<SessionPaletteRow> _sessionRows = [];
    private IReadOnlyList<PaletteSession> _sessions = [];
    private string _normalQuery = "";
    private bool _sessionsMode;
    private readonly string? _actionsFor;
    private bool _actionsMode;
    private bool _changingMode;
    private bool _refreshPending;
    private bool _closing;
    private (int Reconnecting, int Failed) _attentionCounts;

    public CommandPalette(IReadOnlyList<PaletteItem> candidates, int connectionCount, string initialText = "")
        : this(candidates, connectionCount, initialText, null)
    {
    }

    internal CommandPalette(IReadOnlyList<PaletteItem> candidates, int connectionCount, string initialText,
        Func<IReadOnlyList<PaletteSession>>? readSessions, string? actionsFor = null)
    {
        InitializeComponent();
        ThemeManager.TrackWindow(this);
        _candidates = candidates;
        _connectionCount = connectionCount;
        _readSessions = readSessions;
        SessionsModeButton.Visibility = readSessions is null ? Visibility.Collapsed : Visibility.Visible;
        if (actionsFor is not null && candidates.Any(item => item.IsContextAction))
        {
            _actionsFor = actionsFor;
            ActionsModeButton.Visibility = Visibility.Visible;
            AutomationProperties.SetName(ActionsModeButton, $"Actions for {actionsFor}");
            ActionsModeButton.ToolTip = $"Show only the actions for {actionsFor}";
        }
        StateFilter.ItemsSource = Enum.GetValues<SessionPaletteFilter>();
        StateFilter.SelectedItem = SessionPaletteFilter.All;
        StateFilter.SelectionChanged += (_, _) => UpdateSessions(announce: true);
        if (IsLargeText)
        {
            ShowPrompt("");
            KeyboardHint.Visibility = Visibility.Collapsed;
        }
        QueryBox.Text = initialText;
        QueryBox.CaretIndex = initialText.Length;
        QueryBox.TextChanged += (_, _) =>
        {
            if (_changingMode) return;
            if (_sessionsMode) UpdateSessions(announce: true);
            else UpdateResults();
        };
        QueryBox.PreviewKeyDown += QueryBox_PreviewKeyDown;
        ResultsList.PreviewKeyDown += ResultsList_PreviewKeyDown;
        PreviewKeyDown += Palette_PreviewKeyDown;
        Deactivated += (_, _) => CloseOnce();
        Loaded += (_, _) => QueryBox.Focus();
        UpdateResults();
    }

    /// <summary>With very large text a row leaves out its kind, which its icon tells too, so that its name has the room.</summary>
    public bool IsLargeText { get; } = TextScale.IsLarge;

    /// <summary>The item to run, available after the palette closes.</summary>
    public PaletteItem? ChosenItem { get; private set; }
    internal Guid? ChosenSessionId { get; private set; }

    /// <summary>Anchors the palette near the top centre of the owner's client area, like other Windows launchers.</summary>
    public void PlaceOver(FrameworkElement anchor)
    {
        if (PresentationSource.FromVisual(anchor) is not HwndSource source ||
            MonitorLayout.GetWorkAreaForWindow(source.Handle) is not { } monitor)
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            return;
        }

        Width = Math.Min(Width * TextScale.WindowFactor, Math.Max(360, anchor.ActualWidth - 48));
        MaxWidth = monitor.Dpi.ToLogical(monitor.WorkArea.Width);
        MaxHeight = monitor.Dpi.ToLogical(monitor.WorkArea.Height);
        var topCenter = anchor.PointToScreen(new Point(anchor.ActualWidth / 2, 8));

        // It stays centred there while its list grows and shrinks.
        WindowPlacer.Track(this, size => new((int)Math.Round(topCenter.X) - size.Width / 2, (int)Math.Round(topCenter.Y)), keepPosition: true);
    }

    private void UpdateResults()
    {
        var results = CommandPaletteSearch.Filter(QueryBox.Text, _candidates, out var searchError, _actionsMode);
        ResultsList.ItemsSource = results;
        ResultsList.SelectedIndex = results.Count > 0 ? 0 : -1;
        if (results.Count > 0)
        {
            ResultsList.ScrollIntoView(results[0]);
        }

        var text = QueryBox.Text.Trim();
        var commandsOnly = text.StartsWith(CommandPaletteSearch.CommandPrefix, StringComparison.Ordinal);
        NoResultsText.Visibility = results.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ResultsList.Visibility = results.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        NoResultsText.Text = searchError ?? (_actionsMode ? "No matching actions."
            : commandsOnly ? "No matching commands."
            : SearchQuery.Parse(text).Hint ?? "No matching connections, sessions, saved views, or commands.");
        ResultCountText.Text = _actionsMode
            ? $"Actions for {_actionsFor}: {results.Count} action{(results.Count == 1 ? "" : "s")}"
            : text.Length == 0
            ? $"Type to search {_connectionCount} connection{(_connectionCount == 1 ? "" : "s")}"
            : results.Count == CommandPaletteSearch.MaxResults
                ? $"Top {results.Count} results"
                : $"{results.Count} result{(results.Count == 1 ? "" : "s")}";
        // WPF does not raise live-region events by itself.
        UIElementAutomationPeer.CreatePeerForElement(searchError is null ? ResultCountText : NoResultsText)?
            .RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    /// <summary>Switches to Sessions mode, as the Sessions button does; used by the tab overflow list (B19).</summary>
    internal void ShowSessions()
    {
        if (!_sessionsMode && _readSessions is not null)
        {
            SessionsMode_Click(this, new RoutedEventArgs());
        }
    }

    /// <summary>C8: lists only the current item's actions, or all results again; the result count announces the mode.</summary>
    private void ActionsMode_Click(object sender, RoutedEventArgs e)
    {
        if (_actionsFor is null) return;
        if (_sessionsMode)
        {
            // Leaving Sessions applies the mode and updates the results once, so it's announced once.
            _actionsMode = true;
            SessionsMode_Click(sender, e);
            return;
        }
        SetActionsMode(!_actionsMode);
        UpdateResults();
        QueryBox.Focus();
    }

    /// <summary>What the empty field says. Its accessible name always has all of it.</summary>
    private void ShowPrompt(string words) => UiAssist.SetPlaceholder(QueryBox, IsLargeText ? "Search" : words);

    private void SetActionsMode(bool on)
    {
        _actionsMode = on;
        if (_actionsFor is not null)
        {
            ActionsModeButton.Content = on ? "All results" : "Actions";
            AutomationProperties.SetName(ActionsModeButton, on ? "All results" : $"Actions for {_actionsFor}");
            ActionsModeButton.ToolTip = on ? "Show all results again" : $"Show only the actions for {_actionsFor}";
        }
        KeyboardHint.Text = on ? "↑↓ Select  ·  Enter Run  ·  Esc Close" : "↑↓ Select  ·  Enter Run  ·  Esc Close  ·  > Commands only";
        ShowPrompt(on ? $"Search actions for {_actionsFor}" : "Search connections, sessions and commands");
        AutomationProperties.SetName(QueryBox, on ? $"Search actions for {_actionsFor}" : "Search connections, open sessions and commands");
        AutomationProperties.SetHelpText(QueryBox, on
            ? "Type to filter these actions. Use the arrow keys to choose one and Enter to run it."
            : "Type to filter. Start with > to show commands only. Use the arrow keys to choose a result and Enter to run it.");
    }

    private void SessionsMode_Click(object sender, RoutedEventArgs e)
    {
        if (_readSessions is null) return;
        if (!_sessionsMode && _actionsMode) SetActionsMode(false);

        _changingMode = true;
        _sessionsMode = !_sessionsMode;
        SessionFilters.Visibility = _sessionsMode ? Visibility.Visible : Visibility.Collapsed;
        ResultCountText.Visibility = _sessionsMode ? Visibility.Collapsed : Visibility.Visible;
        SessionsModeButton.Content = _sessionsMode ? "All results" : "Sessions";
        KeyboardHint.Text = _sessionsMode ? "↑↓ Select  ·  Enter Open tab  ·  Esc Close" :
            "↑↓ Select  ·  Enter Run  ·  Esc Close  ·  > Commands only";
        ResultsList.ItemContainerStyle = (Style)FindResource(_sessionsMode ? "SessionPaletteResult" : "PaletteResult");
        AutomationProperties.SetName(ResultsList, _sessionsMode ? "Open sessions" : "Results");

        if (_sessionsMode)
        {
            _normalQuery = QueryBox.Text;
            QueryBox.Clear();
            ShowPrompt("Search open sessions");
            AutomationProperties.SetName(QueryBox, "Search open sessions");
            AutomationProperties.SetHelpText(QueryBox, "Type to filter. Use the arrow keys to focus a result and Enter to open its tab.");
            StateFilter.SelectedItem = SessionPaletteFilter.All;
            ResultsList.ItemsSource = _sessionRows;
            _sessions = _readSessions();
            UpdateSessions(announce: true, announceSummary: true);
        }
        else
        {
            QueryBox.Text = _normalQuery;
            QueryBox.CaretIndex = QueryBox.Text.Length;
            SetActionsMode(_actionsMode);
            _sessions = [];
            UpdateResults();
            _sessionRows.Clear();
        }
        _changingMode = false;
        QueryBox.Focus();
    }

    /// <summary>Coalesces accepted tab updates and does no projection work in normal Go to….</summary>
    internal void RefreshSessions()
    {
        if (!_sessionsMode || _closing || _refreshPending) return;

        _refreshPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _refreshPending = false;
            if (_sessionsMode && !_closing && IsLoaded)
            {
                _sessions = _readSessions!();
                UpdateSessions(announce: false);
            }
        });
    }

    private void UpdateSessions(bool announce, bool announceSummary = false)
    {
        if (!_sessionsMode || (_changingMode && !announceSummary)) return;

        var filter = StateFilter.SelectedItem is SessionPaletteFilter selectedFilter ? selectedFilter : SessionPaletteFilter.All;
        var query = QueryBox.Text.Trim();
        var matching = _sessions.Where(session => session.Matches(filter, query)).ToList();
        var matchesById = matching.Select(session => session.Id).ToHashSet();
        var selected = ResultsList.SelectedItem as SessionPaletteRow;
        var focused = SessionRowAt(Keyboard.FocusedElement as DependencyObject);
        var oldState = focused?.Session.StateLabel;
        var losesFocus = focused is not null && !matchesById.Contains(focused.Session.Id);
        var losesSelection = selected is not null && !matchesById.Contains(selected.Session.Id);
        if (losesFocus) QueryBox.Focus();
        if (losesSelection || losesFocus)
        {
            ResultsList.SelectedIndex = -1;
        }

        UpdateSessionRows(matching, matchesById);
        var noMatches = matching.Count == 0;
        NoResultsText.Visibility = noMatches ? Visibility.Visible : Visibility.Collapsed;
        ResultsList.Visibility = noMatches ? Visibility.Collapsed : Visibility.Visible;
        NoResultsText.Text = _sessions.Count == 0 ? "No open sessions." : "No matching sessions.";
        var reconnecting = _sessions.Count(s => s.Group == SessionPaletteFilter.Reconnecting);
        var waiting = _sessions.Count(s => s.Group == SessionPaletteFilter.Waiting);
        var failed = _sessions.Count(s => s.Group == SessionPaletteFilter.Failed);
        var attentionChanged = _attentionCounts != (reconnecting, failed);
        _attentionCounts = (reconnecting, failed);
        SessionCountsText.Text = $"{_sessions.Count} open · {_sessions.Count(s => s.Group == SessionPaletteFilter.Connected)} connected · " +
            $"{reconnecting} reconnecting" + (waiting > 0 ? $" · {waiting} waiting" : "") + $" · {failed} failed";
        var filterName = filter == SessionPaletteFilter.All ? "All states" : filter.ToString();
        var count = $"{matching.Count} session{(matching.Count == 1 ? "" : "s")}";
        var matchText = $"{filterName} · {count}";
        var countChanged = SessionMatchesText.Text != matchText;
        SessionMatchesText.Text = matchText;

        var updated = focused is null ? null : _sessions.FirstOrDefault(session => session.Id == focused.Session.Id);
        var announcement = $"{filterName}, {count}";
        if (announceSummary)
        {
            announcement = SessionCountsText.Text.Replace(" · ", ", ") + ". " + announcement;
        }
        else if (updated is not null && updated.StateLabel != oldState)
        {
            announcement = $"{updated.Name}, {updated.StateLabel.Replace(" · ", ", ")}. {announcement}";
            announce = true;
        }
        else if (losesFocus)
        {
            announcement = $"Selection cleared. {announcement}";
            announce = true;
        }
        else if (filter == SessionPaletteFilter.All && attentionChanged)
        {
            announcement = $"{reconnecting} reconnecting, {failed} failed. {announcement}";
            announce = true;
        }
        AutomationProperties.SetName(SessionMatchesText, announcement);
        if (announce || (countChanged && filter != SessionPaletteFilter.All))
        {
            UIElementAutomationPeer.CreatePeerForElement(SessionMatchesText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private void UpdateSessionRows(IReadOnlyList<PaletteSession> matching, HashSet<Guid> matchesById)
    {
        for (var i = _sessionRows.Count - 1; i >= 0; i--)
        {
            if (!matchesById.Contains(_sessionRows[i].Session.Id)) _sessionRows.RemoveAt(i);
        }
        for (var i = 0; i < matching.Count; i++)
        {
            var session = matching[i];
            if (i == _sessionRows.Count)
            {
                _sessionRows.Add(new(session));
            }
            else if (_sessionRows[i].Session.Id == session.Id)
            {
                _sessionRows[i].Update(session);
            }
            else
            {
                // Keep the realized item and its automation peer when its tab moves.
                var existing = _sessionRows.FirstOrDefault(row => row.Session.Id == session.Id);
                if (existing is null) _sessionRows.Insert(i, new(session));
                else
                {
                    _sessionRows.Move(_sessionRows.IndexOf(existing), i);
                    existing.Update(session);
                }
            }
        }
    }

    private void Palette_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if ((e.Key == Key.Escape && !StateFilter.IsDropDownOpen) ||
            (e.Key == Key.P && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
        {
            CloseOnce();
            e.Handled = true;
        }
    }

    private void ResultsList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_sessionsMode && e.Key == Key.Enter)
        {
            Run(SessionRowAt(e.OriginalSource as DependencyObject) ?? ResultsList.SelectedItem);
            e.Handled = true;
        }
    }

    private SessionPaletteRow? SessionRowAt(DependencyObject? source) =>
        source is not null && ItemsControl.ContainerFromElement(ResultsList, source) is ListBoxItem item
            ? item.DataContext as SessionPaletteRow : null;

    private void QueryBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var count = ResultsList.Items.Count;
        switch (e.Key)
        {
            case Key.Enter:
                Run(ResultsList.SelectedItem);
                break;
            case Key.Down when count > 0:
                MoveSelection(1);
                break;
            case Key.Up when count > 0:
                MoveSelection(-1);
                break;
            case Key.PageDown when count > 0:
                MoveSelection(PageSize);
                break;
            case Key.PageUp when count > 0:
                MoveSelection(-PageSize);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void MoveSelection(int delta)
    {
        var index = ResultsList.SelectedIndex == -1 && delta < 0 ? ResultsList.Items.Count - 1 :
            Math.Clamp(ResultsList.SelectedIndex + delta, 0, ResultsList.Items.Count - 1);
        ResultsList.SelectedIndex = index;
        ResultsList.ScrollIntoView(ResultsList.Items[index]);
        if (_sessionsMode)
        {
            ResultsList.UpdateLayout();
            (ResultsList.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem)?.Focus();
        }
    }

    private void ResultItem_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: { } item })
        {
            Run(item);
            e.Handled = true;
        }
    }

    private void Run(object? item)
    {
        if (_closing) return;

        if (_sessionsMode && item is SessionPaletteRow { CanActivate: true } row && _sessionRows.Contains(row))
        {
            ChosenSessionId = row.Session.Id;
        }
        else if (!_sessionsMode && item is PaletteItem result)
        {
            ChosenItem = result;
        }
        else
        {
            return;
        }
        CloseOnce();
    }

    private void CloseOnce()
    {
        if (_closing)
        {
            return;
        }
        _closing = true;
        // Closing from inside Deactivated or a key handler is deferred so WPF finishes the current input first.
        Dispatcher.BeginInvoke(Close);
    }
}
