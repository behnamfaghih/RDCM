namespace RDCM;

/// <summary>Internal seam: the Remote Desktop control's own full screen, on the session's current control generation.</summary>
internal interface IFullScreenControl
{
    /// <summary>IMsRdpClientNonScriptable3.ConnectionBarText; must be set before entering full screen.</summary>
    /// <exception cref="RdpClientException">The control doesn't support it or rejected it.</exception>
    void SetConnectionBarText(string text);

    /// <summary>IMsRdpClient.FullScreen.</summary>
    /// <exception cref="RdpClientException">The control doesn't support it or rejected it.</exception>
    void SetFullScreen(bool fullScreen);

    /// <summary>IMsRdpClient.FullScreen as the control reports it, or null when it can't be read.</summary>
    bool? ReadFullScreen();

    /// <summary>Route native full-screen shortcuts to the container and verify the setting.</summary>
    bool RestrictToWindow();

    /// <summary>IMsTscAx.FullScreenTitle, the full-screen window's title.</summary>
    /// <exception cref="RdpClientException">The control doesn't support it or rejected it.</exception>
    void SetFullScreenTitle(string title);
}

/// <summary>
/// Internal seam: what a session tab's full-screen controls use. Its <see cref="EmbeddedRdpControl"/>, or a synthetic
/// session in checks.
/// </summary>
internal interface IFullScreenTarget
{
    RdpSessionSnapshot Snapshot { get; }
    bool IsFullScreen { get; }

    /// <summary>Why full screen was left without being asked (to keep a temporary session's address private), or null.</summary>
    string? FullScreenExitReason { get; }

    string? FullScreenUnavailableReason(bool closing);
    string? EnterFullScreen(bool closing);
}

/// <summary>
/// Native full screen of one session (TD-05). The control takes the session full screen itself, or, for a connection
/// that spans every monitor (B3), container-handled in RDCM's window across them; RDCM asks it to enter, follows its
/// full-screen events (or, container-handled, its requests and state), and suspends its own display updates meanwhile. The state belongs to the control generation that entered it: events from any other
/// generation change nothing, and a fresh generation always starts windowed. All members run on the UI thread.
/// </summary>
public sealed class SessionFullScreen
{
    public const string ExitKeys = "Ctrl+Alt+Break";

    public const string Help =
        "Show this session full screen on the monitor RDPlex is on, or on all monitors if the connection's Full screen " +
        "monitors setting says so. Press Ctrl+Alt+Break, or Restore on the connection " +
        "bar, to return to this tab. Windows key combinations go where the connection's Windows key combinations setting " +
        "says; by default, to the remote computer only while it is full screen.";

    public const string NotConnectedReason = "Full screen is available once the session is connected.";
    public const string ClosingReason = "Full screen isn't available because this tab is closing.";
    public const string AlreadyFullScreenReason =
        "This session is already full screen. Press Ctrl+Alt+Break, or Restore on the connection bar, to return to this tab.";
    public const string ControlNotReadyReason =
        "Full screen isn't available because Remote Desktop isn't reporting this session's events. Reconnect and try again.";
    public const string EnterFailedMessage =
        "Remote Desktop couldn't show this session full screen, so it stays in its tab. Try again, or reconnect if it keeps failing.";
    public const string PrivateLabelUnavailableMessage =
        "Full screen isn't available for this temporary session because Remote Desktop couldn't keep the computer's " +
        "address off its connection bar and window title. The session stays in its tab.";
    public const string PrivateLabelExitMessage =
        "Left full screen because Remote Desktop couldn't keep the computer's address off the connection bar and window title.";

    /// <summary>Polls (about a second apart while connected) a request may stay unconfirmed before it is given up.</summary>
    public const int UnconfirmedPollLimit = 3;

    private const int MaximumConnectionBarText = 80;

    private readonly IFullScreenControl _control;
    private readonly RemoteDisplayCoordinator _display;
    private readonly Func<int, bool> _isCurrentGeneration;
    private readonly Action<string> _log;
    private readonly Func<bool> _requiresPrivateLabel;
    private int _unconfirmedPolls;

