using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.CSharp.RuntimeBinder;

namespace RDCM;

/// <summary>
/// One session tab's Remote Desktop host: a stable container (the child of the tab's WindowsFormsHost) that owns the
/// logical session and display preferences, and holds one native ActiveX control generation at a time. Connection
/// lifecycle decisions live in <see cref="RdpConnectionController"/>, which can ask for the native control to be
/// replaced (the only way to end its own reconnection at once); this class performs the replacement on the UI thread.
/// </summary>
public sealed class EmbeddedRdpControl : Panel, IFullScreenTarget, IFocusReleaseSource, ISessionReconnectTarget
{
    private const string RdpClientClassId = "{8B918B82-7985-4C24-89DF-C33AD2BBFBCD}";
    private const int TransitionPollInterval = 250;
    private const int SteadyPollInterval = 1000;

    private readonly RdpConnectionController _controller;
    private readonly RdpControlSlot<NativeRdpControl> _slot;
    private readonly RemoteDisplayCoordinator _display;
    private readonly System.Windows.Forms.Timer _pollTimer;
    private readonly System.Windows.Forms.Timer _resizeTimer;
    private readonly SessionFullScreen _fullScreen;
    private readonly RdpMessageGuard _messageGuard;
    private bool _fullScreenExitScheduled;
    private RdpSessionState _lastPublishedState = RdpSessionState.Created;
    private bool _pendingWorkScheduled;
    private int _lastStaleGenerationLogged;
    private int _faultedGeneration;
    private bool _disposed;
    // B3: the control generation connected to span every monitor in full screen (0 when none), and the window that holds
    // the control while it does.
    private int _spanningGeneration;
    private SpanningWindow? _spanning;
    private long _spanningShownAt;
    private bool _spanningReadFailureLogged;

    // B3: how long after entering a layout that doesn't match the local monitors is taken as the host's answer.
    private const int SpanningSettleMilliseconds = 3000;
    // B3: how long a host has to lay out every monitor before RDPlex asks it to fill the one full screen covers.
    private const int FullScreenFitDelayMilliseconds = 6000;

    /// <summary>Raised (in order) whenever the session state or status text changes.</summary>
    public event Action<RdpSessionSnapshot>? SessionChanged;

    /// <summary>
    /// A display change failed and the requested settings went back to the ones the session uses. The flag says whether
    /// to tell the user: a failure is reported once until a display change succeeds again.
    /// </summary>
    public event Action<string, bool>? DisplayError;

    /// <summary>Raised, with whether the session is now full screen, when it enters or leaves the control's own full screen.</summary>
    public event Action<bool>? FullScreenChanged;

    /// <summary>
    /// The current control generation released keyboard focus (Ctrl+Alt+Left or Ctrl+Alt+Right in the session), with that
    /// generation and where focus should go. Raised inside the native callback: the receiver only schedules the move.
    /// </summary>
    public event Action<int, FocusReleaseTarget>? FocusReleased;

    public RdpSessionSnapshot Snapshot => _controller.Snapshot;
    public bool HasActiveSession => _controller.HasActiveSession;

    /// <summary>True while the control shows its own sign-in dialog. The control must not be disposed until it closes.</summary>
    public bool IsNativeDialogOpen => _controller.NativeDialogOpen;
    public RemoteResolution RequestedResolution => _display.Resolution;
    public RemoteScale RequestedScale => _display.Scale;
    public RemoteResolution ActiveResolution => _display.ActiveResolution;
    public RemoteScale ActiveScale => _display.ActiveScale;

    /// <summary>Display updates sent to the connected session. Diagnostics only.</summary>
    public int DisplayUpdatesSent => _display.UpdatesSent;

    /// <summary>The desktop size the remote session last reported, from the current control. Diagnostics only.</summary>
    public (int Width, int Height)? RemoteDesktopSize { get; private set; }

    /// <summary>E6: the current control's work windows that this session's guard holds. Diagnostics and tests only.</summary>
    internal IReadOnlyCollection<IntPtr> GuardedControlWindows => _messageGuard.WorkWindows;

    /// <summary>The current native control generation (0 when there is none). Diagnostics only.</summary>
    public int ControlGeneration => _slot.Current?.Generation ?? 0;

    /// <summary>Full screen was requested, or the control reported it, for the current generation.</summary>
    public bool IsFullScreen => _fullScreen.IsActive;

    /// <summary>Why full screen was left without being asked (a temporary session's private label), or null.</summary>
    public string? FullScreenExitReason => _fullScreen.ExitReason;

    /// <summary>Why full screen can't be entered now (for a tooltip or the status bar), or null when it can.</summary>
    public string? FullScreenUnavailableReason(bool closing) =>
        SessionFullScreen.UnavailableReason(_disposed ? RdpSessionState.Disposed : _controller.State, closing,
            IsFullScreenReady, _fullScreen.IsActive) ??
        (_fullScreen.IsWindowedOnly(_slot.Current?.Generation ?? 0) ? SessionFullScreen.PrivateLabelUnavailableMessage : null);

    /// <summary>Full screen needs the current generation started and its events connected, to know when it ends.</summary>
    private bool IsFullScreenReady => !_disposed && _controller.NativeEventsAvailable &&
                                      _slot.Current is { Started: true, IsHandleCreated: true };

    private bool IsSessionConnected => _controller.State == RdpSessionState.Connected;

    /// <summary>States in which the control may stay full screen (it keeps the session up while it reconnects).</summary>
    private bool IsFullScreenSessionState =>
        _controller.State is RdpSessionState.Connected or RdpSessionState.AutoReconnecting;

    public EmbeddedRdpControl(SessionIdentity identity)
    {
        _controller = new RdpConnectionController(identity, new NativeClient(this), log: AppLog.Warning);
        _controller.Changed += OnControllerChanged;
        _slot = new RdpControlSlot<NativeRdpControl>(generation => new NativeRdpControl(this, generation), LogControl);
        _pollTimer = new System.Windows.Forms.Timer { Interval = TransitionPollInterval };
        _pollTimer.Tick += (_, _) => Poll();
        _resizeTimer = new System.Windows.Forms.Timer { Interval = RemoteDisplayCoordinator.SettleDelayMilliseconds };
        _display = new RemoteDisplayCoordinator(
            new DisplayClient(this),
            () => !_disposed && IsSessionConnected,
            () =>
            {
                _resizeTimer.Stop();
                _resizeTimer.Start();
            },
            () => new SessionAreaMetrics(Width, Height, Dpi.IsPlausible(DeviceDpi) ? new Dpi(DeviceDpi) : Dpi.Default));
        _display.StatusChanged += message => _controller.UpdateConnectedMessage(message);
        _display.UpdateFailed += ReportDisplayError;
        _fullScreen = new SessionFullScreen(new FullScreenClient(this), _display, _slot.IsCurrent,
            message => AppLog.Warning($"Session {_controller.Identity.SessionId}: {message}"),
            () => _controller.Identity.IsTransient);
        // First, so the control is back in its tab before anything else reacts to the end of full screen.
        _fullScreen.Changed += () =>
        {
            if (!_fullScreen.IsActive)
            {
                ReturnFromSpanning();
            }
        };
        _fullScreen.Changed += () => FullScreenChanged?.Invoke(_fullScreen.IsActive);
        _resizeTimer.Tick += (_, _) =>
        {
            _resizeTimer.Stop();
            _display.OnSettleDelayElapsed();
        };
        Dock = DockStyle.Fill;
        BackColor = System.Drawing.Color.FromArgb(20, 21, 23);
        // E6: a native error from the control's own windows ends only this session.
        // While full screen on all monitors the control is in the spanning window, which the guard then covers instead.
        _messageGuard = new RdpMessageGuard(
            () => _disposed || !IsHandleCreated ? IntPtr.Zero : _spanning is { IsHandleCreated: true } spanning ? spanning.Handle : Handle,
            OnNativeWindowError);
        // The first generation's ActiveX control is created with its window (see EnsureHandle).
        _slot.TryCreate();
    }

    /// <summary>
    /// Physical size and DPI of the tab's session area, measured from WPF layout. Used for the fit-to-tab resolution
    /// (also while the native surface is hidden, for example during connection setup) and the session's display scale.
    /// </summary>
    public void SetSessionArea(SessionAreaMetrics area)
    {
        if (!_disposed)
        {
            _display.SetSessionArea(area);
        }
    }

    /// <summary>The session area last reported (or the control's own size before layout). Diagnostics only.</summary>
    public SessionAreaMetrics SessionArea => _display.Area;

    public void DisconnectSession()
    {
        if (_disposed)
        {
            return;
        }
        // Leave full screen first, so the session ends in its tab with focus in RDCM.
        _fullScreen.RequestExit();
        if (_controller.Disconnect())
        {
            UpdatePolling();
            SchedulePendingWork();
        }
    }

