namespace RDCM;

/// <summary>Where keyboard focus goes when a session's Remote Desktop control releases it (B4).</summary>
public enum FocusReleaseTarget
{
    /// <summary>The selected connection in the sidebar (Ctrl+Alt+Left).</summary>
    ConnectionList,

    /// <summary>The session's own tab in the tab strip (Ctrl+Alt+Right, and any direction value RDCM doesn't recognise).</summary>
    SessionTab
}

/// <summary>What a session tab's focus release reads when it is delivered: its <see cref="EmbeddedRdpControl"/>, or a synthetic session in checks.</summary>
public interface IFocusReleaseSource
{
    /// <summary>The current native control generation (0 when there is none).</summary>
    int ControlGeneration { get; }
    RdpSessionSnapshot Snapshot { get; }
    bool IsNativeDialogOpen { get; }
    bool IsFullScreen { get; }
    bool IsDisposed { get; }

    /// <summary>
    /// The current control generation released keyboard focus, with that generation and the target. Raised inside the native
    /// callback, so a receiver only schedules the move.
    /// </summary>
    event Action<int, FocusReleaseTarget>? FocusReleased;
}

/// <summary>
/// Keyboard focus release (B4, TD-06). The Remote Desktop control handles Ctrl+Alt+Left and Ctrl+Alt+Right itself (its
/// default focus-release keys) and raises IMsTscAxEvents.OnFocusReleased (DISPID 23) with a direction; RDCM never
/// intercepts those keys. From Windows 11 22H2 the control does so only when it's asked to before connecting, which is
/// the setting O1 (<see cref="AppSettings.ArrowKeysLeaveSession"/>); otherwise the remote computer gets the keys. Real
/// sessions gave -1 for left and 1 for right, and 2 and -2 for up and down, which the control takes together with them.
/// Any value but left goes to the session's tab, the target nearest the session.
/// </summary>
public static class SessionFocusRelease
{
    public const int LeftDirection = -1;
    public const int RightDirection = 1;
    public const string LeftKeys = "Ctrl+Alt+Left";
    public const string RightKeys = "Ctrl+Alt+Right";

    public static FocusReleaseTarget TargetFor(int direction) =>
        direction == LeftDirection ? FocusReleaseTarget.ConnectionList : FocusReleaseTarget.SessionTab;

    public static bool IsKnownDirection(int direction) => direction is LeftDirection or RightDirection;

    /// <summary>
    /// Why a release delivered now must leave keyboard focus where it is (for the log), or null to move it. Focus moves only
    /// for the selected, open tab's current control generation, while that session is connected and windowed, its sign-in
    /// dialog isn't open, neither the tab nor RDCM is closing, no RDCM dialog is modal and RDCM is the active window.
    /// </summary>
    public static string? IgnoreReason(int generation, IFocusReleaseSource? source, bool tabOpen, bool tabSelected, bool closing,
        bool windowActive, bool modal)
    {
        if (!tabOpen)
        {
            return "its tab is closed";
        }
        if (closing)
        {
            return "the tab or RDPlex is closing";
        }
        if (source is null || source.IsDisposed)
        {
            return "the tab has no Remote Desktop control";
        }
        if (source.ControlGeneration != generation)
        {
            return $"it came from released control generation {generation}";
        }
        if (!tabSelected)
        {
            return "its tab isn't selected";
        }
        if (source.Snapshot.State != RdpSessionState.Connected)
        {
            return "the session isn't connected";
        }
        if (source.IsNativeDialogOpen)
        {
            return "the sign-in dialog is open";
        }
        if (source.IsFullScreen)
        {
            return "the session is full screen";
        }
        if (modal)
        {
            return "an RDPlex dialog is open";
        }
        return windowActive ? null : "RDPlex isn't the active window";
    }
}