    // The generation whose connection bar can't show the computer's address (RDCM's text), and the one whose
    // full-screen title is RDCM's text; 0 when not established.
    private int _barProtectedGeneration;
    private int _titleProtectedGeneration;
    private bool _privateExitFailureLogged;

    // requiresPrivateLabel: true for a temporary session, whose full screen must not show the control's defaults (the
    // computer's address) on the connection bar or window title.
    internal SessionFullScreen(
        IFullScreenControl control,
        RemoteDisplayCoordinator display,
        Func<int, bool> isCurrentGeneration,
        Action<string> log,
        Func<bool>? requiresPrivateLabel = null)
    {
        _control = control;
        _display = display;
        _isCurrentGeneration = isCurrentGeneration;
        _log = log;
        _requiresPrivateLabel = requiresPrivateLabel ?? (static () => false);
    }

    /// <summary>
    /// The control entered full screen unprotected; RDCM asks it to leave outside the native callback. Stays set until the
    /// control has left, so a failed or ignored request is repeated.
    /// </summary>
    public bool ExitRequired { get; private set; }

    /// <summary>Why full screen was last left without being asked, for the status bar; cleared on the next entry.</summary>
    public string? ExitReason { get; private set; }

    private int _windowedGeneration;

    internal bool IsWindowedOnly(int generation) => generation != 0 && generation == _windowedGeneration;

    // If a label is unavailable, Ctrl+Alt+Break must produce only a container request. Never
    // rely on leaving after the native window has already presented the server name.
    internal void ConnectSafely(int generation, string label, Action connect)
    {
        if (generation == 0 || !_isCurrentGeneration(generation))
        {
            throw new RdpClientException("The Remote Desktop control was replaced. Try again.");
        }
        if (IsWindowedOnly(generation) || !PrepareBeforeConnect(generation, label))
        {
            _windowedGeneration = generation;
            var confirmed = false;
            if (!TryWrite(() => confirmed = _control.RestrictToWindow(), "windowed mode was rejected") || !confirmed)
            {
                throw new RdpClientException("Quick Connect stopped because Remote Desktop couldn't keep the computer's address private. Try again with a new tab.");
            }
        }
        if (!_isCurrentGeneration(generation))
        {
            throw new RdpClientException("The Remote Desktop control was replaced. Try again.");
        }
        connect();
    }

    internal bool PrepareBeforeConnect(int generation, string label)
    {
        _barProtectedGeneration = 0;
        _titleProtectedGeneration = 0;
        ProtectPresentation(generation, label);
        if (IsProtected(generation))
        {
            return true;
        }
        _log("a temporary session's full screen couldn't be protected before connecting.");
        return false;
    }

    /// <summary>Full screen of <paramref name="generation"/> can't show a temporary session's address.</summary>
    public bool IsProtected(int generation) =>
        !_requiresPrivateLabel() ||
        (generation != 0 && _barProtectedGeneration == generation && _titleProtectedGeneration == generation);

    private void ProtectPresentation(int generation, string label)
    {
        if (TryWrite(() => _control.SetConnectionBarText(label), "the connection bar text couldn't be set"))
        {
            _barProtectedGeneration = generation;
        }
        if (TryWrite(() => _control.SetFullScreenTitle(label), "the full-screen title couldn't be set"))
        {
            _titleProtectedGeneration = generation;
        }
    }

    private bool TryWrite(Action write, string failure)
    {
        try
        {
            write();
            return true;
        }
        catch (RdpClientException exception)
        {
            _log($"{failure}{Code(exception)}.");
            return false;
        }
    }

    /// <summary>Raised whenever <see cref="IsActive"/> or <see cref="IsEntered"/> changes.</summary>
    public event Action? Changed;

    /// <summary>The generation that is full screen, or was asked to be; 0 while windowed.</summary>
    public int Generation { get; private set; }

    /// <summary>Full screen was requested or the control reported it; display updates are suspended.</summary>
    public bool IsActive => Generation != 0;

