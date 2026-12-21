namespace RDCM;

/// <summary>Display values for a Remote Desktop session (IMsRdpClient9.UpdateSessionDisplaySettings).</summary>
/// <param name="DesktopWidth">Remote desktop width in pixels.</param>
/// <param name="DesktopHeight">Remote desktop height in pixels.</param>
/// <param name="PhysicalWidthMillimeters">Physical width of the area showing the session.</param>
/// <param name="PhysicalHeightMillimeters">Physical height of the area showing the session.</param>
/// <param name="DesktopScaleFactor">Remote desktop scaling in percent (the user's "DPI scale" choice).</param>
/// <param name="DeviceScaleFactor">Device scale factor in percent: 100, 140, or 180.</param>
public readonly record struct RemoteDisplaySettings(
    int DesktopWidth,
    int DesktopHeight,
    uint PhysicalWidthMillimeters,
    uint PhysicalHeightMillimeters,
    uint DesktopScaleFactor,
    uint DeviceScaleFactor);

/// <summary>How a session's resolution and display metadata follow its tab and monitor.</summary>
public static class RemoteDisplayPlan
{
    // The documented limits for the remote desktop size (IMsTscAx.DesktopWidth/DesktopHeight on Windows 8 and later,
    // and the RDP display update protocol). A larger minimum would make the desktop bigger than a small tab, which
    // the control then clips or scrolls instead of scaling.
    private const int MinimumDesktopSize = 200;
    private const int MaximumDesktopSize = 8192;
    private static readonly uint[] DeviceScaleFactors = [100, 140, 180];

    /// <summary>
    /// The remote desktop size. Fit to tab uses the session area's physical pixels, so the remote desktop is shown
    /// pixel for pixel at the DPI of the monitor the window is on. Rounded down to a multiple of 4 pixels: dynamic
    /// display updates need an even width.
    /// </summary>
    public static (int Width, int Height) DesktopSize(RemoteResolution resolution, SessionAreaMetrics area)
    {
        if (!resolution.IsFitToTab)
        {
            return (resolution.Width, resolution.Height);
        }

        static int RoundToSupportedSize(int size) =>
            Math.Clamp(size - size % 4, MinimumDesktopSize, MaximumDesktopSize);

        return (RoundToSupportedSize(area.Width), RoundToSupportedSize(area.Height));
    }

    public static uint PhysicalMillimeters(int pixels, Dpi dpi) =>
        (uint)Math.Clamp(Math.Round(pixels * 25.4 / dpi.Value), 10, 10_000);

    /// <summary>The documented device scale factor (100, 140, or 180) nearest to the monitor's scaling.</summary>
    public static uint DeviceScaleFactor(Dpi dpi) =>
        DeviceScaleFactors.OrderBy(candidate => Math.Abs(candidate - dpi.Value * 100d / Dpi.DefaultValue)).First();

    public static RemoteDisplaySettings For(RemoteResolution resolution, RemoteScale scale, SessionAreaMetrics area)
    {
        var (width, height) = DesktopSize(resolution, area);
        return new RemoteDisplaySettings(
            width,
            height,
            PhysicalMillimeters(area.Width, area.Dpi),
            PhysicalMillimeters(area.Height, area.Dpi),
            scale.Percent,
            DeviceScaleFactor(area.Dpi));
    }
}

/// <summary>A display update the Remote Desktop control couldn't apply; the message is shown to the user.</summary>
public sealed class RemoteDisplayUpdateException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>Sends display settings to the session's current Remote Desktop control.</summary>
public interface IRemoteDisplayClient
{
    /// <exception cref="RemoteDisplayUpdateException">The control is unavailable or rejected the update.</exception>
    void Apply(RemoteDisplaySettings settings);
}