    /// <summary>
    /// Creates the native window while the host is hidden. WinForms never creates handles for invisible
    /// controls, and the session surface stays hidden until the connection is established.
    /// </summary>
    public void EnsureHandle()
    {
        if (_disposed || IsDisposed)
        {
            return;
        }
        try
        {
            if (!IsHandleCreated)
            {
                _ = Handle;
            }
            if (_slot.Current is { IsHandleCreated: false })
            {
                CallControl("creating its window", native => native.Handle);
            }
        }
        catch (SEHException exception)
        {
            // E6: reported (generation 0: whichever control this panel was creating); only this session ends.
            ReportNativeError(0, exception, "creating its window");
        }
    }

    public void ReconnectSession() => ReconnectWithIdentity(null);

    public void ReconnectWithIdentity(SessionIdentity? identity)
    {
        if (_disposed)
        {
            return;
        }
        _fullScreen.RequestExit();
        if (_controller.Reconnect(identity))
        {
            UpdatePolling();
            SchedulePendingWork();
        }
    }

    /// <summary>Moves keyboard focus into the remote desktop. False after a native error, which ends only this session.</summary>
    public bool FocusRemoteDesktop()
    {
        try
        {
            return !_disposed && _slot.Current is not null && CallControl("moving keyboard focus into it", native => native.Focus());
        }
        catch (SEHException)
        {
            return false;
        }
    }

    /// <summary>
    /// R1-D4: once the control has entered full screen, activates its full-screen window, which has keyboard focus but
    /// isn't the foreground window (<see cref="SessionFullScreen.WindowToActivateAfterEntering"/>). The input window can
    /// belong to another thread, so the focus of the main window's thread is read with GetGUIThreadInfo. Not for a session
    /// RDCM is about to take out of full screen (an unprotected temporary session).
    /// </summary>
    public bool ActivateFullScreenWindow(IntPtr main)
    {
        if (_disposed || !_fullScreen.IsEntered || _fullScreen.ExitRequired || main == IntPtr.Zero)
        {
            return false;
        }
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        var thread = GetWindowThreadProcessId(main, out _);
        var focusRoot = thread != 0 && GetGUIThreadInfo(thread, ref info) && info.Focus != IntPtr.Zero
            ? GetAncestor(info.Focus, GaRoot) : IntPtr.Zero;
        var window = SessionFullScreen.WindowToActivateAfterEntering(main, GetForegroundWindow(), focusRoot, IsOwnWindow(focusRoot));
        if (window == IntPtr.Zero)
        {
            return false;
        }
        bool activated;
        try
        {
            // Activation is sent to the control's full-screen window, which runs its window procedure.
            activated = CallControl("activating its full-screen window", _ => SetForegroundWindow(window));
        }
        catch (Exception exception) when (exception is SEHException or InvalidOperationException)
        {
            return false;
        }
        AppLog.Information($"Session {_controller.Identity.SessionId}: full-screen window {(activated ? "activated" : "not activated")}.");
        return activated;
    }

    /// <summary>The foreground window belongs to this process (RDCM, or the control's window inside it).</summary>
    public static bool ForegroundIsOwn() => IsOwnWindow(GetForegroundWindow());

    /// <summary>
    /// R1-D4: makes RDCM's main window the foreground window again after this session's full screen, when the foreground
    /// was left on the control's window, now a child inside the tab. SetActiveWindow is the fallback for this thread's own
    /// window. Returns whether the main window is the foreground window afterwards. Deactivating the control's window runs
    /// its window procedure, so a native error there ends only this session.
    /// </summary>
    public bool ActivateMainWindow(IntPtr main)
    {
        if (main == IntPtr.Zero || _disposed)
        {
            return false;
        }
        bool Activate()
        {
            if (GetForegroundWindow() != main)
            {
                SetForegroundWindow(main);
            }
            if (GetForegroundWindow() != main)
            {
                SetActiveWindow(main);
            }
            return GetForegroundWindow() == main;
        }
        if (_slot.Current is null)
        {
            return Activate();
        }
        try
        {
            return CallControl("making RDPlex the active window again", _ => Activate());
        }
        catch (SEHException)
        {
            return false;
        }
    }

    private static bool IsOwnWindow(IntPtr window) =>
        window != IntPtr.Zero && GetWindowThreadProcessId(window, out var process) != 0 && process == (uint)Environment.ProcessId;

    /// <summary>
    /// Asks the control to show the connected session full screen: in its own full screen on the monitor RDCM is on, or,
    /// when the connection spans every monitor (B3), in RDCM's borderless window across them. Leaving it (Ctrl+Alt+Break
    /// or the connection bar's Restore) returns to this tab without reconnecting. Returns null when requested, otherwise
    /// a message for the user.
    /// </summary>
    public string? EnterFullScreen(bool closing)
    {
        if (FullScreenUnavailableReason(closing) is { } reason)
        {
            return reason;
        }
        var result = _fullScreen.Enter(_slot.Current?.Generation ?? 0, _controller.State, IsFullScreenReady,
            SessionFullScreen.ConnectionBarText(_controller.Identity));
        if (result is null)
        {
            AppLog.Information($"Session {_controller.Identity.SessionId}: full screen requested.");
        }
        return result;
    }

    /// <summary>OnEnterFullScreenMode or OnLeaveFullScreenMode from a control generation. Nothing escapes into COM.</summary>
    private void OnNativeFullScreenChanged(int generation, bool entered)
    {
        try
        {
            if (_disposed)
            {
                return;
            }
            var changed = false;
            if (!_slot.Route(generation, () => changed = entered
                    ? _fullScreen.OnEntered(generation)
                    : _fullScreen.OnLeft(generation, IsSessionConnected)))
            {
                LogStaleEvent(generation);
                return;
            }
            if (changed)
            {
                AppLog.Information($"Session {_controller.Identity.SessionId}: {(entered ? "entered" : "left")} full screen.");
            }
            if (entered && (!IsFullScreenSessionState || _fullScreen.ExitRequired))
            {
                ScheduleFullScreenExit();
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            AppLog.Error($"Handling a Remote Desktop full-screen event failed (0x{exception.HResult:X8}).");
        }
    }

    /// <summary>
    /// OnFocusReleased from a control generation (B4): only the current generation raises <see cref="FocusReleased"/>, and
    /// the direction value is logged so the documented mapping can be confirmed. Nothing escapes into COM.
    /// </summary>
    private void OnNativeFocusReleased(int generation, int direction)
    {
        try
        {
            if (_disposed)
            {
                return;
            }
            if (!_slot.Route(generation, static () => { }))
            {
                LogStaleEvent(generation);
                return;
            }
            var target = SessionFocusRelease.TargetFor(direction);
            AppLog.Information($"Session {_controller.Identity.SessionId}: the remote desktop released keyboard focus (direction " +
                               $"{direction}{(SessionFocusRelease.IsKnownDirection(direction) ? "" : ", not recognised")}; {target}).");
            FocusReleased?.Invoke(generation, target);
        }
        catch (Exception exception)
        {
            // Nothing may escape into COM, not even a failure to log this one (the sink contains it as well).
            try
            {
                AppLog.Error($"Handling a Remote Desktop focus release failed (0x{exception.HResult:X8}).");
            }
            catch
            {
                // Dropped: focus stays where it is.
            }
        }
    }

    /// <summary>
    /// The session stopped being connected while full screen (for example the connection dropped). Leaves full screen
    /// outside the native callback that reported it, so the tab's state panel shows with focus back in RDCM.
    /// </summary>
    private void ScheduleFullScreenExit()
    {
        if (_disposed || _fullScreenExitScheduled)
        {
            return;
        }
        _fullScreenExitScheduled = true;
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(() =>
            {
                _fullScreenExitScheduled = false;
                if (_disposed)
                {
                    return;
                }
                if (!IsFullScreenSessionState)
                {
                    LeaveFullScreenNow();
                    return;
                }
                // Entered unprotected: ask to leave. Poll asks again until the control's leave event (or the watchdog)
                // confirms it, which re-syncs once.
                _fullScreen.RequestPrivateExit();
            }));
    }

    /// <summary>B3: the current control generation was connected to span every monitor in full screen.</summary>
    private bool SpansMonitors => _spanningGeneration != 0 && _slot.Current?.Generation == _spanningGeneration;

    /// <summary>
    /// B3: OnRequestGoFullScreen or OnRequestLeaveFullScreen (container-handled full screen) from a generation. Only a
    /// generation that spans the monitors is followed, after the native callback, and from the control's FullScreen
    /// property rather than the event, so the order the requests arrive in doesn't matter. Nothing escapes into COM.
    /// </summary>
    private void OnNativeFullScreenRequested(int generation)
    {
        try
        {
            if (_disposed || generation != _spanningGeneration || !IsHandleCreated)
            {
                return;
            }
            BeginInvoke(new Action(() => FollowSpanning(generation)));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Nothing escapes into COM; the poll's watchdog still follows the control's full-screen state.
            AppLog.Warning($"Session {_controller.Identity.SessionId}: a full-screen request couldn't be followed (0x{exception.HResult:X8}).");
        }
    }

