using System.Runtime.InteropServices;

namespace RDCM;

/// <summary>
/// Subset of the Remote Desktop ActiveX event dispinterface (IMsTscAxEvents in mstscax.dll).
/// DISPIDs match the installed type library; unlisted events are ignored by the COM runtime.
/// </summary>
[ComImport]
[Guid("336D5562-EFA8-482E-8CB3-C5C0FC7A7DB6")]
[InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
public interface IMsTscAxEvents
{
    [DispId(1)] void OnConnecting();
    [DispId(2)] void OnConnected();
    [DispId(3)] void OnLoginComplete();
    [DispId(4)] void OnDisconnected(int discReason);
    [DispId(5)] void OnEnterFullScreenMode();
    [DispId(6)] void OnLeaveFullScreenMode();
    [DispId(8)] void OnRequestGoFullScreen();
    [DispId(9)] void OnRequestLeaveFullScreen();
    [DispId(10)] void OnFatalError(int errorCode);
    [DispId(12)] void OnRemoteDesktopSizeChange(int width, int height);
    // OnAutoReconnecting(disconnectReason, attemptCount, [out] pArcContinueStatus). Observed live (mstscax 10.0.26100):
    // the control passes these arguments in declaration order instead of the reversed order IDispatch uses, so the
    // [out] status binds to the first parameter and the reason to the last. Both ends are bound by reference; see the sink.
    [DispId(17)] void OnAutoReconnecting(ref int first, int attemptCount, ref int last);
    [DispId(18)] void OnAuthenticationWarningDisplayed();
    [DispId(19)] void OnAuthenticationWarningDismissed();
    // The control's focus-release keys (Ctrl+Alt+Left and Ctrl+Alt+Right by default). The direction values are documented
    // ambiguously; see SessionFocusRelease.
    [DispId(23)] void OnFocusReleased(int iDirection);
    [DispId(33)] void OnAutoReconnected();
    [DispId(34)] void OnAutoReconnecting2(int disconnectReason, bool networkAvailable, int attemptCount, int maxAttemptCount);
}

/// <summary>
/// Forwards native events to the owning control. Exceptions never propagate back into COM.
/// <paramref name="continueAutoReconnect"/> answers, for an attempt number, whether the control may keep reconnecting.
/// <paramref name="remoteDesktopSizeChanged"/> receives the size the remote session reports (diagnostics only).
/// <paramref name="fullScreenChanged"/> receives true when the control enters its own full screen and false when it leaves.
/// <paramref name="focusReleased"/> receives the direction value of the control's OnFocusReleased, unchanged.
/// <paramref name="fullScreenRequested"/> is told of each container-handled full-screen request, either way (B3).
/// </summary>
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
public sealed class RdpClientEventSink(
    Action<Action<RdpConnectionController>> dispatch,
    Func<int, bool> continueAutoReconnect,
    Action<int, int>? remoteDesktopSizeChanged = null,
    Action<bool>? fullScreenChanged = null,
    Action<int>? focusReleased = null,
    Action? fullScreenRequested = null,
    Action? connected = null)
    : IMsTscAxEvents
{
    // AutoReconnectContinueState.autoReconnectContinueStop
    public const int AutoReconnectContinueStop = 1;

    public void OnConnecting() => dispatch(controller => controller.OnNativeConnecting());
    public void OnConnected()
    {
        connected?.Invoke();
        dispatch(controller => controller.OnNativeConnected());
    }

    public void OnLoginComplete() { }
    public void OnDisconnected(int discReason) => dispatch(controller => controller.OnNativeDisconnected(discReason));
    public void OnFatalError(int errorCode) => dispatch(controller => controller.OnNativeFatalError(errorCode));
    public void OnRemoteDesktopSizeChange(int width, int height) => remoteDesktopSizeChanged?.Invoke(width, height);

    // Raised on entering and leaving the control's own full screen, including Ctrl+Alt+Break and the connection bar's
    // Restore. The receiver must not throw: nothing may cross back into COM.
    public void OnEnterFullScreenMode() => fullScreenChanged?.Invoke(true);
    public void OnLeaveFullScreenMode() => fullScreenChanged?.Invoke(false);

    // Raised only in container-handled full screen: the control has switched itself to or from full screen and asks the
    // container to follow. The receiver decides (B3); request-only mode of a temporary session never leaves the tab.
    public void OnRequestGoFullScreen() => OnFullScreenRequested();
    public void OnRequestLeaveFullScreen() => OnFullScreenRequested();

    private void OnFullScreenRequested()
    {
        try
        {
            fullScreenRequested?.Invoke();
        }
        catch
        {
            // Contained at the COM boundary; the poll's watchdog still follows the control's full-screen state.
        }
    }

    // Raised when the user presses the control's focus-release keys in the session; the control handles the keys itself.
    // Not part of the connection lifecycle. Nothing may cross back into COM: the receiver logs its own failures, and any
    // failure that still reaches this boundary (including one while logging, or out of memory) is dropped here.
    public void OnFocusReleased(int iDirection)
    {
        try
        {
            focusReleased?.Invoke(iDirection);
        }
        catch
        {
            // Contained at the COM boundary; focus simply stays where it is.
        }
    }

    // Raised around the control's own modal dialogs. With this control version they bracket the Windows Security
    // credential prompt, which runs outside RDCM while the control waits for it.
    // E6: which guarded message, if any, the dialog was shown in; a native error in that message ends the dialog with it.
    public void OnAuthenticationWarningDisplayed()
    {
        var during = RdpMessageGuard.CurrentDispatch;
        dispatch(controller => controller.OnNativeDialogShown(during));
    }
    public void OnAuthenticationWarningDismissed() => dispatch(controller => controller.OnNativeDialogClosed());

    // Native auto-reconnect (Windows 8+). OnAutoReconnecting2 reports progress. OnAutoReconnecting is asked before each
    // attempt; answering "stop" is the documented way to end auto-reconnect (Disconnect() is ignored while the control
    // reconnects). Live, this control version ignored the answer as well, so RDCM doesn't rely on it; it is still given.
    // The default ("continue automatically") is left untouched.
    // "Stop" is written to both possible positions of the [out] status: the CLR copies a value back only into an
    // argument passed by reference, so the by-value disconnect reason in the other position is never changed.
    public void OnAutoReconnecting(ref int first, int attemptCount, ref int last)
    {
        if (!continueAutoReconnect(attemptCount))
        {
            first = AutoReconnectContinueStop;
            last = AutoReconnectContinueStop;
        }
    }

    public void OnAutoReconnecting2(int disconnectReason, bool networkAvailable, int attemptCount, int maxAttemptCount) =>
        dispatch(controller => controller.OnNativeAutoReconnecting(disconnectReason, networkAvailable, attemptCount, maxAttemptCount));
    public void OnAutoReconnected() => dispatch(controller => controller.OnNativeAutoReconnected());
}
