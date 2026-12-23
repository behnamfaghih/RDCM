using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;

namespace RDCM;

/// <summary>
/// B16: a session in a window of its own. The tab stays in the strip, in the same place, with a placeholder that brings the
/// window forward or moves the session back; the session's view (toolbar, environment label and remote desktop) moves into
/// the window and back without a reconnect. Closing the window closes the tab, with the tab's rules. Startup reopens tabs,
/// not windows.
/// </summary>
public partial class MainWindow
{
    private const double SeparateWindowOffset = 48;
    // Enough for a session that couldn't connect: what happened and every way on, without scrolling.
    private const double SeparateWindowMinWidth = 760;
    private const double SeparateWindowMinHeight = 640;

    /// <summary>Whether the session's view is on screen: in its own window, or in the selected tab.</summary>
    private bool IsShown(WorkspaceTab tab) =>
        tab.SeparateWindow is not null || ReferenceEquals(WorkspaceTabs.SelectedItem, tab.Container);

    /// <summary>The window that shows the session's view.</summary>
    private Window HostWindow(WorkspaceTab tab) => (Window?)tab.SeparateWindow ?? this;

    /// <summary>The window a dialog opens over: the session window the user is working in, or this one.</summary>
    private Window DialogOwner => (Window?)Tabs.FirstOrDefault(tab => tab.SeparateWindow is { IsActive: true })?.SeparateWindow ?? this;

    /// <summary>Where a session's own window opens, in physical pixels: a step down and right from this window.</summary>
    private System.Drawing.Point SeparateWindowPosition()
    {
        var bounds = MonitorLayout.GetBounds(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        var step = new Dpi((int)Math.Round(System.Windows.Media.VisualTreeHelper.GetDpi(this).PixelsPerInchX)).ToPhysical(SeparateWindowOffset);
        return new(bounds.Left + step, bounds.Top + step);
    }

    /// <summary>Why the session can't move to a window of its own now, or null when it can.</summary>
    private static string? SeparateWindowUnavailableReason(WorkspaceTab tab) =>
        MoveUnavailableReason(tab) ?? (tab.View is null ? "This session has no view to move." : null);

    /// <summary>
    /// Why the session can't move between windows now. The Windows Security dialog and the full-screen window belong to the
    /// window that shows the session, so it stays until they close.
    /// </summary>
    private static string? MoveUnavailableReason(WorkspaceTab tab) =>
        tab.PendingClose ? "This tab is closing."
        : tab.Session?.IsNativeDialogOpen == true ? "Finish the Windows Security window first."
        : tab.FullScreenTarget?.IsFullScreen == true ? "Leave full screen first."
        : null;

    private void MoveToSeparateWindow(WorkspaceTab tab)
    {
        if (tab.SeparateWindow is not null)
        {
            ShowSeparateWindow(tab);
            return;
        }
        if (!Tabs.Contains(tab) || tab.View is not { } view)
        {
            return;
        }
        if (SeparateWindowUnavailableReason(tab) is { } reason)
        {
            StatusText.Text = $"{SessionLabel(tab)}: {reason}";
            return;
        }
        // An inactive main window restores its last focused element when activated again; that must not be in the moved view
        // (only a selected tab's view is in the window).
        if (ReferenceEquals(WorkspaceTabs.SelectedItem, tab.Container))
        {
            System.Windows.Input.FocusManager.SetFocusedElement(this, tab.Container);
        }
        tab.Container.Content = CreateSeparatePlaceholder(tab);
        // As large as the page it leaves, without the tabs and the connection list, so the remote desktop keeps about the size it had.
        var page = (FrameworkElement)WorkspaceTabs.Template.FindName("PART_SelectedContentHost", WorkspaceTabs);
        var window = new SessionWindow(view, SessionLabel(tab), Icon)
        {
            Width = Math.Max(page.ActualWidth, SeparateWindowMinWidth * TextScale.WindowFactor),
            Height = Math.Max(page.ActualHeight, SeparateWindowMinHeight * TextScale.WindowFactor) + SystemParameters.WindowCaptionHeight
        };
        WindowPlacer.Track(window, _ => SeparateWindowPosition());
        window.CloseRequested += () => CloseTab(tab, confirm: true);
        tab.SeparateWindow = window;
        view.MoveBackButton.Visibility = Visibility.Visible;
        window.Show();
        window.Activate();
        FocusAfterMove(tab, view);
        StatusText.Text = $"{SessionLabel(tab)} is in its own window";
        AppLog.Information($"Session {tab.Identity.SessionId}: moved to its own window.");
    }

    private void MoveBackToTabs(WorkspaceTab tab)
    {
        if (tab.SeparateWindow is not { } window)
        {
            return;
        }
        if (MoveUnavailableReason(tab) is { } reason)
        {
            StatusText.Text = $"{SessionLabel(tab)}: {reason}";
            return;
        }
        // The main window remembers its focused element; it must not be in the view that comes back.
        System.Windows.Input.FocusManager.SetFocusedElement(this, tab.Container);
        tab.SeparateWindow = null;
        window.Release();
        if (tab.View is { } view)
        {
            view.MoveBackButton.Visibility = Visibility.Collapsed;
            tab.Container.Content = view;
            tab.NamePlaceholder = null;
        }
        WorkspaceTabs.SelectedItem = tab.Container;
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
        if (tab.View is { } back)
        {
            FocusAfterMove(tab, back);
        }
        StatusText.Text = $"{SessionLabel(tab)} is back in its tab.";
        AppLog.Information($"Session {tab.Identity.SessionId}: moved back to its tab.");
    }

    /// <summary>
    /// As after a click on a tab: a connected session gets the keyboard; otherwise focus goes to Move back to tabs in the
    /// separate window, or to the tab.
    /// </summary>
    private void FocusAfterMove(WorkspaceTab tab, SessionView view) =>
        Dispatcher.InvokeAsync(() =>
        {
            if (!Tabs.Contains(tab) || System.Windows.Interop.ComponentDispatcher.IsThreadModal)
            {
                return;
            }
            if (tab.Session.Snapshot.State == RdpSessionState.Connected && !tab.Session.IsFullScreen)
            {
                tab.Session.FocusRemoteDesktop();
            }
            else if (tab.SeparateWindow is not null)
            {
                view.MoveBackButton.Focus();
            }
            else
            {
                tab.Container.Focus();
            }
        }, System.Windows.Threading.DispatcherPriority.Input);

    private static void ShowSeparateWindow(WorkspaceTab tab)
    {
        if (tab.SeparateWindow is not { } window)
        {
            return;
        }
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }
        window.Activate();
    }