/// <summary>
/// Owns a session's display preferences (resolution, remote scaling) and keeps the remote desktop in step with the
/// session area. Changes of size or monitor DPI are coalesced: each one restarts a short settle delay, and only when it
/// elapses is the remote session updated, once, and only if the fit-to-tab desktop size actually changed. Moving to a
/// monitor with a different scale therefore never reconnects the session, and a fixed resolution is never renegotiated
/// because of a move.
/// </summary>
public sealed class RemoteDisplayCoordinator
{
    /// <summary>How long the session area must stay unchanged before the remote desktop is resized.</summary>
    public const int SettleDelayMilliseconds = 350;

    private readonly IRemoteDisplayClient _client;
    private readonly Func<bool> _isConnected;
    private readonly Action _restartSettleDelay;
    private readonly Func<SessionAreaMetrics> _fallbackArea;
    private SessionAreaMetrics? _area;
    private (int Width, int Height)? _sentDesktopSize;
    private bool _failureReported;
    private bool _suspended;
    private bool _resyncPending;
    // B3: the size asked for the monitor full screen covers, once per full screen (a host that refuses isn't asked again).
    private (int Width, int Height)? _fullScreenAsked;
    // B3: reconnected while full screen; the host may have restored a smaller desktop than the size sent, so the monitor's
    // size may be asked for once more even if it is the size sent.
    private bool _fullScreenReconnected;
    // B3: the remote layout may not be the size sent (across the monitors); the next settle sends the resolution once.
    private bool _acrossMonitorsFitPending;
    // B3: the last size reported that differed from the size sent, answered once; a host that clamps isn't asked again.
    private (int Width, int Height)? _acrossMonitorsAnswered;

    public RemoteDisplayCoordinator(
        IRemoteDisplayClient client,
        Func<bool> isConnected,
        Action restartSettleDelay,
        Func<SessionAreaMetrics> fallbackArea)
    {
        _client = client;
        _isConnected = isConnected;
        _restartSettleDelay = restartSettleDelay;
        _fallbackArea = fallbackArea;
    }

    /// <summary>The status text to show for a connected session (for example "Connected · 1920 × 1080 · 100%").</summary>
    public event Action<string>? StatusChanged;

    /// <summary>An update failed: the user-facing message, the cause, and whether the user should be told now.</summary>
    public event Action<string, Exception, bool>? UpdateFailed;

    /// <summary>The preferences chosen in the session toolbar; while disconnected, the next connection uses them.</summary>
    public RemoteResolution Resolution { get; private set; } = RemoteDisplayOptions.Resolutions[0];
    public RemoteScale Scale { get; private set; } = RemoteDisplayOptions.Scales[0];

    /// <summary>The settings the session uses: from the last connection or the last accepted display update.</summary>
    public RemoteResolution ActiveResolution { get; private set; } = RemoteDisplayOptions.Resolutions[0];
    public RemoteScale ActiveScale { get; private set; } = RemoteDisplayOptions.Scales[0];

    /// <summary>Display updates sent to a connected session (diagnostics and tests).</summary>
    public int UpdatesSent { get; private set; }

    /// <summary>B3: updates tried, and accepted, for the monitor full screen covers (diagnostics and tests).</summary>
    public int FullScreenUpdatesTried { get; private set; }
    public int FullScreenUpdatesAccepted { get; private set; }

    /// <summary>Physical size and DPI of the session area, measured from layout; falls back to the control's own size.</summary>
    public SessionAreaMetrics Area => _area ?? _fallbackArea();

    public void SetSessionArea(SessionAreaMetrics area)
    {
        if (_area == area)
        {
            return;
        }
        _area = area;
        RequestFitCheck();
    }

    /// <summary>The control itself was resized.</summary>
    public void OnControlResized() => RequestFitCheck();

    /// <summary>
    /// The settings to connect with: the current preferences and the session area as it is now, so a new control uses
    /// the monitor the window is on. The remote scaling and device scale factor can only be set before connecting, so
    /// a connection never needs a display update to match them.
    /// </summary>
    public RemoteDisplaySettings SettingsForConnect()
    {
        // A new connection starts windowed with these settings; a re-sync owed to an earlier connection no longer applies.
        _suspended = false;
        _resyncPending = false;
        _acrossMonitorsFitPending = false;
        _acrossMonitorsAnswered = null;
        var settings = RemoteDisplayPlan.For(Resolution, Scale, Area);
        _sentDesktopSize = (settings.DesktopWidth, settings.DesktopHeight);
        ActiveResolution = Resolution;
        ActiveScale = Scale;
        return settings;
    }

