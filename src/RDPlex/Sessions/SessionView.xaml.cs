using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Forms.Integration;
using System.Windows.Media;

namespace RDCM;

/// <summary>
/// Content of a workspace tab: the session toolbar, the native RDP surface, and the state panel that
/// replaces the surface whenever the session is not connected. Presentation only; MainWindow wires actions.
/// </summary>
public partial class SessionView : System.Windows.Controls.UserControl
{
    private const double CompactWidth = 760;
    private const double NarrowWidth = 600;
    private const double SmallestWidth = 520;
    /// <summary>The space around and between the panel's parts, by the height it has: the least that needs to give way does.</summary>
    private static readonly (double Below, double Margin, double Block, double Row, double Foot, double Option)[] PanelGaps =
        [(440, 4, 8, 4, 4, 6), (580, 6, 10, 5, 4, 6), (double.PositiveInfinity, 16, 24, 12, 8, 12)];
    private const double LowPanelHeight = 360;
    private EmbeddedRdpControl? _session;
    private WindowsFormsHost? _host;
    private RdpSessionSnapshot? _snapshot;
    private readonly System.Windows.Threading.DispatcherTimer _copyFeedbackTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    public SessionView()
    {
        InitializeComponent();
        SizeChanged += (_, args) => UpdateDensity(args.NewSize.Width);
        // The name's own size also tells of another scale or text size. The other two come and go without a change of size or state.
        SessionName.SizeChanged += (_, _) => UpdateDensity(ActualWidth);
        ProfileChangedChip.IsVisibleChanged += (_, _) => UpdateDensity(ActualWidth);
        MoveBackButton.IsVisibleChanged += (_, _) => UpdateDensity(ActualWidth);
        HostContainer.SizeChanged += (_, _) => UpdateSessionAreaSize();
        StatePanel.SizeChanged += (_, args) => UpdatePanelGaps(args.NewSize.Height);
        _copyFeedbackTimer.Tick += (_, _) => ResetCopyButton();
    }

    public void AttachSession(EmbeddedRdpControl session, WindowsFormsHost host)
    {
        _session = session;
        _host = host;
        // Hidden (not Collapsed) keeps the host's layout slot, so the native control keeps its size.
        host.Visibility = Visibility.Hidden;
        host.Loaded += (_, _) => session.EnsureHandle();
        HostContainer.Child = host;
        UpdateSessionAreaSize();
    }

    /// <summary>The toolbar's name and address. A Quick Connect session is named by its private label, as in its messages.</summary>
    public void SetIdentity(string label, SessionIdentity identity)
    {
        SessionName.Text = label;
        SessionAddress.Text = identity.IsTransient || label == identity.Address ? "" : identity.Address;
        SessionAddress.Visibility = SessionAddress.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SessionTitle.ToolTip = SessionAddress.Text.Length > 0 ? $"{label}   {SessionAddress.Text}" : label;
        UpdateDensity(ActualWidth);
    }

    /// <summary>Reconnect when it's available is on.</summary>
    internal bool IsWaiting => WaitSwitch.IsChecked == true;

    /// <summary>The user, or an assistive technology, turned waiting on or off. Showing the state doesn't raise it.</summary>
    internal event Action<bool>? WaitRequested;

    private bool _showingWait;
    private double _panelGaps = double.PositiveInfinity;