    /// <summary>The session's tab is closing, or RDPlex is: its window goes too (the session has already been released).</summary>
    private static void CloseSeparateWindow(WorkspaceTab tab)
    {
        if (tab.SeparateWindow is { } window)
        {
            tab.SeparateWindow = null;
            window.Release();
        }
    }

    private FrameworkElement CreateSeparatePlaceholder(WorkspaceTab tab)
    {
        var title = new TextBlock { TextWrapping = TextWrapping.Wrap };
        title.SetResourceReference(StyleProperty, "TitleText");
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        var about = new TextBlock { Text = "Its tab stays here, so you can bring the window to the front or move the session back.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        about.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryText");
        var show = new Button { Content = "Show window" };
        show.SetResourceReference(StyleProperty, "DialogAccentButton");
        show.Click += (_, _) => ShowSeparateWindow(tab);
        var back = new Button { Content = "Move back to tabs" };
        back.SetResourceReference(StyleProperty, "DialogButton");
        back.Click += (_, _) => MoveBackToTabs(tab);
        var actions = new ActionsPanel { Margin = new Thickness(0, 24, 0, 0) };
        actions.Children.Add(show);
        actions.Children.Add(back);
        // The same place and width as the panel of a session that isn't connected.
        var panel = new StackPanel { VerticalAlignment = System.Windows.VerticalAlignment.Center, Margin = new Thickness(24, 16, 24, 16) };
        panel.SetResourceReference(MaxWidthProperty, "PanelMaxWidth");
        panel.Children.Add(title);
        panel.Children.Add(about);
        panel.Children.Add(actions);
        var root = new Grid();
        root.SetResourceReference(Panel.BackgroundProperty, "SurfaceBackground");
        System.Windows.Documents.TextElement.SetFontWeight(root, FontWeights.Normal); // not the chosen tab's semibold
        // Centred, and scrolled when a long name with large text needs more than the page.
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        var page = new Grid();
        page.SetBinding(MinHeightProperty, new System.Windows.Data.Binding(nameof(ScrollViewer.ViewportHeight)) { Source = scroll });
        page.Children.Add(panel);
        scroll.Content = page;
        root.Children.Add(scroll);
        tab.NamePlaceholder = label =>
        {
            title.Text = $"{label} is in its own window";
            AutomationProperties.SetName(show, $"Show window: {label}");
            AutomationProperties.SetName(back, $"Move back to tabs: {label}");
        };
        tab.NamePlaceholder(SessionLabel(tab));
        return root;
    }
}