    /// <summary>The control confirmed full screen (OnEnterFullScreenMode, or its FullScreen property).</summary>
    public bool IsEntered { get; private set; }

    /// <summary>
    /// R1-D4: the control shows full screen in its own top-level window and gives that window keyboard focus without
    /// activating it, so RDCM's main window stays the foreground window behind it. The window holding keyboard focus is
    /// activated when it is this process's own top-level window, and only while RDCM's main window is the foreground
    /// window, so another program never loses the foreground. Zero when nothing should change.
    /// </summary>
    public static IntPtr WindowToActivateAfterEntering(IntPtr main, IntPtr foreground, IntPtr focusRoot, bool focusRootIsOwn) =>
        main != IntPtr.Zero && foreground == main && focusRoot != IntPtr.Zero && focusRoot != main && focusRootIsOwn
            ? focusRoot : IntPtr.Zero;

    /// <summary>
    /// R1-D4: leaving full screen puts the control's window back inside its tab, but the foreground can stay on it, which
    /// leaves RDCM's main window inactive (focus release is then ignored). RDCM activates itself again, with keyboard focus
    /// in the session, when the session is still connected in the selected tab and the foreground belongs to RDCM.
    /// </summary>
    public static bool ReturnsToTabAfterLeaving(bool connected, bool tabSelected, bool foregroundIsOwn) =>
        connected && tabSelected && foregroundIsOwn;

    /// <summary>Why full screen can't be entered now, or null when it can.</summary>
    public static string? UnavailableReason(RdpSessionState state, bool closing, bool controlReady, bool active) =>
        closing || state == RdpSessionState.Disposed ? ClosingReason
        : active ? AlreadyFullScreenReason
        : state != RdpSessionState.Connected ? NotConnectedReason
        : !controlReady ? ControlNotReadyReason
        : null;

    /// <summary>
    /// The text for the control's connection bar: the profile name without control characters, never a Quick Connect
    /// address (the bar is visible to anyone who can see the screen, and its default would be the computer name).
    /// </summary>
    public static string ConnectionBarText(SessionIdentity identity)
    {
        var source = identity.IsTransient ? "Quick Connect" : identity.Name ?? "";
        var printable = new string(source.Select(character => char.IsControl(character) ? ' ' : character).ToArray());
        var text = string.Join(' ', printable.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length == 0)
        {
            return "Remote Desktop";
        }
        if (text.Length <= MaximumConnectionBarText)
        {
            return text;
        }
        var cut = MaximumConnectionBarText - 1;
        if (char.IsHighSurrogate(text[cut - 1]))
        {
            cut--;
        }
        return text[..cut].TrimEnd() + "…";
    }

    /// <summary>Asks the control to go full screen. Returns null when requested, otherwise a message for the user.</summary>
    public string? Enter(int generation, RdpSessionState state, bool controlReady, string connectionBarText)
    {
        var ready = controlReady && generation != 0 && _isCurrentGeneration(generation);
        if (UnavailableReason(state, closing: false, ready, IsActive) is { } reason)
        {
            return reason;
        }
        if (IsWindowedOnly(generation))
        {
            return PrivateLabelUnavailableMessage;
        }
        // Optional for a saved profile: the control then shows its defaults, the computer's name.
        ProtectPresentation(generation, connectionBarText);
        if (!IsProtected(generation))
        {
            _log("full screen wasn't requested because a temporary session's address could show.");
            return PrivateLabelUnavailableMessage;
        }
        // Suspended first: the control may resize the session while it switches.
        Generation = generation;
        IsEntered = false;
        ExitReason = null;
        _unconfirmedPolls = 0;
        _display.SuspendForFullScreen();
        try
        {
            _control.SetFullScreen(true);
        }
        catch (RdpClientException exception)
        {
            _log($"full screen couldn't start{Code(exception)}.");
            if (Generation == generation && !IsEntered)
            {
                // Back to the state before the request: nothing changed for the UI, which reports the message instead.
                Clear(resync: false, notify: false);
            }
            return EnterFailedMessage;
        }
        Changed?.Invoke();
        return null;
    }