    private void WaitSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (!_showingWait) WaitRequested?.Invoke(IsWaiting);
    }

    private void ShowWaiting(bool waiting)
    {
        _showingWait = true;
        WaitSwitch.IsChecked = waiting;
        _showingWait = false;
    }

    /// <summary>A15: shows the session's environment badge on the toolbar, plus the top line for Production.</summary>
    public void SetEnvironment(string? environment)
    {
        EnvironmentBadge.Environment = environment;
        ProductionStripe.Visibility = ProfileEnvironment.IsProduction(environment) ? Visibility.Visible : Visibility.Collapsed;
        UpdateDensity(ActualWidth);
    }

    public void Apply(RdpSessionSnapshot snapshot)
    {
        _snapshot = snapshot;
        ApplyServerAuthentication(snapshot.ServerAuthentication);
        var indicator = SessionIndicator.For(snapshot.State);
        StateMark.State = indicator;
        StatusTextBlock.SetResourceReference(TextBlock.ForegroundProperty,
            snapshot.State == RdpSessionState.Failed ? "ErrorBrush" : "PrimaryText");
        // The bar follows the busy state; its template (bound to MotionPolicy) decides whether it shows and moves.
        ActivityBar.Visibility = indicator == SessionIndicator.Busy ? Visibility.Visible : Visibility.Collapsed;

        // The native surface stays up while the control auto-reconnects, so keyboard focus survives the interruption.
        var showSession = snapshot.State is RdpSessionState.Connected or RdpSessionState.AutoReconnecting;
        if (_host is not null)
        {
            if (!showSession)
            {
                // Keys must not keep going to a hidden (or released, or replaced) remote desktop window.
                MoveFocusOutOfSession(_host);
            }
            _host.Visibility = showSession ? Visibility.Visible : Visibility.Hidden;
        }
        // Without a remote desktop there's no keyboard to release.
        if (!showSession) MoveFocusOffReleaseKeyboard();
        AppControlsButton.IsEnabled = showSession;
        StatePanel.Visibility = showSession ? Visibility.Collapsed : Visibility.Visible;
        UpdateDensity(ActualWidth);
        if (!showSession)
        {
            ShowStatePanel(snapshot);
        }
    }

    private void ShowStatePanel(RdpSessionSnapshot snapshot)
    {
        var name = snapshot.Identity.Name;
        var endpoint = string.IsNullOrWhiteSpace(snapshot.Identity.Username)
            ? snapshot.Identity.Address
            : $"{snapshot.Identity.Address} as {snapshot.Identity.Username}";
        string title;
        string message;
        string? hint = null;
        var failed = snapshot.State == RdpSessionState.Failed;
        var canCancel = false;
        var canRetry = false;
        var primaryLabel = "Reconnect";

        switch (snapshot.State)
        {
            case RdpSessionState.Created or RdpSessionState.Connecting:
                title = $"Connecting to {name}";
                message = endpoint;
                hint = snapshot.NativeDialogOpen
                    ? "The Windows Security window is waiting for you to sign in."
                    : "If Windows needs you to sign in, it asks in a separate window.";
                canCancel = true;
                break;
            case RdpSessionState.Reconnecting:
                title = $"Reconnecting to {name}";
                message = endpoint;
                hint = snapshot.NativeDialogOpen ? "Close the Windows Security window to continue." : snapshot.Detail;
                canCancel = true;
                break;
            case RdpSessionState.Disconnecting:
                title = snapshot.Message;
                message = endpoint;
                hint = snapshot.NativeDialogOpen ? "Close the Windows Security window to finish." : snapshot.Detail;
                break;
            case RdpSessionState.Failed:
                var category = snapshot.Failure?.Category
                    ?? (snapshot.EndReason == RdpEndReason.ControlError ? RdpFailureCategory.ClientError : RdpFailureCategory.Unknown);
                (title, message) = Advice(snapshot, category);
                canRetry = true;
                primaryLabel = "Try again";
                break;
            default:
                (title, message) = snapshot.EndReason switch
                {
                    RdpEndReason.ConnectionCancelled => ("Connection cancelled", $"The connection to {snapshot.Identity.Address} was cancelled."),
                    RdpEndReason.RemoteEnded => ("Session ended", snapshot.Detail ?? $"The remote session on {snapshot.Identity.Address} ended."),
                    _ => ("Disconnected", $"You disconnected from {snapshot.Identity.Address}.")
                };
                canRetry = true;
                break;
        }

        StateTitle.Text = title;
        StateMessage.Text = message;
        StateHint.Text = hint ?? "";
        StateHint.Visibility = hint is null ? Visibility.Collapsed : Visibility.Visible;
        PanelPrimaryButton.Content = primaryLabel;
        AutomationProperties.SetName(PanelPrimaryButton, SessionName.Text.Length > 0 ? $"{primaryLabel}: {SessionName.Text}" : primaryLabel);
        PanelPrimaryButton.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;
        PanelCloseButton.Visibility = canRetry && !failed ? Visibility.Visible : Visibility.Collapsed;
        PanelCancelButton.Visibility = canCancel ? Visibility.Visible : Visibility.Collapsed;
        StateActions.Visibility = canRetry || canCancel ? Visibility.Visible : Visibility.Collapsed;
        PanelCopyButton.Visibility = EditProfileButton.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
        FillButton(PanelPrimaryButton, EditProfileButton);
        ShowReported(snapshot);
        if (!failed) ReportedDetail.IsExpanded = false;
        ResetCopyButton();
        ShowRecoveryForState(failed, canCancel);
    }

    private static (string Title, string Message) Advice(RdpSessionSnapshot snapshot, RdpFailureCategory category)
    {
        var guidance = RdpFailureClassifier.Describe(category, snapshot.EndReason, snapshot.Identity.Port);
        // Plain words where the cause is known; otherwise Windows' own, which are the only ones there are.
        return (guidance.Title, snapshot.Failure is not null && guidance.Hint is { } known ? known : snapshot.Detail ?? snapshot.Message);
    }

    /// <summary>
    /// The failure's title, advice and filled button. A check that couldn't find the computer's name knows more than the
    /// failed attempt did, so its advice replaces the attempt's; the address is then what to put right first.
    /// </summary>
    private void ShowAdvice(ReachabilityResult? check, int? waitsForPort)
    {
        var isWaiting = waitsForPort is not null;
        if (_snapshot is not { State: RdpSessionState.Failed } snapshot) return;
        var category = snapshot.Failure?.Category ?? (snapshot.EndReason == RdpEndReason.ControlError ? RdpFailureCategory.ClientError : RdpFailureCategory.Unknown);
        var notFound = check?.Name == NameCheck.NotFound || (check is null && category == RdpFailureCategory.AddressNotFound);
        var address = RdpFailureClassifier.Describe(RdpFailureCategory.AddressNotFound, snapshot.EndReason, snapshot.Identity.Port);
        (StateTitle.Text, StateMessage.Text) = isWaiting ? ("Waiting for the remote computer", $"RDPlex connects as soon as port {waitsForPort} answers.")
            : notFound ? (address.Title, address.Hint!)
            : Advice(snapshot, category);
        var editFirst = notFound && EditProfileButton.IsEnabled && !isWaiting;
        if (editFirst) FillButton(EditProfileButton, PanelPrimaryButton);
        else FillButton(PanelPrimaryButton, EditProfileButton);
        ShowReported(snapshot);
    }

    private static void FillButton(FrameworkElement filled, FrameworkElement plain)
    {
        filled.SetResourceReference(StyleProperty, "DialogAccentButton");
        plain.SetResourceReference(StyleProperty, "DialogButton");
    }

    /// <summary>What Windows reported about a failure, unless the page already says exactly that.</summary>
    private void ShowReported(RdpSessionSnapshot snapshot)
    {
        ReportedText.Text = snapshot.State == RdpSessionState.Failed && snapshot.Detail is { } reported && reported != StateMessage.Text ? reported : "";
        ReportedDetail.Visibility = ReportedText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Recovery (B5, B6) belongs to a failure only. Outside one its controls are hidden, and focus on them moves to Cancel
    /// while connecting. MainWindow fills in a failure's results and progress through <see cref="ShowRecovery"/>.
    /// </summary>
    private void ShowRecoveryForState(bool failed, bool canCancel)
    {
        if (failed)
        {
            CheckCard.Visibility = WaitOptions.Visibility = Visibility.Visible;
            return;
        }
        var focused = CheckCard.IsKeyboardFocusWithin || WaitOptions.IsKeyboardFocusWithin || EditProfileButton.IsKeyboardFocused;
        CheckCard.Visibility = WaitOptions.Visibility = Visibility.Collapsed;
        CheckRows.ItemsSource = null;
        RecoveryResults.Visibility = Visibility.Collapsed;
        RecoveryResults.Text = "";
        WaitingText.Text = "";
        ShowWaiting(false);
        if (focused && canCancel)
        {
            PanelCancelButton.Focus();
        }
    }

    /// <summary>
    /// Shows a failure's recovery state (B5, B6): the list of checks, a check's result, waiting and its progress, and whether
    /// Edit connection is available and why not. The text never names the host or user. When the focused action is replaced,
    /// focus moves to its replacement; announcements are polite.
    /// </summary>
    /// <param name="endpoint">What was checked, is being checked or is waited for: the saved connection can have been edited since
    /// the attempt that failed. The failure itself stays about the attempt's own address and port.</param>
    /// <param name="nextHost">The address that the next check would be of.</param>
    internal void ShowRecovery(string? results, string? waiting, bool checking, string? editUnavailableReason, bool announce,
        bool canWake = false, ReachabilityResult? check = null, DateTimeOffset? lastConnected = null, (string Host, int Port)? endpoint = null,
        string? nextHost = null)
    {
        var attempt = (Host: _snapshot?.Identity.Host ?? "", Port: _snapshot?.Identity.Port ?? 0);
        var checks = endpoint ?? attempt;
        var failed = _snapshot?.State == RdpSessionState.Failed;
        var isWaiting = failed && waiting is not null;
        var isChecking = failed && checking && !isWaiting;
        var wakeFocused = WakeButton.IsKeyboardFocusWithin;
        var checkFocused = CheckConnectionButton.IsKeyboardFocusWithin;
        var cancelCheckFocused = CancelCheckButton.IsKeyboardFocusWithin;
        if (failed)
        {
            var (host, port) = isChecking || check is not null ? checks : attempt;
            var rows = RecoveryCheckRow.For(_snapshot!.Failure?.Category ?? RdpFailureCategory.Unknown, check, isChecking, host, port, lastConnected);
            if (CheckRows.ItemsSource is not IReadOnlyList<RecoveryCheckRow> shown || !shown.SequenceEqual(rows)) CheckRows.ItemsSource = rows;
        }
        // While a check runs, Cancel check takes Check connection's place; waiting makes its own checks.
        CheckConnectionButton.Visibility = isChecking || isWaiting ? Visibility.Collapsed : Visibility.Visible;
        CancelCheckButton.Visibility = isChecking ? Visibility.Visible : Visibility.Collapsed;
        if (isChecking && checkFocused)
        {
            CancelCheckButton.Focus();
        }
        else if (!isChecking && cancelCheckFocused && failed && !isWaiting)
        {
            CheckConnectionButton.Focus();
        }
        RecoveryResults.Text = failed ? results ?? "" : "";
        RecoveryResults.Visibility = RecoveryResults.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        CheckHint.Text = ConnectionRecovery.IsAddress(nextHost ?? attempt.Host) ? "Tries the port once." : "Looks up the name and tries the port once.";
        CheckHint.Visibility = RecoveryResults.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        WaitingText.Text = isWaiting ? waiting ?? "" : "";
        WaitingText.Visibility = isWaiting ? Visibility.Visible : Visibility.Collapsed;
        WaitHint.Visibility = isWaiting ? Visibility.Collapsed : Visibility.Visible;
        ShowWaiting(isWaiting);
        WakeButton.Visibility = WakeRow.Visibility = failed && canWake && !isWaiting ? Visibility.Visible : Visibility.Collapsed;
        if (failed && ((wakeFocused && WakeButton.Visibility != Visibility.Visible) || (isWaiting && (checkFocused || cancelCheckFocused))))
        {
            WaitSwitch.Focus();
        }
        var editHelp = editUnavailableReason ?? "Edit this saved connection. Save and connect tries again in this tab.";
        EditProfileButton.IsEnabled = editUnavailableReason is null;
        EditProfileButton.ToolTip = editHelp;
        AutomationProperties.SetHelpText(EditProfileButton, editHelp);
        ShowAdvice(isChecking ? null : check, isWaiting ? checks.Port : null);
        if (announce)
        {
            UIElementAutomationPeer.CreatePeerForElement(isWaiting ? WaitingText : RecoveryResults)?
                .RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    // ----- The remote display's resolution and scale -----

    private void DisplayPopup_Opened(object? sender, EventArgs e)
    {
        // A click that closes the popup is over the button too, and would open it again.
        DisplayButton.IsHitTestVisible = false;
        if (!ResolutionPicker.Focus()) DisplayPopup.Child.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First));
    }

    private void DisplayPopup_Closed(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() => DisplayButton.IsHitTestVisible = true, System.Windows.Threading.DispatcherPriority.Input);

    private void DisplayPopup_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Escape || ResolutionPicker.IsDropDownOpen || ScalePicker.IsDropDownOpen) return;
        e.Handled = true;
        DisplayPopup.IsOpen = false;
        DisplayButton.Focus();
    }

    /// <summary>Raised with a short message for the application status bar.</summary>
    public event Action<string>? StatusMessage;

    /// <summary>
    /// Where keyboard focus goes when the remote desktop is hidden while it has focus: the session's tab (its accessible
    /// name says which session and its state, and Tab and the arrow keys continue from there), or the button for more
    /// commands, which names the session too, when the view isn't in a tab.
    /// </summary>
    internal UIElement FocusTargetWhenSessionHides =>
        System.Windows.LogicalTreeHelper.GetParent(this) is TabItem { IsEnabled: true } tab ? tab : MoreButton;

    /// <summary>Whether the remote desktop is shown, not the page that says why there is none.</summary>
    internal bool ShowsDesktop => _host is { Visibility: Visibility.Visible };

    /// <summary>A button that is switched off loses the focus it has. In a window that isn't in use only what it remembers changes.</summary>
    private void MoveFocusOffReleaseKeyboard()
    {
        var target = FocusTargetWhenSessionHides;
        if (AppControlsButton.IsKeyboardFocused) target.Focus();
        else if (AppControlsButton is { IsFocused: true, IsVisible: true } && Window.GetWindow(this) is { } window) WindowFocus.Remember(window, target);
    }

    private void MoveFocusOutOfSession(WindowsFormsHost host)
    {
        if (Window.GetWindow(this) is not { } window)
        {
            return;
        }
        var target = FocusTargetWhenSessionHides;
        if (window.IsActive && SessionHasKeyboardFocus(host) && target.Focus())
        {
            return;
        }
        // An inactive window restores its last focused element when it is activated again; that must not be the session.
        var scope = System.Windows.Input.FocusManager.GetFocusScope(target);
        if (System.Windows.Input.FocusManager.GetFocusedElement(scope) is not DependencyObject remembered ||
            ReferenceEquals(remembered, host) || (remembered is Visual visual && visual.IsDescendantOf(host)))
        {
            WindowFocus.Remember(window, target);
        }
    }

    /// <summary>
    /// The remote desktop (or anything else in the session host) has keyboard focus. Its input window can belong to another
    /// thread, which GetFocus doesn't report, so the foreground thread's focus is checked too; WPF itself then reports no
    /// focused element.
    /// </summary>
    private static bool SessionHasKeyboardFocus(WindowsFormsHost host)
    {
        if (host.IsKeyboardFocusWithin)
        {
            return true;
        }
        var root = host.Handle;
        if (root == IntPtr.Zero)
        {
            return false;
        }
        bool Inside(IntPtr window) => window != IntPtr.Zero && (window == root || IsChild(root, window));
        if (Inside(GetFocus()))
        {
            return true;
        }
        var info = new GuiThreadInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<GuiThreadInfo>() };
        return GetGUIThreadInfo(0, ref info) && Inside(info.Focus);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public int Flags;
        public IntPtr Active;
        public IntPtr Focus;
        public IntPtr Capture;
        public IntPtr MenuOwner;
        public IntPtr MoveSize;
        public IntPtr Caret;
        public int CaretLeft;
        public int CaretTop;
        public int CaretRight;
        public int CaretBottom;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetFocus();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool IsChild(IntPtr parent, IntPtr window);

    // Never hidden while it applies: Remote Desktop won't warn if the server isn't the intended computer.
    private void ApplyServerAuthentication(ServerAuthenticationStatus? status)
    {
        var off = status?.Effective == ServerAuthenticationMode.Off;
        var unknown = status is { Effective: null };
        SecurityButton.Content = off ? "Identity off" : unknown ? "Identity unknown" : "Security";
        // An icon while all is well; in words when it isn't.
        UiAssist.SetIconOnly(SecurityButton, !off && !unknown);
        SecurityButton.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, off ? "WarningBrush" : "PrimaryText");
        var label = off ? "Identity off. The computer's identity isn't checked. Open connection security details" :
            unknown ? "Identity unknown. It isn't known whether the computer's identity is checked. Open connection security details" : "Open connection security details";
        AutomationProperties.SetName(SecurityButton, label);
        AutomationProperties.SetHelpText(SecurityButton, status?.Describe() ?? "Security setting unknown for this attempt.");
    }

    private void Security_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot is { } snapshot)
        {
            new SecurityDetailsDialog(snapshot) { Owner = Window.GetWindow(this) }.ShowDialog();
        }
    }

    private void PanelCopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot is null)
        {
            return;
        }
        var report = RdpDiagnosticReport.Build(_snapshot, DateTimeOffset.Now, AppVersion, WindowsVersion);
        try
        {
            System.Windows.Clipboard.SetText(report);
        }
        catch (System.Runtime.InteropServices.ExternalException exception)
        {
            AppLog.Warning("Copying diagnostic details failed.", exception);
            StatusMessage?.Invoke("Couldn't copy the details because another app is using the clipboard. Try again.");
            return;
        }
        PanelCopyButton.Content = "Copied";
        _copyFeedbackTimer.Stop();
        _copyFeedbackTimer.Start();
        StatusMessage?.Invoke("Copied diagnostic details. Connection, computer, and user names were left out.");
    }

    private void ResetCopyButton()
    {
        _copyFeedbackTimer.Stop();
        PanelCopyButton.Content = "Copy details";
    }

    private static string AppVersion =>
        typeof(SessionView).Assembly.GetName().Version?.ToString(3) ?? "unknown";

    private static string WindowsVersion =>
        $"{System.Runtime.InteropServices.RuntimeInformation.OSDescription} ({System.Runtime.InteropServices.RuntimeInformation.OSArchitecture})";

    /// <summary>
    /// After a move to a monitor with a different scale, the session area keeps its size in device-independent units, so
    /// no SizeChanged follows; its physical size and DPI must be measured again here. The new DPI comes from the
    /// arguments: when a hidden tab is shown again, this runs before the session area's own DPI is updated.
    /// </summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateSessionAreaSize(newDpi);
    }

    private void UpdateSessionAreaSize(DpiScale? knownDpi = null)
    {
        if (_session is null || HostContainer.ActualWidth <= 0 || HostContainer.ActualHeight <= 0)
        {
            return;
        }
        var scale = knownDpi ?? VisualTreeHelper.GetDpi(HostContainer);
        var dpi = Dpi.IsPlausible((int)Math.Round(scale.PixelsPerInchX)) ? new Dpi((int)Math.Round(scale.PixelsPerInchX)) : Dpi.Default;
        _session.SetSessionArea(new SessionAreaMetrics(dpi.ToPhysical(HostContainer.ActualWidth), dpi.ToPhysical(HostContainer.ActualHeight), dpi));
    }

    // On a small screen at 175% the panel still fits without scrolling, with every action it can have. In a lower window the
    // buttons come before the card, for the eye and for the Tab key, and the title is smaller, so what to do next is always in view.
    private void UpdatePanelGaps(double height)
    {
        var low = height < LowPanelHeight * TextScale.WindowFactor;
        StateTitle.SetResourceReference(StyleProperty, low ? "SubtitleText" : "TitleText");
        Grid.SetRow(StateActions, low ? 3 : 4);
        Grid.SetRow(CheckCard, low ? 4 : 3);
        System.Windows.Input.KeyboardNavigation.SetTabIndex(StateActions, low ? 1 : 2);
        System.Windows.Input.KeyboardNavigation.SetTabIndex(CheckCard, low ? 2 : 1);
        var gaps = PanelGaps.First(item => height < item.Below * TextScale.WindowFactor);
        if (gaps.Below == _panelGaps) return;
        _panelGaps = gaps.Below;
        Resources["PanelMargin"] = new Thickness(24, gaps.Margin, 24, gaps.Margin);
        Resources["BlockGap"] = new Thickness(0, gaps.Block, 0, 0);
        Resources["CheckRowPadding"] = new Thickness(16, gaps.Row, 16, gaps.Row);
        Resources["CheckFootMargin"] = new Thickness(16, gaps.Foot, 8, gaps.Foot);
        Resources["OptionPadding"] = new Thickness(0, gaps.Option, 0, gaps.Option);
        Resources["LastOptionPadding"] = new Thickness(0, gaps.Option, 0, 0);
    }

    // What gives way when the toolbar is short of room: the address, then the words of Display and Release keyboard, the state
    // in words, the other buttons' words, and last the buttons whose commands are in the "…" menu too. A lost connection
    // always shows.
    private void UpdateDensity(double width)
    {
        width /= TextScale.WindowFactor;
        var state = _snapshot?.State;
        StatusTextBlock.Visibility = state == RdpSessionState.AutoReconnecting || (state == RdpSessionState.Connected && width >= CompactWidth)
            ? Visibility.Visible : Visibility.Collapsed;
        // With very large text the name gets a line of its own.
        var twoLines = TextScale.IsLarge && width < NarrowWidth;
        Grid.SetColumnSpan(SessionTitle, twoLines ? 5 : 1);
        foreach (var item in new UIElement[] { StatusTextBlock, EnvironmentBadge, ProfileChangedPlace, ToolbarButtons }) Grid.SetRow(item, twoLines ? 1 : 0);
        SessionTitle.Margin = twoLines ? new Thickness(0, 6, 8, 2) : new Thickness(0, 0, 16, 0);
        ToolbarButtons.Margin = twoLines ? new Thickness(0, 0, 0, 6) : default;
        UiAssist.SetIconOnly(MoveBackButton, width < NarrowWidth);
        UiAssist.SetIconOnly(ProfileChangedChip, width < CompactWidth);
        // Their places collapse, not the buttons: MainWindow decides whether each button applies.
        MoveBackPlace.Visibility = ProfileChangedPlace.Visibility = FullScreenPlace.Visibility = width < SmallestWidth ? Visibility.Collapsed : Visibility.Visible;
        ShowWords(true);
        if (!ToolbarFits(width * TextScale.WindowFactor)) ShowWords(false);
    }

    private void ShowWords(bool show)
    {
        UiAssist.SetIconOnly(DisplayButton, !show);
        UiAssist.SetIconOnly(AppControlsButton, !show);
    }

    /// <summary>Whether the toolbar has room for its buttons as they are now beside the whole name.</summary>
    private bool ToolbarFits(double width)
    {
        const double edges = 24;
        double Needs(UIElement part)
        {
            Forget(part);
            part.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            return part.DesiredSize.Width;
        }
        // A measure is for the room a part has now, and a word that was just hidden reaches the parts around it only with the
        // next layout. That layout measures all of this again.
        static void Forget(DependencyObject part)
        {
            (part as UIElement)?.InvalidateMeasure();
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(part); index++) Forget(VisualTreeHelper.GetChild(part, index));
        }
        return edges + SessionTitle.Margin.Right + new UIElement[] { StateMark, SessionName, StatusTextBlock, EnvironmentBadge, ProfileChangedPlace, ToolbarButtons }.Sum(Needs) <= width;
    }
}