    /// <summary>
    /// OnEnterFullScreenMode or OnLeaveFullScreenMode. From a generation that spans the monitors they are followed after
    /// the callback, like its requests (B3), so the control never moves windows inside its own event.
    /// </summary>
    private void OnNativeFullScreenEvent(int generation, bool entered)
    {
        if (generation != 0 && generation == _spanningGeneration)
        {
            OnNativeFullScreenRequested(generation);
            return;
        }
        OnNativeFullScreenChanged(generation, entered);
    }

    private void FollowSpanningLater()
    {
        var generation = _spanningGeneration;
        BeginInvoke(new Action(() => FollowSpanning(generation)));
    }

    private void FollowSpanning(int generation)
    {
        try
        {
            if (_disposed || generation == 0 || generation != _spanningGeneration || !_slot.IsCurrent(generation))
            {
                return;
            }
            var actual = new FullScreenClient(this).ReadFullScreen();
            if (_fullScreen.IsActive)
            {
                if (actual == true && !_fullScreen.IsEntered)
                {
                    OnNativeFullScreenChanged(generation, entered: true);
                }
                else if (actual == false && _fullScreen.IsEntered)
                {
                    OnNativeFullScreenChanged(generation, entered: false);
                }
                return;
            }
            if (actual != true)
            {
                return;
            }
            // The control switched itself without RDCM asking: it does so while connecting, including after a host's
            // hand-over, and on Ctrl+Alt+Break in the tab. The session stays in its tab (RDCM's Full screen enters), and the
            // control goes back to windowed so its state matches the tab.
            CallClient("keeping it in its tab", client =>
            {
                client.FullScreen = false;
                return true;
            });
        }
        catch (Exception exception) when (NativeClient.IsNativeFailure(exception) || exception is RdpClientException)
        {
            // A native error was reported by CallClient and ends the session; anything else leaves the watchdog to follow.
            AppLog.Warning($"Session {_controller.Identity.SessionId}: following full screen on every monitor failed (0x{exception.HResult:X8}).");
        }
    }

    /// <summary>B3: moves the current control into the window across every monitor (created when needed).</summary>
    private void ShowSpanning()
    {
        if (_slot.Current is not { } native)
        {
            throw new RdpClientException("The Remote Desktop control was replaced. Try again.");
        }
        _spanning ??= new SpanningWindow(SessionFullScreen.ConnectionBarText(_controller.Identity), BackColor,
            () => BeginInvoke(new Action(() => _fullScreen.RequestExit())));
        _spanning.Present(native, IsHandleCreated ? GetAncestor(Handle, GaRoot) : IntPtr.Zero);
        _spanningShownAt = Environment.TickCount64;
        _spanningReadFailureLogged = false;
    }

    /// <summary>
    /// B3: the spanning window follows the monitors the host gave the session (<see cref="SpanningWindow.BoundsFor"/>): all
    /// of them, one, or the monitor RDCM is on. A layout that doesn't match is taken as the answer only once it has had
    /// time to settle, so full screen doesn't shrink while the control is still laying out every monitor.
    /// </summary>
    private void FitSpanningToLayout()
    {
        if (_spanning is not { IsDisposed: false } spanning || !_fullScreen.IsEntered || !SpansMonitors)
        {
            return;
        }
        try
        {
            var (matches, box) = CallClient<(bool, System.Drawing.Rectangle)>("reading the remote monitors", client =>
            {
                var monitors = (IMsRdpClientNonScriptable5)(object)client;
                monitors.GetRemoteMonitorLayoutMatchesLocal(out var same);
                monitors.GetRemoteMonitorsBoundingBox(out var left, out var top, out var right, out var bottom);
                return (same, System.Drawing.Rectangle.FromLTRB(left, top, right + 1, bottom + 1));
            });
            if (!matches && Environment.TickCount64 - _spanningShownAt < SpanningSettleMilliseconds)
            {
                return;
            }
            var bounds = SpanningWindow.BoundsFor(SystemInformation.VirtualScreen, [.. Screen.AllScreens.Select(screen => screen.Bounds)],
                Screen.FromHandle(GetAncestor(Handle, GaRoot)).Bounds, matches, box);
            if (spanning.Bounds != bounds)
            {
                spanning.Bounds = bounds;
                AppLog.Information($"Session {_controller.Identity.SessionId}: full screen covers {bounds.Width} × {bounds.Height} " +
                                   $"({(matches ? "every monitor" : "the monitors the computer gave")}).");
            }
            // A desktop smaller than the one monitor covered (the tab's, centred with black bars): ask the host to fill it,
            // later than the window follows, so a host still laying out every monitor isn't collapsed to one.
            if (SpanningWindow.ShowsSmallerDesktop(box.Size, bounds.Size)
                && Environment.TickCount64 - _spanningShownAt >= FullScreenFitDelayMilliseconds
                && MonitorLayout.GetMonitors().FirstOrDefault(monitor => monitor.Bounds == bounds) is { } covered)
            {
                _display.FitFullScreen(new SessionAreaMetrics(bounds.Width, bounds.Height, covered.Dpi));
            }
        }
        catch (Exception exception) when (NativeClient.IsNativeFailure(exception))
        {
            // Not known yet, or the control refused: the window stays where it is (logged once per full screen; the poll
            // asks again). A native error was reported by CallClient and ends the session.
            if (!_spanningReadFailureLogged)
            {
                _spanningReadFailureLogged = true;
                AppLog.Information($"Session {_controller.Identity.SessionId}: the remote monitors couldn't be read (0x{exception.HResult:X8}).");
            }
        }
    }

    /// <summary>B3: the control back in its tab and the spanning window closed. Repeated calls change nothing.</summary>
    private void ReturnFromSpanning()
    {
        if (_spanning is not { } spanning)
        {
            return;
        }
        _spanning = null;
        try
        {
            spanning.ReturnTo(this, _slot.Current);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A native error while moving the control (E6): only this session ends and its control is replaced. The window
            // still goes, without disposing the control, which its slot releases.
            AppLog.Warning($"Session {_controller.Identity.SessionId}: the control couldn't be moved back into its tab (0x{exception.HResult:X8}).");
            if (exception is SEHException native)
            {
                ReportNativeError(0, native, "moving it back into its tab");
            }
            try
            {
                spanning.Controls.Clear();
                spanning.Dispose();
            }
            catch (Exception inner) when (inner is not OutOfMemoryException)
            {
                AppLog.Warning($"Session {_controller.Identity.SessionId}: the full-screen window couldn't be closed (0x{inner.HResult:X8}).");
            }
        }
    }

    /// <summary>Asks the control to leave full screen and returns the session to windowed without a display update.</summary>
    private void LeaveFullScreenNow()
    {
        if (_fullScreen.IsActive)
        {
            _fullScreen.RequestExit();
            _fullScreen.Reset();
        }
    }

    /// <summary>Called when a generation's window exists; it starts once the current message has been handled.</summary>
    private void OnNativeHandleCreated(NativeRdpControl native)
    {
        BeginInvoke(new Action(() =>
        {
            if (_disposed || native.Started || !_slot.IsCurrent(native.Generation))
            {
                return;
            }
            native.Started = true;
            _controller.Start();
            UpdatePolling();
        }));
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        // Null only while the base constructor runs.
        _display?.OnControlResized();
    }

