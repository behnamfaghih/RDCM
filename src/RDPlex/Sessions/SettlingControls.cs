using System.Windows.Threading;
using Control = System.Windows.Forms.Control;

namespace RDCM;

/// <summary>
/// Remote Desktop controls released moments after their session connected. Windows' control can stop for good when it is
/// destroyed while it still handles the session's first graphics messages: the thread that ends the connection holds a lock
/// and waits for a worker, that worker waits for the lock, and RDPlex's window thread waits for both (hosted Windows
/// Server 2025, 23 December 2026: a tab closed 100 ms after it connected). So such a control, already asked to disconnect
/// and with its events detached, waits a few seconds without a parent before it is destroyed. Windows Forms keeps the
/// window of a control without a parent in a message-only window: nothing shows, and signing out of Windows doesn't
/// destroy it. UI thread only: each thread has its own.
/// </summary>
internal static class SettlingControls
{
    private const long RecentMs = 10_000;
    private const long SettleMs = 3_000;
    private const long LimitMs = 10_000;
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(250);

    [ThreadStatic] private static List<Entry>? _entries;
    [ThreadStatic] private static DispatcherTimer? _timer;

    /// <summary>Controls of this thread that wait to be destroyed.</summary>
    internal static int Count => _entries?.Count ?? 0;

    /// <summary>Whether a control whose session connected at <paramref name="connectedAt"/> (null: it didn't) waits first.</summary>
    internal static bool Needed(long? connectedAt, long now) => connectedAt is { } at && now - at < RecentMs;

    /// <summary>
    /// Takes the control over and destroys it once it has had time to settle and no longer reports a connection, or after
    /// the limit. <paramref name="workWindows"/> are its message-only windows (see <see cref="RdpMessageGuard"/>).
    /// </summary>
    internal static void Keep(Control control, Func<bool> isConnected, IEnumerable<IntPtr> workWindows, long settleMs = SettleMs, long limitMs = LimitMs)
    {
        control.Parent = null;
        // E6: a native error from a message to this control has no session left to end.
        var guard = new RdpMessageGuard(() => control.IsHandleCreated ? control.Handle : IntPtr.Zero, static (exception, _) =>
            AppLog.Error("A released Remote Desktop control raised a native error; no session is affected.", exception));
        guard.HoldControlWindows(workWindows);
        (_entries ??= []).Add(new(control, guard, isConnected, Environment.TickCount64, settleMs, limitMs));
        _timer ??= new DispatcherTimer(CheckInterval, DispatcherPriority.Normal, static (_, _) => ReleaseSettled(), Dispatcher.CurrentDispatcher);
        _timer.Start();
    }

    /// <summary>RDPlex is closing: keeps its message loop going until the controls have been destroyed.</summary>
    internal static void WaitForAll()
    {
        if (Count == 0)
        {
            return;
        }
        var frame = new DispatcherFrame();
        var deadline = Environment.TickCount64 + LimitMs + SettleMs;
        var timer = new DispatcherTimer(CheckInterval, DispatcherPriority.Normal,
            (_, _) => frame.Continue = Count > 0 && Environment.TickCount64 < deadline, Dispatcher.CurrentDispatcher);
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    private static void ReleaseSettled()
    {
        // Destroying a control can run messages; this doesn't start again meanwhile.
        _timer!.Stop();
        foreach (var entry in _entries!.Where(static entry => entry.IsDue(Environment.TickCount64)).ToArray())
        {
            _entries!.Remove(entry);
            try
            {
                entry.Control.Dispose();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                AppLog.Error("A released Remote Desktop control couldn't be destroyed; it isn't used again.", exception);
            }
            entry.Guard.Dispose();
        }
        if (_entries!.Count > 0)
        {
            _timer.Start();
        }
    }

    private sealed record Entry(Control Control, RdpMessageGuard Guard, Func<bool> IsConnected, long Since, long SettleMs, long LimitMs)
    {
        public bool IsDue(long now) => now - Since >= LimitMs || now - Since >= SettleMs && !IsConnected();
    }
}