    /// <summary>OnEnterFullScreenMode from <paramref name="generation"/>. Also accepts the control's own Ctrl+Alt+Break.</summary>
    public bool OnEntered(int generation)
    {
        if (!_isCurrentGeneration(generation) || (Generation == generation && IsEntered))
        {
            return false;
        }
        if (!IsActive)
        {
            _display.SuspendForFullScreen();
        }
        Generation = generation;
        IsEntered = true;
        _unconfirmedPolls = 0;
        // Entered by the control's own Ctrl+Alt+Break although protection couldn't be established before connecting.
        ExitRequired = !IsProtected(generation);
        ExitReason = ExitRequired ? PrivateLabelExitMessage : null;
        _privateExitFailureLogged = false;
        if (ExitRequired)
        {
            _log("an unprotected temporary session entered full screen; leaving it.");
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Asks the control to leave a full screen that <see cref="ExitRequired"/> flagged. Never from a native callback.
    /// Returns whether the request was accepted; the flag stays until the control has left.
    /// </summary>
    public bool RequestPrivateExit()
    {
        if (!ExitRequired)
        {
            return false;
        }
        try
        {
            _control.SetFullScreen(false);
            return true;
        }
        catch (RdpClientException exception)
        {
            // Repeated from every poll until the control leaves; logged once per entry.
            if (!_privateExitFailureLogged)
            {
                _privateExitFailureLogged = true;
                _log($"leaving full screen failed{Code(exception)}; RDPlex keeps asking.");
            }
            return false;
        }
    }

    /// <summary>
    /// OnLeaveFullScreenMode from <paramref name="generation"/>. A connected session gets one display update so it fits
    /// the tab again; a duplicate or stale event changes nothing.
    /// </summary>
    public bool OnLeft(int generation, bool connected)
    {
        if (!IsActive || Generation != generation || !_isCurrentGeneration(generation))
        {
            return false;
        }
        Clear(resync: connected);
        return true;
    }

    /// <summary>
    /// Best effort before a disconnect, reconnect, replacement or close: asks the control to leave full screen. The
    /// state is cleared by the control's event, or by <see cref="Reset"/>.
    /// </summary>
    public bool RequestExit()
    {
        if (!IsActive)
        {
            return false;
        }
        try
        {
            _control.SetFullScreen(false);
        }
        catch (RdpClientException exception)
        {
            _log($"leaving full screen failed{Code(exception)}.");
        }
        return true;
    }

    /// <summary>The session ended or its control generation is being released: back to windowed, without a display update.</summary>
    public void Reset()
    {
        if (IsActive)
        {
            Clear(resync: false);
        }
    }

    /// <summary>
    /// Watchdog from the poll timer (never a native callback): recovers a lost enter or leave event from the control's
    /// FullScreen property, and gives up a request the control never confirmed.
    /// </summary>
    public void Reconcile(int generation, bool connected)
    {
        if (!IsActive || Generation != generation || !_isCurrentGeneration(generation))
        {
            return;
        }
        var actual = _control.ReadFullScreen();
        if (actual == true)
        {
            if (!IsEntered)
            {
                OnEntered(generation);
            }
            return;
        }
        if (IsEntered)
        {
            // Confirmed full screen ends only on a definite answer: a failed read may be transient.
            if (actual == false)
            {
                _log("the control left full screen without reporting it.");
                OnLeft(generation, connected);
            }
            return;
        }
        // Unconfirmed: bounded whether the property reads false or can't be read at all.
        if (++_unconfirmedPolls >= UnconfirmedPollLimit)
        {
            _log("the control didn't confirm full screen; the session stays in its tab.");
            Clear(resync: false);
        }
    }

    private void Clear(bool resync, bool notify = true)
    {
        Generation = 0;
        IsEntered = false;
        ExitRequired = false;
        _unconfirmedPolls = 0;
        _display.ResumeAfterFullScreen(resync);
        if (notify)
        {
            Changed?.Invoke();
        }
    }

    private static string Code(RdpClientException exception) =>
        exception.InnerException is { } inner ? $" (0x{inner.HResult:X8})" : "";
}