    /// <summary>
    /// A control generation's window is created while this panel is hidden (the session surface stays hidden until the
    /// connection is established, and a replacement is created while the session is ending). AxHost then hides the
    /// ActiveX window (OLEIVERB_HIDE) and never shows it again when the panel appears, so the remote desktop would stay
    /// blank until something activated the control. Shows it without activating it, so keyboard focus doesn't move.
    /// </summary>
    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible && !_disposed && _slot.Current is { IsHandleCreated: true } native &&
            (GetWindowLong(native.Handle, GwlStyle) & WsVisible) == 0)
        {
            ShowWindow(native.Handle, SwShowNoActivate);
        }
    }

    private const int GwlStyle = -16;
    private const int WsVisible = 0x10000000;
    private const int SwShowNoActivate = 8;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    private const uint GaRoot = 2;

    [StructLayout(LayoutKind.Sequential)]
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

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetActiveWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hwnd);

    /// <summary>The remote session reported its desktop size (it changed or the session started). Diagnostics only.</summary>
    private void OnRemoteDesktopSizeChanged(int generation, int width, int height)
    {
        if (_disposed || !_slot.IsCurrent(generation))
        {
            return;
        }
        RemoteDesktopSize = (width, height);
        AppLog.Information($"Session {_controller.Identity.SessionId}: the remote desktop reports {width} × {height}.");
        if (SpansMonitors)
        {
            // B3: the session laid itself out across the monitors again (a host's hand-over, or a reconnect) while in its
            // tab. Only queues a fit: the full-screen window follows the host's layout from the poll, outside this callback.
            _display.OnRemoteSizeAcrossMonitors(width, height);
        }
    }

    /// <summary>E6: the control raised a native error from one of its windows. Only this session ends; its control is replaced.</summary>
    private void OnNativeWindowError(SEHException exception, long failedDispatch)
    {
        if (_disposed)
        {
            return;
        }
        if (_slot.Current is { } native)
        {
            native.ConnectedAt = null;
        }
        _controller.OnNativeWindowError(exception.HResult, failedDispatch);
        UpdatePolling();
        SchedulePendingWork();
    }

    /// <summary>
    /// E6 tests only: runs at the start of each call into a session's control, with the session and what the call does,
    /// so a check can raise a native error there. RDCM never sets it.
    /// </summary>
    internal static Action<EmbeddedRdpControl, string>? BeforeNativeCallForTests { get; set; }

    /// <summary>
    /// E6: every call into the current control generation goes through here. A native error during the call is reported
    /// (see <see cref="ReportNativeError"/>) and rethrown, so the caller still handles the failed call as before.
    /// </summary>
    private T CallControl<T>(string during, Func<NativeRdpControl, T> call)
    {
        var native = _disposed ? null : _slot.Current;
        if (native is null)
        {
            throw new InvalidOperationException("The Remote Desktop control is not available.");
        }
        try
        {
            BeforeNativeCallForTests?.Invoke(this, during);
            return call(native);
        }
        catch (SEHException exception)
        {
            ReportNativeError(native.Generation, exception, during);
            throw;
        }
    }

    /// <summary>A call through the current control's automation interface; see <see cref="CallControl{T}"/>.</summary>
    private T CallClient<T>(string during, Func<dynamic, T> call) =>
        CallControl(during, native => call(native.GetOcx() ?? throw new InvalidOperationException("The Remote Desktop control is not available.")));

    /// <summary>
    /// E6: a call into control generation <paramref name="generation"/> (0 for the current one), or a message to its host
    /// window or to this panel, raised a native error. That control isn't trusted again: once the call or message has
    /// unwound, the session fails with E6's message (unless it had already ended) and the control is replaced, as for a
    /// native error from the control's own windows. Reported once per generation; one already released is ignored.
    /// </summary>
    private void ReportNativeError(int generation, SEHException exception, string during)
    {
        if (_disposed)
        {
            return;
        }
        var faulted = generation != 0 ? generation : _slot.Current?.Generation ?? 0;
        if (faulted != 0 && faulted == _faultedGeneration)
        {
            return;
        }
        _faultedGeneration = faulted;
        if (_slot.Current is { } native && native.Generation == faulted)
        {
            native.ConnectedAt = null;
        }
        AppLog.Error($"Session {_controller.Identity.SessionId}: the Remote Desktop control raised a native error while {during}. " +
                     "Only its session ends.", exception);
        // Caught here, the error didn't end the guarded message it happened in (if any), so a sign-in window that message
        // showed may still be open: reported without a message number, the replacement waits for that window to close.
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Normal,
            new Action(() =>
            {
                if (!_disposed && (faulted == 0 || _slot.IsCurrent(faulted)))
                {
                    OnNativeWindowError(exception, failedDispatch: 0);
                }
            }));
    }

    /// <summary>
    /// E6: a message to this panel, the control's parent, runs Windows Forms' window procedure, which would hand a native
    /// error (for example from the control while the panel lays it out) to Windows Forms' error dialog. It ends only
    /// this session instead.
    /// </summary>
    protected override void WndProc(ref Message m)
    {
        try
        {
            base.WndProc(ref m);
        }
        catch (SEHException exception)
        {
            ReportNativeError(0, exception, $"handling message 0x{m.Msg:X4} for its tab's panel");
        }
    }

    /// <summary>Delivers a native event to the controller only if it came from the current control generation.</summary>
    private void DispatchNativeEvent(int generation, Action<RdpConnectionController> handler)
    {
        if (_disposed)
        {
            return;
        }
        if (!_slot.Route(generation, () => Deliver(handler)))
        {
            LogStaleEvent(generation);
            return;
        }
        UpdatePolling();
        SchedulePendingWork();
    }

    private void Deliver(Action<RdpConnectionController> handler)
    {
        try
        {
            handler(_controller);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Never let a managed exception escape into the ActiveX control.
            AppLog.Error($"Handling a Remote Desktop event failed (0x{exception.HResult:X8}).");
        }
    }

    /// <summary>
    /// This control generation has just connected, also when its session had been cancelled meanwhile: it isn't destroyed
    /// right away (see <see cref="SettlingControls"/>).
    /// </summary>
    internal void NoteConnected(int generation)
    {
        if (!_disposed && _slot.Current is { } native && native.Generation == generation)
        {
            native.ConnectedAt = Environment.TickCount64;
        }
    }

    /// <summary>
    /// Answers the control's OnAutoReconnecting question synchronously. A released generation, or any error, is told
    /// to stop.
    /// </summary>
    private bool ContinueAutoReconnect(int generation, int attempt)
    {
        if (_disposed || !_slot.IsCurrent(generation))
        {
            LogStaleEvent(generation);
            return false;
        }
        // A control that is reconnecting ignores a disconnect; only destroying it ends that, so it never waits.
        _slot.Current!.ConnectedAt = null;
        try
        {
            return _controller.OnNativeAutoReconnectDecision(attempt);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            AppLog.Error($"Deciding whether Remote Desktop may keep reconnecting failed (0x{exception.HResult:X8}).");
            return false;
        }
        finally
        {
            UpdatePolling();
            SchedulePendingWork();
        }
    }

    private void LogStaleEvent(int generation)
    {
        if (_lastStaleGenerationLogged == generation)
        {
            return;
        }
        _lastStaleGenerationLogged = generation;
        AppLog.Warning($"Session {_controller.Identity.SessionId}: ignored an event from released Remote Desktop control generation {generation}.");
    }

    private void LogControl(string message, Exception? exception) =>
        AppLog.Warning(exception is null ? $"Session {_controller.Identity.SessionId}: {message}" :
            $"Session {_controller.Identity.SessionId}: {message} Error 0x{exception.HResult:X8}.");

    /// <summary>
    /// Runs a pending replacement or reconnect outside native callbacks. Background priority: the accepted state (for
    /// example "Disconnecting…") is shown before a control is released.
    /// </summary>
    private void SchedulePendingWork()
    {
        if (_disposed || _pendingWorkScheduled || !_controller.HasPendingWork)
        {
            return;
        }
        _pendingWorkScheduled = true;
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(() =>
            {
                _pendingWorkScheduled = false;
                Poll();
            }));
    }

    private void Poll()
    {
        if (_disposed)
        {
            return;
        }
        _controller.Poll();
        if (_fullScreen.IsActive && _slot.Current is { } native)
        {
            _fullScreen.Reconcile(native.Generation, IsSessionConnected);
            _fullScreen.RequestPrivateExit();
            FitSpanningToLayout();
        }
        UpdatePolling();
    }

    private void UpdatePolling()
    {
        if (_disposed || !_controller.NeedsPolling)
        {
            _pollTimer.Stop();
            return;
        }
        var interval = _controller.State is RdpSessionState.Connected
            or RdpSessionState.Disconnected or RdpSessionState.Failed
            ? SteadyPollInterval
            : TransitionPollInterval;
        if (_pollTimer.Interval != interval)
        {
            _pollTimer.Interval = interval;
        }
        _pollTimer.Start();
    }

    private void OnControllerChanged(RdpSessionSnapshot snapshot)
    {
        var enteredConnected = snapshot.State == RdpSessionState.Connected &&
                               _lastPublishedState != RdpSessionState.Connected;
        _lastPublishedState = snapshot.State;
        SessionChanged?.Invoke(snapshot);
        if (_fullScreen.IsActive && !IsFullScreenSessionState)
        {
            ScheduleFullScreenExit();
        }
        if (!enteredConnected)
        {
            return;
        }

        NoteConnected(ControlGeneration);
        if (_spanning is not null)
        {
            // B3: an auto-reconnect in full screen lays out the monitors again; as on entering, the window follows a smaller
            // layout only after the settle time, and the host is asked to fill one monitor only after the fit delay.
            _spanningShownAt = Environment.TickCount64;
        }
        _display.OnConnected();
    }

    public bool SetResolution(RemoteResolution resolution) => _display.SetResolution(resolution);

    /// <summary>B8: where Windows key combinations go, set before each connection this tab makes.</summary>
    public WindowsKeyTarget WindowsKeys { get; private set; }

    public void SetWindowsKeys(WindowsKeyTarget target) => WindowsKeys = target;

    /// <summary>
    /// O1: whether Ctrl+Alt+arrow keys leave the session (a setting, off by default). Chosen when the tab opens and kept: a
    /// control that connected with it doesn't give it up for its next connection, even when told to (live, 23 December 2026).
    /// </summary>
    public bool ArrowKeysLeaveSession { get; private set; }

    public void SetArrowKeysLeaveSession(bool leave) => ArrowKeysLeaveSession = leave;

    /// <summary>O1: before Windows 11 22H2 these keys always leave a session, and there is no choice to make.</summary>
    internal static bool ArrowKeysAlwaysLeave { get; } = !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);

    /// <summary>B3: the monitors full screen covers, set before each connection this tab makes.</summary>
    public FullScreenMonitors Monitors { get; private set; }

    public void SetMonitors(FullScreenMonitors monitors) => Monitors = monitors;

    public bool SetScale(RemoteScale scale) => _display.SetScale(scale);

    private void ReportDisplayError(string message, Exception exception, bool notifyUser)
    {
        AppLog.Warning($"Display change failed (0x{exception.HResult:X8}).");
        _controller.UpdateConnectedMessage(message);
        // Always raised: the settings went back to the last confirmed ones, so the toolbar must show them again even
        // when the user isn't told again.
        DisplayError?.Invoke(message, notifyUser);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            // Same order as before control replacement existed (live-verified to end auto-reconnect at once): the
            // controller asks a connected control to disconnect, then events are detached and the control released.
            // A full-screen session is asked to leave full screen first (best effort).
            _fullScreen.RequestExit();
            ReturnFromSpanning();
            MoveFocusOutOfControl();
            _controller.Shutdown();
            _disposed = true;
            _pollTimer.Dispose();
            _resizeTimer.Dispose();
            _controller.Changed -= OnControllerChanged;
            _slot.Release(requestDisconnect: false);
            _messageGuard.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>
    /// Keyboard focus leaves the current control for RDPlex's window before the control is asked to disconnect and released.
    /// Released without having lost focus, a connected control kept its session's memory for good: about 100 MB, 70 to 90
    /// handles and a GDI object per closed tab, even when released only once it no longer reported a connection. Seeing
    /// focus leave first is enough, even though WPF hands focus straight back to the session's host: none of that growth
    /// remained (hosted soak, 21 December 2026).
    /// </summary>
    private void MoveFocusOutOfControl()
    {
        if (!IsHandleCreated || _slot.Current is not { ContainsFocus: true })
        {
            return;
        }
        // WM_KILLFOCUS reaches the control's own windows here, outside the slot's guarded release: a native error is
        // reported and the close goes on.
        try
        {
            CallControl("moving keyboard focus out before release", _ => SetFocus(GetAncestor(Handle, GaRoot)));
        }
        catch (SEHException)
        {
        }
    }

    /// <summary>Releases the current control generation and creates a fresh, disconnected one (UI thread only).</summary>
    private bool ReplaceNativeControl()
    {
        if (_disposed)
        {
            return false;
        }
        var previous = _slot.Current?.Generation ?? 0;
        // The released generation's full screen goes with it; a fresh control always starts windowed.
        LeaveFullScreenNow();
        // Its work windows go with it too; the fresh control's are claimed when its window is created.
        _messageGuard.ForgetControlWindows();
        var replaced = _slot.Replace();
        AppLog.Warning($"Session {_controller.Identity.SessionId}: Remote Desktop control generation {previous} released; " +
                       (replaced ? $"generation {_slot.Current!.Generation} created." : "no new generation could be created."));
        return replaced;
    }

    /// <summary>
    /// B7: sets the administrative session before a connection and reads it back. A connection the tab describes as
    /// administrative never goes to an ordinary session (which a Connection Broker could send elsewhere), and an ordinary
    /// one never keeps an earlier connection's administrative session: either stops the connection with a message.
    /// </summary>
    internal static void ApplyAdminSession(bool requested, Func<bool, bool> write, Func<bool?> read)
    {
        var accepted = write(requested);
        if ((requested && !accepted) || read() is bool value && value != requested)
        {
            throw new RdpClientException(requested
                ? "Remote Desktop didn't accept the administrative session for this connection. The connection was stopped."
                : "Remote Desktop kept the administrative session of an earlier connection. Close the tab and connect again.");
        }
    }

    /// <summary>B10: the control's automatic reconnection: whether it's on, and how many attempts it makes.</summary>
    internal readonly record struct ReconnectSettings(bool Enabled, int MaxAttempts);

    /// <summary>
    /// B10: sets how many times Remote Desktop tries to restore a dropped session; 0 turns automatic reconnection off.
    /// Without a number nothing is written, so the control keeps its own setting (5 attempts, on, on Windows 11 and
    /// Windows Server 2022): a control that already had a number is replaced by a fresh one first (see the controller),
    /// so RDCM never reads or puts back a control's setting. The setting doesn't protect anything: one the control
    /// refuses is logged and the connection goes ahead, as for the other session settings.
    /// </summary>
    internal static void ApplyReconnectAttempts(int? requested, Func<ReconnectSettings, bool> write)
    {
        if (requested is { } attempts && !write(new(attempts > 0, attempts)))
        {
            AppLog.Warning("Remote Desktop didn't accept this connection's maximum reconnect attempts.");
        }
    }

    /// <summary>B13: the RD Gateway values of the control's transport settings for one connection.</summary>
    internal readonly record struct GatewayTransport(string Hostname, uint UsageMethod, uint ProfileUsageMethod, uint CredsSource,
        uint CredSharing);

    // gatewayusagemethod (TSC_PROXY_MODE): 1 always through the gateway; 2, mstsc's "Bypass RD Gateway server for local
    // addresses", through the gateway only when a direct connection can't be made.
    private const uint GatewayAlways = 1;
    private const uint GatewayExceptLocalAddresses = 2;
    // gatewayprofileusagemethod 1: the settings given here, not the control's defaults (which a policy may set).
    private const uint GatewayExplicitSettings = 1;
    // gatewaycredentialssource 4: Windows asks which sign-in to use (mstsc's "Allow me to select later").
    private const uint GatewaySignInWindowsAsks = 4;

    internal static GatewayTransport? GatewayTransportFor(ProfileGateway? gateway) => gateway is null ? null :
        new(gateway.Address, gateway.BypassForLocalAddresses ? GatewayExceptLocalAddresses : GatewayAlways, GatewayExplicitSettings,
            GatewaySignInWindowsAsks, gateway.UseGatewaySignInForComputer ? 1u : 0u);

    /// <summary>
    /// B13: sets the RD Gateway before a connection and reads it back. A connection with a gateway connects only when the
    /// control reports every value as written (the host name in any case), so it never goes around the gateway because a
    /// value was refused, changed or can't be confirmed. A connection without one writes nothing, as before B13: the
    /// controller gives a fresh control to any attempt whose gateway changed (live, a reused control stays in
    /// Connecting), so this control never had one. If it reports one anyway, the connection stops. Either problem stops
    /// the connection with a message.
    /// </summary>
    internal static void ApplyGateway(ProfileGateway? gateway, Func<GatewayTransport, bool> write, Func<GatewayTransport?> read)
    {
        if (gateway is { IsValid: false })
        {
            throw new RdpClientException("This connection's RD Gateway isn't a valid computer name or IP address. Edit the connection and connect again.");
        }
        if (GatewayTransportFor(gateway) is { } requested)
        {
            if (!write(requested) || read() is not { } readBack || !SameGateway(readBack, requested))
            {
                throw new RdpClientException("Remote Desktop didn't accept the RD Gateway for this connection. The connection was stopped, so it doesn't go around the gateway.");
            }
            return;
        }
        if (read() is { ProfileUsageMethod: GatewayExplicitSettings, Hostname.Length: > 0 })
        {
            throw new RdpClientException("Remote Desktop kept the RD Gateway of an earlier connection. Close the tab and connect again.");
        }
    }

    private static bool SameGateway(GatewayTransport read, GatewayTransport written) =>
        string.Equals(read.Hostname, written.Hostname, StringComparison.OrdinalIgnoreCase) &&
        read with { Hostname = written.Hostname } == written;

    /// <summary>
    /// D2 (TD-04): whether Windows' sign-in prompt may offer "Remember me" for this connection. Only when the
    /// DisablePasswordSaving policy is not set or allows it; a policy that forbids it, or one that can't be read, keeps it
    /// off. Turning it on is optional (a control that refuses just doesn't offer it); a control that keeps it on when it
    /// must be off stops the connection, so RDCM never offers what the policy forbids.
    /// </summary>
    internal static void ApplyCredentialSaving(SecurityPolicyState passwordSaving, Func<bool, bool> write, Func<bool?> read)
    {
        var allowed = CredentialSavingAllowed(passwordSaving);
        write(allowed);
        if (!allowed && read() is not false)
        {
            throw new RdpClientException(
                "Remote Desktop didn't confirm that it won't offer to remember the sign-in, which must stay off under this PC's Windows policy. The connection was stopped.");
        }
    }

    /// <summary>D2: "Remember me" is offered only when the DisablePasswordSaving policy is not configured or allows saving.</summary>
    internal static bool CredentialSavingAllowed(SecurityPolicyState passwordSaving) =>
        passwordSaving is SecurityPolicyState.NotConfigured or SecurityPolicyState.Managed;

    /// <summary>
    /// E6: set before each connection (see NativeClient.ConfigureRedirection). Tests turn it off to reproduce the
    /// control's native error on a GNOME Remote Login hand-over.
    /// </summary>
    internal static bool PreferRedirectionServerName { get; set; } = true;

    /// <summary>IMsRdpPreferredRedirectionInfo from the control's type library (IUnknown-based; setter, then getter).</summary>
    [ComImport, Guid("fdd029f9-9574-4def-8529-64b521cccaa4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMsRdpPreferredRedirectionInfo
    {
        void SetUseRedirectionServerName([MarshalAs(UnmanagedType.VariantBool)] bool value);

        [return: MarshalAs(UnmanagedType.VariantBool)]
        bool GetUseRedirectionServerName();
    }

    /// <summary>
    /// One generation of the Remote Desktop ActiveX control. Its events carry its generation, so once it is released
    /// nothing it raises reaches the session. It is never reused.
    /// </summary>
    private sealed class NativeRdpControl(EmbeddedRdpControl owner, int generation)
        : AxHost(RdpClientClassId), IRdpControlInstance
    {
        private ConnectionPointCookie? _cookie;
        private SinkTarget? _sinkTarget;

        public int Generation { get; } = generation;
        internal RdpLocalResources ResourceOverrides = RdpLocalResources.Defaults;
        internal IReadOnlyList<RdpResourceObservation>? InitialResources;

        /// <summary>When it last connected; null if it never did, while it reconnects, and since it raised a native error.</summary>
        internal long? ConnectedAt;

        /// <summary>Its message-only windows, kept for the time after its session let it go.</summary>
        internal IReadOnlyCollection<IntPtr> WorkWindows = [];

        /// <summary>The session may use it: its window exists and its start has been processed.</summary>
        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Started { get; set; }

        public void Initialize()
        {
            Dock = DockStyle.Fill;
            BackColor = owner.BackColor;
            owner.Controls.Add(this);
            if (owner.IsHandleCreated)
            {
                // A replacement: create the ActiveX control now so the session has a usable control again.
                _ = Handle;
                if (GetOcx() is null)
                {
                    throw new InvalidOperationException("The Remote Desktop control was not created.");
                }
            }
        }

        public void RequestDisconnectIfActive()
        {
            if (!IsHandleCreated || GetOcx() is not { } ocx)
            {
                return;
            }
            dynamic client = ocx;
            if ((int)client.Connected != RdpConnectionController.NativeNotConnected)
            {
                client.Disconnect();
            }
        }

        /// <summary>
        /// The slot's last step. A control that connected a moment ago is destroyed a few seconds later instead: see
        /// <see cref="SettlingControls"/>.
        /// </summary>
        void IDisposable.Dispose()
        {
            if (!IsHandleCreated || !SettlingControls.Needed(ConnectedAt, Environment.TickCount64))
            {
                Dispose();
                return;
            }
            try
            {
                SettlingControls.Keep(this, IsConnected, WorkWindows);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                AppLog.Warning($"A Remote Desktop control couldn't be set aside and is released at once (0x{exception.HResult:X8}).");
                Dispose();
            }
        }

        private bool IsConnected()
        {
            try
            {
                return GetOcx() is { } ocx && (int)((dynamic)ocx).Connected != RdpConnectionController.NativeNotConnected;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return false;
            }
        }

        public void DetachEvents()
        {
            // The native control can keep its event sink after Unadvise, and through it the whole session, tab and native
            // control: one per closed tab (soak run of 21 December 2026). The sink stops reaching the session here, first,
            // so a failing or re-entrant Unadvise can't leave the link in place.
            if (_sinkTarget is { } target)
            {
                target.Owner = null;
            }
            _cookie?.Disconnect();
            _cookie = null;
        }

        protected override void CreateSink()
        {
            try
            {
                var ocx = GetOcx() ?? throw new InvalidOperationException("The Remote Desktop control was not created.");
                var generation = Generation;
                // The sink reaches the session only through the target, which DetachEvents clears.
                var target = _sinkTarget = new SinkTarget(owner);
                _cookie = new ConnectionPointCookie(ocx,
                    new RdpClientEventSink(
                        handler => target.Owner?.DispatchNativeEvent(generation, handler),
                        attempt => target.Owner?.ContinueAutoReconnect(generation, attempt) ?? false,
                        (width, height) => target.Owner?.OnRemoteDesktopSizeChanged(generation, width, height),
                        entered => target.Owner?.OnNativeFullScreenEvent(generation, entered),
                        direction => target.Owner?.OnNativeFocusReleased(generation, direction),
                        () => target.Owner?.OnNativeFullScreenRequested(generation),
                        () => target.Owner?.NoteConnected(generation)),
                    typeof(IMsTscAxEvents));
                owner._controller.NativeEventsAvailable = true;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                AppLog.Warning($"Remote Desktop events are unavailable (0x{exception.HResult:X8}). Using state polling.");
                owner._controller.NativeEventsAvailable = false;
                if (exception is SEHException native)
                {
                    owner.ReportNativeError(Generation, native, "connecting its events");
                }
            }
        }

        protected override void DetachSink() => DetachEvents();

        /// <summary>
        /// E6: Windows Forms subclasses the control's window, so a message to it runs the control's own window procedure
        /// behind Windows Forms', which would hand a native error to Windows Forms' error dialog. It ends only this
        /// session instead.
        /// </summary>
        protected override void WndProc(ref Message m)
        {
            try
            {
                base.WndProc(ref m);
            }
            catch (SEHException exception)
            {
                owner.ReportNativeError(Generation, exception, $"handling message 0x{m.Msg:X4} for its window");
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // E6: the control's work window was created with this window.
            owner._messageGuard.ClaimControlWindows();
            WorkWindows = [.. owner._messageGuard.WorkWindows];
            owner.OnNativeHandleCreated(this);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DetachEvents();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>The session an event sink reports to, until its control generation's events are detached.</summary>
    private sealed class SinkTarget(EmbeddedRdpControl owner)
    {
        public EmbeddedRdpControl? Owner = owner;
    }

    /// <summary>
    /// Sends display settings to the current control generation only; a released generation is never updated.
    /// </summary>
    private sealed class DisplayClient(EmbeddedRdpControl owner) : IRemoteDisplayClient
    {
        public void Apply(RemoteDisplaySettings settings)
        {
            if ((owner._disposed ? null : owner._slot.Current?.GetOcx()) is null)
            {
                throw new RemoteDisplayUpdateException("The Remote Desktop control is unavailable.");
            }
            try
            {
                owner.CallClient("changing the display settings", client =>
                {
                    client.UpdateSessionDisplaySettings(
                        (uint)settings.DesktopWidth,
                        (uint)settings.DesktopHeight,
                        settings.PhysicalWidthMillimeters,
                        settings.PhysicalHeightMillimeters,
                        0u,
                        settings.DesktopScaleFactor,
                        settings.DeviceScaleFactor);
                    client.AdvancedSettings9.SmartSizing = true;
                    return true;
                });
            }
            catch (SEHException exception)
            {
                // E6: reported by CallClient; the session ends, and the display settings go back meanwhile.
                throw new RemoteDisplayUpdateException("The Remote Desktop control stopped responding.", exception);
            }
            catch (COMException exception)
            {
                throw new RemoteDisplayUpdateException(
                    "The remote computer rejected the display change. It may not support dynamic resolution or scaling.", exception);
            }
            catch (InvalidComObjectException exception)
            {
                throw new RemoteDisplayUpdateException("The Remote Desktop control stopped responding.", exception);
            }
            catch (RuntimeBinderException exception)
            {
                throw new RemoteDisplayUpdateException(
                    "This version of Remote Desktop doesn't support changing display settings during a session.", exception);
            }
        }
    }

    /// <summary>Full screen on the current control generation only; native failures become <see cref="RdpClientException"/>.</summary>
    private sealed class FullScreenClient(EmbeddedRdpControl owner) : IFullScreenControl
    {
        public void SetConnectionBarText(string text) =>
            Invoke(control => RdpExtendedSettings.SetConnectionBarText(control, text), "The connection bar text couldn't be set.",
                "setting the connection bar text");

        public void SetFullScreen(bool fullScreen)
        {
            if (!owner.SpansMonitors)
            {
                Invoke(control =>
                {
                    dynamic client = control;
                    client.FullScreen = fullScreen;
                }, "Remote Desktop rejected the full-screen request.", "changing full screen");
                return;
            }
            // B3: the control moves into the spanning window before it goes full screen, and back into its tab when it
            // leaves, whatever the control answers. Its request events (or the poll's watchdog) confirm the change.
            if (!fullScreen)
            {
                try
                {
                    Invoke(control =>
                    {
                        dynamic client = control;
                        client.FullScreen = false;
                    }, "Remote Desktop rejected the full-screen request.", "changing full screen");
                }
                finally
                {
                    owner.ReturnFromSpanning();
                }
                return;
            }
            try
            {
                owner.ShowSpanning();
            }
            catch (Exception exception) when (exception is not (OutOfMemoryException or RdpClientException))
            {
                if (exception is SEHException native)
                {
                    owner.ReportNativeError(0, native, "moving it to full screen on every monitor");
                }
                owner.ReturnFromSpanning();
                throw new RdpClientException("Remote Desktop couldn't show this session on every monitor.", exception);
            }
            catch (RdpClientException)
            {
                owner.ReturnFromSpanning();
                throw;
            }
            try
            {
                Invoke(control =>
                {
                    dynamic client = control;
                    // Off first when the control already counts itself full screen: going full screen lays out every
                    // monitor again, after the display updates that fitted the session to its tab.
                    if ((bool)client.FullScreen)
                    {
                        client.FullScreen = false;
                    }
                    client.FullScreen = true;
                }, "Remote Desktop rejected the full-screen request.", "changing full screen");
            }
            catch
            {
                owner.ReturnFromSpanning();
                throw;
            }
            owner.FollowSpanningLater();
        }

        public bool RestrictToWindow()
        {
            var confirmed = false;
            Invoke(control => confirmed = RdpExtendedSettings.RestrictToWindow(control),
                "Remote Desktop could not confirm windowed mode.", "restricting it to its window");
            return confirmed;
        }

        public void SetFullScreenTitle(string title) => Invoke(control =>
        {
            dynamic client = control;
            client.FullScreenTitle = title;
        }, "The full-screen title couldn't be set.", "setting the full-screen title");

        public bool? ReadFullScreen()
        {
            try
            {
                return owner.CallClient("reading full screen", client => (bool)client.FullScreen);
            }
            catch (Exception exception) when (NativeClient.IsNativeFailure(exception))
            {
                return null;
            }
        }

        private void Invoke(Action<object> action, string message, string during) =>
            InvokeFullScreen(() => owner.CallClient(during, client =>
            {
                action((object)client);
                return true;
            }), message);
    }

    internal static void InvokeFullScreen(Action action, string message)
    {
        try
        {
            action();
        }
        catch (Exception exception) when (NativeClient.IsNativeFailure(exception) || exception is ArgumentException)
        {
            throw new RdpClientException(message, exception);
        }
    }

    /// <summary>Adapts the ActiveX automation interface; translates native failures to <see cref="RdpClientException"/>.</summary>
    private sealed class NativeClient(EmbeddedRdpControl owner) : IRdpNativeClient
    {
        public NativeSecurityObservation? SecurityObservation { get; private set; }

        public bool IsReady => !owner._disposed && owner._slot.Current is { Started: true, IsHandleCreated: true } native
                               && native.GetOcx() is not null;

        public bool ReplaceControl() => owner.ReplaceNativeControl();

        public int ReadConnectionState() =>
            Invoke(client => (int)client.Connected, "Couldn't read the connection state", "reading the connection state");

        public RdpAuthenticationType? ReadConnectedAuthenticationType()
        {
            try
            {
                return owner.CallClient("reading how the session signed in", client =>
                {
                    var value = (uint)client.AdvancedSettings9.AuthenticationType;
                    return value <= 3 ? (RdpAuthenticationType?)value : null;
                });
            }
            catch (Exception exception) when (IsNativeFailure(exception) || exception is OverflowException)
            {
                // A native error was reported by CallClient and ends the session; the sign-in method stays unknown.
                return null;
            }
        }

        public ServerAuthenticationStatus BeginConnect(SessionIdentity identity)
        {
            SecurityObservation = null;
            return Invoke(client => Connect((object)client, identity), "Remote Desktop couldn't start the connection", "connecting");
        }

        private ServerAuthenticationStatus Connect(dynamic client, SessionIdentity identity)
        {
            var instance = owner._slot.Current!;
            dynamic advanced = client.AdvancedSettings9;
            client.Server = identity.Host.Trim().TrimStart('[').TrimEnd(']');
            client.UserName = identity.Username.Trim();
            // From the session area and preferences as they are now: a fresh control after a move uses the current
            // monitor's pixels and device scale factor, and the remote scaling chosen for this session.
            var display = owner._display.SettingsForConnect();
            client.DesktopWidth = display.DesktopWidth;
            client.DesktopHeight = display.DesktopHeight;
            try
            {
                RdpExtendedSettings.SetScaleFactors((object)client, display.DesktopScaleFactor, display.DeviceScaleFactor);
            }
            catch (Exception exception) when (exception is InvalidCastException or COMException or ArgumentException)
            {
                AppLog.Warning($"The remote scaling couldn't be set before connecting (0x{exception.HResult:X8}).");
                owner._display.OnConnectScaleUnavailable();
            }
            var spans = ConfigureMonitors((object)client, (object)advanced, identity, instance.Generation);
            ConfigureFullScreenSupport((object)client, (object)advanced, RemoteDisplayOptions.KeyboardHookMode(owner.WindowsKeys), spans);
            ConfigureRedirection((object)client);
            // O1: older Windows doesn't know the property.
            if (owner.ArrowKeysLeaveSession && !ArrowKeysAlwaysLeave)
                TrySet(() => RdpExtendedSettings.SetAllowAxToContainerEvents((object)client, true), "Ctrl+Alt+arrow keys as the way out of the session");
            // B7: as mstsc /admin. Set on every connection, so a control that is reused after an edit doesn't keep it.
            ApplyAdminSession(identity.AdminSession,
                value => TrySet(() => advanced.ConnectToAdministerServer = value, "the administrative session"),
                () => TryRead(() => (bool?)advanced.ConnectToAdministerServer));
            // B13: on every connection too; a control only ever connects through one gateway, or none (see the controller).
            ApplyGateway(identity.Gateway,
                values => TrySet(() => WriteGateway((object)client, values), "the RD Gateway"),
                () => TryRead(() => ReadGateway((object)client)));
            // B10: on every connection too, so an edit applies in the same tab.
            ApplyReconnectAttempts(identity.ReconnectAttempts,
                values => TrySet(() => WriteReconnect((object)advanced, values), "the maximum reconnect attempts"));
            AppLog.Information($"Connecting with a {display.DesktopWidth} × {display.DesktopHeight} remote desktop; " +
                               $"desktop scale {display.DesktopScaleFactor}%, device scale {display.DeviceScaleFactor}%.");
            advanced.RDPPort = identity.Port;
            advanced.EnableCredSspSupport = true;
            // The control returns S_FALSE (not an error) when a policy overrides this, so read back what applies.
            advanced.AuthenticationLevel = (uint)ServerAuthentication.RequestedMode;
            var readBack = TryRead(() => (int?)(uint)advanced.AuthenticationLevel);
            var credSsp = TryRead(() => (bool?)advanced.EnableCredSspSupport);
            var policy = WindowsRdpPolicy.Read();
            // D2 (TD-04): Windows' own sign-in prompt may offer to remember the sign-in. Set on every connection, so a control
            // reused after the policy changed doesn't keep an earlier answer. RDCM never sees or stores the sign-in.
            ApplyCredentialSaving(policy.PasswordSaving,
                value => TrySet(() => RdpExtendedSettings.SetAllowCredentialSaving((object)client, value), "remembering the sign-in in Windows"),
                () => TryRead(() => (bool?)RdpExtendedSettings.GetAllowCredentialSaving((object)client)));
            var status = ServerAuthentication.Evaluate(ServerAuthentication.RequestedMode, readBack, policy.ServerIdentity);
            SecurityObservation = new(instance.Generation, credSsp, policy, [], status);

            int? Read(RdpResource resource) => ReadResource((object)client, (object)advanced, resource);
            bool Write(RdpResource resource, bool value) => WriteResource((object)advanced, resource, value);
            var requested = identity.LocalResources ?? RdpLocalResources.Defaults;
            if (!requested.IsValid)
            {
                throw new RdpClientException("This connection contains an unsupported local resource setting. Edit the connection before connecting.");
            }
            var previous = instance.ResourceOverrides;
            var firstAttempt = instance.InitialResources is null;
            var initial = instance.InitialResources ??= RdpRedirection.Apply(null, Read, Write);
            // Remember touched properties even if a later property prevents this attempt.
            instance.ResourceOverrides = previous.TrackOverrides(requested);
            var resources = firstAttempt && requested == RdpLocalResources.Defaults
                ? initial
                : RdpRedirection.Apply(requested, Read, Write, previous, initial);
            instance.ResourceOverrides = requested;
            SecurityObservation = new(instance.Generation, credSsp, policy, resources, status);
            advanced.SmartSizing = true;
            owner._fullScreen.ConnectSafely(instance.Generation, SessionFullScreen.ConnectionBarText(identity),
                () => client.Connect());
            return status;
        }

        /// <summary>
        /// B3 (TD-05): full screen on every monitor is container-handled with UseMultimon, because the control's own full
        /// screen covers one monitor even when the session has several. Set on every connection, off included, so a control
        /// reused after an edit doesn't keep it; a windowed-only generation keeps its restriction. Optional, like the other
        /// settings here: when the control refuses either, full screen covers one monitor. Returns whether it spans.
        /// </summary>
        private bool ConfigureMonitors(object client, dynamic advanced, SessionIdentity identity, int generation)
        {
            var windowedOnly = owner._fullScreen.IsWindowedOnly(generation);
            var spans = RemoteDisplayOptions.SpansMonitors(owner.Monitors, identity.IsTransient, windowedOnly) &&
                        TrySet(() => advanced.ContainerHandledFullScreen = 1, "full screen on every monitor") &&
                        TrySet(() => RdpExtendedSettings.SetUseMultimon(client, true), "the monitors for full screen");
            if (!spans)
            {
                if (!windowedOnly)
                {
                    TrySet(() => advanced.ContainerHandledFullScreen = 0, "full screen on one monitor");
                }
                TrySet(() => RdpExtendedSettings.SetUseMultimon(client, false), "the monitors for full screen");
            }
            owner._spanningGeneration = spans ? generation : 0;
            if (spans)
            {
                owner._display.OnConnectAcrossMonitors();
            }
            return spans;
        }

        /// <summary>
        /// Before connecting (the control refuses these while connected): the connection bar's Restore and Minimize
        /// buttons and where Windows key combinations go (B8: the profile's choice; by default the remote computer only in
        /// full screen, the control's own default, set explicitly). Each is optional: a control that refuses one still
        /// connects in the tab. SessionFullScreen.ConnectSafely applies the mandatory temporary-session privacy policy last.
        /// The Minimize button is hidden when full screen spans the monitors (B3): container-handled, it would only raise a
        /// request.
        /// </summary>
        private static void ConfigureFullScreenSupport(dynamic client, dynamic advanced, int keyboardHookMode, bool spans)
        {
            TrySet(() => advanced.ConnectionBarShowRestoreButton = true, "the connection bar's Restore button");
            TrySet(() => advanced.ConnectionBarShowMinimizeButton = !spans, "the connection bar's Minimize button");
            TrySet(() => client.SecuredSettings2.KeyboardHookMode = keyboardHookMode, "where Windows key combinations go");
        }

        /// <summary>
        /// E6: on a second connection after a Server Redirection, use the redirection packet's server name and its
        /// one-time credentials, as mstsc does with "use redirection server name:i:1". GNOME Remote Login hands every
        /// client over this way; without it the control raises a native error on the hand-over (live, 17 Dec 2026). A
        /// direct connection that isn't redirected is unchanged. Optional, like the other settings here.
        /// </summary>
        private static void ConfigureRedirection(object client)
        {
            if (PreferRedirectionServerName)
            {
                TrySet(() => ((IMsRdpPreferredRedirectionInfo)client).SetUseRedirectionServerName(true), "the redirection server name");
            }
        }

        private static void WriteGateway(dynamic client, GatewayTransport values)
        {
            dynamic transport = client.TransportSettings;
            transport.GatewayHostname = values.Hostname;
            transport.GatewayUsageMethod = values.UsageMethod;
            transport.GatewayCredsSource = values.CredsSource;
            transport.GatewayProfileUsageMethod = values.ProfileUsageMethod;
            client.TransportSettings2.GatewayCredSharing = values.CredSharing;
        }

        private static GatewayTransport? ReadGateway(dynamic client)
        {
            dynamic transport = client.TransportSettings;
            return new GatewayTransport((string?)transport.GatewayHostname ?? "", Convert.ToUInt32((object)transport.GatewayUsageMethod),
                Convert.ToUInt32((object)transport.GatewayProfileUsageMethod), Convert.ToUInt32((object)transport.GatewayCredsSource),
                Convert.ToUInt32((object)client.TransportSettings2.GatewayCredSharing));
        }

        // Inside Connect a setting the control refuses is skipped, but a native error isn't: it ends the attempt (Invoke).
        private static bool TrySet(Action set, string what)
        {
            try
            {
                set();
                return true;
            }
            catch (Exception exception) when (IsRefusal(exception) || exception is ArgumentException)
            {
                AppLog.Warning($"Remote Desktop didn't accept {what} before connecting (0x{exception.HResult:X8}).");
                return false;
            }
        }

        private static void WriteReconnect(dynamic advanced, ReconnectSettings values)
        {
            advanced.EnableAutoReconnect = values.Enabled;
            advanced.MaxReconnectAttempts = values.MaxAttempts;
        }

        private static T? TryRead<T>(Func<T?> action) where T : struct
        {
            try { return action(); }
            catch (Exception exception) when (IsRefusal(exception) || exception is OverflowException)
            {
                return null;
            }
        }

        private static bool IsRefusal(Exception exception) => IsNativeFailure(exception) && exception is not SEHException;

        private static int? ReadResource(dynamic client, dynamic advanced, RdpResource resource) => TryRead<int>(() => resource switch
        {
            RdpResource.Clipboard => (bool)advanced.RedirectClipboard ? 1 : 0,
            RdpResource.Drives => (bool)advanced.RedirectDrives ? 1 : 0,
            RdpResource.Printers => (bool)advanced.RedirectPrinters ? 1 : 0,
            RdpResource.Microphone => (bool)advanced.AudioCaptureRedirectionMode ? 1 : 0,
            RdpResource.SmartCards => (bool)advanced.RedirectSmartCards ? 1 : 0,
            RdpResource.RemoteAudio => (int)(uint)advanced.AudioRedirectionMode,
            RdpResource.Ports => (bool)advanced.RedirectPorts ? 1 : 0,
            RdpResource.Devices => (bool)advanced.RedirectDevices ? 1 : 0,
            RdpResource.PosDevices => (bool)advanced.RedirectPOSDevices ? 1 : 0,
            RdpResource.Keyboard => (int)client.SecuredSettings2.KeyboardHookMode,
            _ => null
        });

        private static bool WriteResource(dynamic advanced, RdpResource resource, bool value)
        {
            try
            {
                switch (resource)
                {
                    case RdpResource.Clipboard: advanced.RedirectClipboard = value; break;
                    case RdpResource.Drives: advanced.RedirectDrives = value; break;
                    case RdpResource.Printers: advanced.RedirectPrinters = value; break;
                    case RdpResource.Microphone: advanced.AudioCaptureRedirectionMode = value; break;
                    default: return false;
                }
                return true;
            }
            catch (Exception exception) when (IsRefusal(exception))
            {
                return false;
            }
        }

        public void RequestDisconnect() => Invoke(client =>
        {
            client.Disconnect();
            return 0;
        }, "Remote Desktop rejected the disconnect request", "disconnecting");

        public RdpDisconnectInfo DescribeDisconnect(int reason)
        {
            try
            {
                return owner.CallClient("describing why the connection ended", client =>
                {
                    var extended = (int)client.ExtendedDisconnectReason;
                    return new RdpDisconnectInfo(extended, (string)client.GetErrorDescription((uint)reason, extended));
                });
            }
            catch (Exception exception) when (IsNativeFailure(exception))
            {
                // A native error was reported by CallClient: the session keeps the reason it ended with, and its
                // control is replaced.
                AppLog.Warning($"No description is available for disconnect reason {reason} (0x{exception.HResult:X8}).");
                return new RdpDisconnectInfo(0, null);
            }
        }

        /// <summary>A call through <see cref="CallClient{T}"/>; any failure, a native error included, becomes <see cref="RdpClientException"/>.</summary>
        private T Invoke<T>(Func<dynamic, T> action, string message, string during)
        {
            try
            {
                return owner.CallClient(during, action);
            }
            catch (Exception exception) when (IsNativeFailure(exception))
            {
                var code = exception is COMException com ? $" (error 0x{com.HResult:X8})" : "";
                throw new RdpClientException($"{message}{code}.", exception);
            }
        }

        // SEHException: E6, the control raised a native error during the call (for example from a message its own loop
        // dispatched while connecting).
        internal static bool IsNativeFailure(Exception exception) =>
            exception is COMException or SEHException or InvalidComObjectException or RuntimeBinderException
                or InvalidOperationException or InvalidCastException;
    }
}
