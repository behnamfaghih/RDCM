using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using RadioButton = System.Windows.Controls.RadioButton;

namespace RDCM;

/// <summary>Commands the shared workspace tab template raises; the main window handles them.</summary>
public static class WorkspaceTabCommands
{
    /// <summary>B19: lists every open session, with its state, in Go to… Sessions.</summary>
    public static readonly RoutedUICommand ShowAllSessions = new("All open sessions", nameof(ShowAllSessions), typeof(WorkspaceTabCommands));

    /// <summary>The + after the last tab.</summary>
    public static readonly RoutedUICommand QuickConnect = new("Quick Connect", nameof(QuickConnect), typeof(WorkspaceTabCommands));
}

/// <summary>
/// The command bar's menus (C2), the tab overflow list (B19), sidebar section counts and the status action (C7).
/// Menu items carry a registry command id in Tag, so the bar, Go to… and the keyboard run the same command.
/// </summary>
public partial class MainWindow
{
    private const string CheckGlyph = "";
    private Action? _statusAction;
    private string? _statusActionMessage;

    private void InitializeCommandBar()
    {
        // The strip's buttons run registry commands, so they share Go to…'s availability.
        Bind(WorkspaceTabCommands.ShowAllSessions, "session.list");
        Bind(WorkspaceTabCommands.QuickConnect, "connection.quick");

        void Bind(ICommand routed, string id) => CommandBindings.Add(new CommandBinding(routed,
            (_, e) =>
            {
                var command = _commands.Get(id);
                if (command.CanExecute())
                {
                    command.Execute();
                }
                e.Handled = true;
            },
            (_, e) => { e.CanExecute = _commands.Get(id).CanExecute(); e.Handled = true; }));
    }

    private void ShowSessionList() => ShowCommandPalette(sessions: true);