    /// <summary>
    /// B3: the session connects across every monitor, not at the size sent, so once connected the settle sends its
    /// resolution once (the tab's size for Fit to tab): one monitor in its tab.
    /// </summary>
    public void OnConnectAcrossMonitors() => _acrossMonitorsFitPending = true;

    /// <summary>
    /// B3: a session that spans the monitors in full screen reports a remote desktop size. A size other than the one sent
    /// (a layout across the monitors again, after a host's hand-over or a reconnect) gets its resolution once more after
    /// the settle delay, but the same size again only after the host has shown the size sent: a host that clamps the
    /// size isn't asked again. Nothing is sent from here while full screen, where leaving re-syncs anyway.
    /// </summary>
    public void OnRemoteSizeAcrossMonitors(int width, int height)
    {
        if (_sentDesktopSize == (width, height))
        {
            _acrossMonitorsAnswered = null;
            return;
        }
        if (_acrossMonitorsAnswered != (width, height))
        {
            _acrossMonitorsAnswered = (width, height);
            _acrossMonitorsFitPending = true;
            if (!_suspended && _isConnected())
            {
                _restartSettleDelay();
            }
        }
    }

    /// <summary>The control couldn't take the remote scaling before connecting: it connects at 100%.</summary>
    public void OnConnectScaleUnavailable() => ActiveScale = RemoteDisplayOptions.Scales[0];

    /// <summary>The session has just connected.</summary>
    public void OnConnected()
    {
        if (_suspended)
        {
            // Restored by auto-reconnect while full screen: leaving full screen re-syncs once. The host may have restored
            // another size (the tab's, with black bars), so the monitor full screen covers can be asked for once more.
            _fullScreenAsked = null;
            _fullScreenReconnected = true;
            StatusChanged?.Invoke(Describe());
            return;
        }
        // Changed while connecting (for example during sign-in), or the scaling couldn't be set before connecting.
        if (ActiveResolution != Resolution || ActiveScale != Scale)
        {
            TryApply();
            return;
        }
        StatusChanged?.Invoke(Describe());
        if (_acrossMonitorsFitPending)
        {
            _restartSettleDelay();
            return;
        }
        // The window may have been resized or moved to another monitor while the user was signing in.
        RequestFitCheck();
    }

    /// <summary>
    /// The session is in the control's own full screen: nothing is sent, including a settle already queued, except the one
    /// update <see cref="FitFullScreen"/> may send for the monitor full screen covers.
    /// </summary>
    public bool IsSuspended => _suspended;

    /// <summary>The control is taking the session full screen; it owns the display until it leaves.</summary>
    public void SuspendForFullScreen()
    {
        _suspended = true;
        _resyncPending = false;
        _fullScreenAsked = null;
        _fullScreenReconnected = false;
    }

    /// <summary>
    /// B3: in full screen across the monitors the host laid out one monitor at another size (the tab's), so the monitor
    /// showed it with black bars around it. With Fit to tab, asks once for the monitor full screen covers; a fixed resolution
    /// stays as chosen. Leaving full screen re-syncs to the tab as usual. A refusal is only logged: the session keeps its
    /// size until it leaves.
    /// </summary>
    public void FitFullScreen(SessionAreaMetrics monitor)
    {
        if (!_suspended || !_isConnected() || !Resolution.IsFitToTab)
        {
            return;
        }
        var settings = RemoteDisplayPlan.For(Resolution, Scale, monitor);
        var size = (settings.DesktopWidth, settings.DesktopHeight);
        if ((_sentDesktopSize == size && !_fullScreenReconnected) || _fullScreenAsked == size)
        {
            return;
        }
        _fullScreenAsked = size;
        _fullScreenReconnected = false;
        FullScreenUpdatesTried++;
        try
        {
            _client.Apply(settings);
        }
        catch (RemoteDisplayUpdateException exception)
        {
            AppLog.Information($"Full screen: the remote computer kept its size (0x{(exception.InnerException ?? exception).HResult:X8}).");
            return;
        }
        UpdatesSent++;
        FullScreenUpdatesAccepted++;
        _sentDesktopSize = size;
        AppLog.Information($"Remote display update {UpdatesSent} (full screen): {settings.DesktopWidth} × {settings.DesktopHeight} for a " +
                           $"{monitor.Width} × {monitor.Height} monitor at {monitor.Dpi}.");
    }