    /// <summary>Opens the button's menu below it. Shift+F10 and the context key open the same menu.</summary>
    private void CommandMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button)
        {
            return;
        }
        UpdateCommandMenu(menu);
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void CommandMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu menu)
        {
            UpdateCommandMenu(menu);
        }
    }

    /// <summary>Availability, shortcuts and check marks come from the registry each time a menu opens.</summary>
    internal void UpdateCommandMenu(ContextMenu menu)
    {
        var lastBackup = LastBackupText.For(_settings.LastBackupAt, DateTime.Now);
        UiAssist.SetDetail(WorkspaceBackupMenuItem, lastBackup);
        AutomationProperties.SetHelpText(WorkspaceBackupMenuItem, lastBackup);
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (item.Tag is not string id)
            {
                continue;
            }
            var command = _commands.Get(id);
            item.InputGestureText = command.Shortcut?.ToString() ?? "";
            if (id.StartsWith("view.appearance.", StringComparison.Ordinal))
            {
                SetMenuCheck(item, !command.CanExecute());
                item.IsEnabled = true;
            }
            else if (id == "view.compact")
            {
                SetMenuCheck(item, IsCompactList);
                item.IsEnabled = command.CanExecute();
            }
            else
            {
                item.IsEnabled = command.CanExecute();
            }
        }
    }

    private static void SetMenuCheck(MenuItem item, bool isChecked)
    {
        // The menu template draws icons, not check boxes, so the check is the icon; IsChecked gives UI Automation its toggle state.
        item.IsCheckable = true;
        item.IsChecked = isChecked;
        UiAssist.SetIcon(item, isChecked ? CheckGlyph : null);
    }

    private void CommandMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string id })
        {
            return;
        }
        var command = _commands.Get(id);
        if (command.CanExecute())
        {
            command.Execute();
        }
        e.Handled = true;
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        _commands.Get("view.settings").Execute();
        e.Handled = true;
    }

    /// <summary>
    /// C5: Settings runs the same registry commands as Go to… and the sidebar toggle, so preferences are applied
    /// and saved exactly as before.
    /// </summary>
    private void ShowSettings()
    {
        var dialog = new SettingsDialog(_settings.Appearance, IsCompactList,
            appearance =>
            {
                var command = _commands.Get($"view.appearance.{appearance.ToLowerInvariant()}");
                if (command.CanExecute()) command.Execute();
            },
            compact =>
            {
                if (compact != IsCompactList) CompactListToggle.IsChecked = compact;
            },
            owner => new ShortcutReferenceDialog(_commands.Commands) { Owner = owner }.ShowDialog(),
            _settings.DiagnosticLogEnabled, SetDiagnosticLog, OpenDiagnosticsFolder,
            _settings.ConfirmProductionConnections,
            SetConfirmProductionConnections,
            _settings.ReopenSessionsAtStartup,
            IsDemo ? null : SetReopenSessions,
            _settings.ArrowKeysLeaveSession,
            SetArrowKeysLeaveSession)
        {
            Owner = DialogOwner
        };
        dialog.ShowDialog();
    }

    /// <summary>A15: turns the Production confirmation on or off and saves preferences at once.</summary>
    private void SetConfirmProductionConnections(bool confirm)
    {
        if (_settings.ConfirmProductionConnections == confirm)
        {
            return;
        }
        _settings.ConfirmProductionConnections = confirm;
        SavePreferences(confirm ? "RDPlex will ask before connecting to Production" : "RDPlex won't ask before connecting to Production");
    }

    /// <summary>B11: turns reopening the last sessions at startup on or off and saves preferences at once.</summary>
    private void SetReopenSessions(bool reopen)
    {
        if (_settings.ReopenSessionsAtStartup == reopen)
        {
            return;
        }
        _settings.ReopenSessionsAtStartup = reopen;
        // Turned off, nothing about open tabs is kept; turned on, the tabs open when RDCM closes are recorded then.
        if (!reopen) _settings.LastSessions = null;
        SavePreferences(reopen ? "RDPlex will reopen your sessions when it next starts" : "RDPlex won't reopen sessions when it starts");
    }

    /// <summary>O1: whether Ctrl+Alt+arrow keys leave a session, from the next time one connects. Saves preferences at once.</summary>
    private void SetArrowKeysLeaveSession(bool leave)
    {
        if (_settings.ArrowKeysLeaveSession == leave)
        {
            return;
        }
        _settings.ArrowKeysLeaveSession = leave;
        SavePreferences(leave ? "Ctrl+Alt+arrow keys will leave a session, from the next time it connects"
            : "Ctrl+Alt+arrow keys will go to the remote computer, from the next time a session connects");
    }

    private void SetAppearance(string appearance)
    {
        _settings.Appearance = appearance;
        ThemeManager.Apply(appearance);
        FollowTextSize();
    }

    /// <summary>C7: each sidebar section shows how many saved connections it holds, whatever the search.</summary>
    private void UpdateSectionCounts()
    {
        if (ShowAllButton is null)
        {
            return;
        }
        SetSectionCount(ShowAllButton, _onHome ? "All connections" : "All", Profiles.Count);
        SetSectionCount(ShowFavoritesButton, "Favourites", Profiles.Count(profile => _favoriteIds.Contains(profile.Id)));
        SetSectionCount(ShowRecentButton, "Recent", Profiles.Count(profile => _recentRanks.ContainsKey(profile.Id)));
    }

    private void SetSectionCount(RadioButton section, string label, int count)
    {
        section.Content = _onHome ? label : $"{label} · {count}";
        UiAssist.SetDetail(section, $"{count}");
        // Voice control finds it by its word; the number is told apart, once.
        AutomationProperties.SetName(section, ReferenceEquals(section, ShowAllButton) ? "All connections" : label);
        AutomationProperties.SetHelpText(section, $"{count} connection{(count == 1 ? "" : "s")}");
    }

    /// <summary>
    /// Shows a status message with one action. The action disappears when another message replaces this one,
    /// so it never runs against a message the user can no longer see.
    /// </summary>
    private void SetStatus(string message, string actionLabel, string actionName, Action action)
    {
        StatusText.Text = message;
        _statusActionMessage = StatusText.Text;
        _statusAction = action;
        StatusActionButton.Content = actionLabel;
        AutomationProperties.SetName(StatusActionButton, actionName);
        StatusActionButton.ToolTip = actionName;
        StatusActionButton.Visibility = Visibility.Visible;
    }

    private void ClearStatusActionIfReplaced()
    {
        if (_statusAction is not null && !string.Equals(StatusText.Text, _statusActionMessage, StringComparison.Ordinal))
        {
            ClearStatusAction();
        }
    }

    private void ClearStatusAction()
    {
        var hadFocus = StatusActionButton.IsKeyboardFocusWithin;
        _statusAction = null;
        _statusActionMessage = null;
        StatusActionButton.Visibility = Visibility.Collapsed;
        if (hadFocus && ProfileSidebar.Visibility == Visibility.Visible)
        {
            SearchBox.Focus();
        }
    }

    private void StatusAction_Click(object sender, RoutedEventArgs e)
    {
        var action = _statusAction;
        _statusAction = null;
        _statusActionMessage = null;
        StatusActionButton.Visibility = Visibility.Collapsed;
        action?.Invoke();
    }

    /// <summary>A failure or interruption in a background tab, with Show tab as its action.</summary>
    private void ShowBackgroundSessionStatus(WorkspaceTab tab, string message)
    {
        // A temporary tab's name is its endpoint, so the message, tooltip and live region use the private label too.
        var sessionId = tab.Identity.SessionId;
        var label = SessionLabel(tab);
        if (tab.SeparateWindow is not null)
        {
            SetStatus($"{label} (own window): {message}", "Show window", $"Show window: {label}", () => ShowSeparateWindow(tab));
            return;
        }
        SetStatus($"{label} (background tab): {message}", "Show tab", $"Show tab: {label}",
            () => ActivatePaletteSession(sessionId));
    }
}