    /// <summary>
    /// Full screen ended. A session that is still connected gets exactly one display update after the settle delay, so it
    /// fits the tab again without reconnecting; otherwise only the usual fit check runs. Repeated calls change nothing.
    /// </summary>
    public void ResumeAfterFullScreen(bool resync)
    {
        if (!_suspended)
        {
            return;
        }
        _suspended = false;
        _resyncPending = resync && _isConnected();
        AppLog.Information($"Full screen ended; {(_resyncPending ? "the session is fitted again after the settle delay" : resync ? "not connected, so no re-sync" : "no re-sync asked")}.");
        if (_resyncPending)
        {
            _restartSettleDelay();
            return;
        }
        RequestFitCheck();
    }

    public void OnSettleDelayElapsed()
    {
        if (_suspended)
        {
            return;
        }
        if (_resyncPending)
        {
            _resyncPending = false;
            if (_isConnected())
            {
                TryApply();
            }
            return;
        }
        if (_acrossMonitorsFitPending && _isConnected())
        {
            _acrossMonitorsFitPending = false;
            TryApply();
            return;
        }
        if (_isConnected() && Resolution.IsFitToTab && RemoteDisplayPlan.DesktopSize(Resolution, Area) != _sentDesktopSize)
        {
            TryApply();
        }
    }

    public bool SetResolution(RemoteResolution resolution) => Change(resolution, Scale);

    public bool SetScale(RemoteScale scale) => Change(Resolution, scale);

    private bool Change(RemoteResolution resolution, RemoteScale scale)
    {
        if (Resolution == resolution && Scale == scale)
        {
            return true;
        }
        Resolution = resolution;
        Scale = scale;
        // While full screen the choice is kept and applied by the re-sync on leaving.
        return !_isConnected() || _suspended || TryApply();
    }

    private void RequestFitCheck()
    {
        if (!_suspended && _isConnected() && Resolution.IsFitToTab)
        {
            _restartSettleDelay();
        }
    }

    private bool TryApply()
    {
        var area = Area;
        var settings = RemoteDisplayPlan.For(Resolution, Scale, area);
        try
        {
            _client.Apply(settings);
        }
        catch (RemoteDisplayUpdateException exception)
        {
            Resolution = ActiveResolution;
            Scale = ActiveScale;
            var notify = !_failureReported;
            _failureReported = true;
            UpdateFailed?.Invoke(exception.Message, exception.InnerException ?? exception, notify);
            return false;
        }

        UpdatesSent++;
        _sentDesktopSize = (settings.DesktopWidth, settings.DesktopHeight);
        _acrossMonitorsFitPending = false;
        _failureReported = false;
        ActiveResolution = Resolution;
        ActiveScale = Scale;
        AppLog.Information(
            $"Remote display update {UpdatesSent}: {settings.DesktopWidth} × {settings.DesktopHeight} for a {area.Width} × {area.Height} area at {area.Dpi}; " +
            $"desktop scale {settings.DesktopScaleFactor}%, device scale {settings.DeviceScaleFactor}%.");
        StatusChanged?.Invoke(Describe());
        return true;
    }

    private string Describe()
    {
        var (width, height) = RemoteDisplayPlan.DesktopSize(Resolution, Area);
        return $"Connected · {width} × {height} · {Scale.Percent}%";
    }
}
