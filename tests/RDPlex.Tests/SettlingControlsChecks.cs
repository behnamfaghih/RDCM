using System.Reflection;
using System.Runtime.InteropServices;
using RDCM;
using Control = System.Windows.Forms.Control;
using Panel = System.Windows.Forms.Panel;

/// <summary>A control whose session connected a moment ago is destroyed a little later (see SettlingControls).</summary>
internal static class SettlingControlsChecks
{
    public static void Recent()
    {
        Require(!SettlingControls.Needed(null, 50_000), "a control that never connected, or raised a native error, is destroyed at once");
        Require(SettlingControls.Needed(50_000, 50_000) && SettlingControls.Needed(50_000, 59_999), "a control that connected less than 10 seconds ago waits");
        Require(!SettlingControls.Needed(50_000, 60_000), "a control that connected 10 seconds ago is destroyed at once");
    }

    public static void Kept()
    {
        using var tab = new Panel();
        var ended = new Control { Dock = System.Windows.Forms.DockStyle.Fill };
        var connected = new Control();
        tab.Controls.Add(ended);
        tab.Controls.Add(connected);
        _ = tab.Handle;
        var (endedWindow, connectedWindow) = (ended.Handle, connected.Handle);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        SettlingControls.Keep(ended, static () => false, [], settleMs: 700, limitMs: 2_500);
        SettlingControls.Keep(connected, static () => true, [], settleMs: 700, limitMs: 2_500);
        Require(tab.Controls.Count == 0 && SettlingControls.Count == 2, "both controls have left their tab");
        Require(ended.Handle == endedWindow && connected.Handle == connectedWindow, "they keep their windows");
        // Windows Forms' own message-only window: never shown, not in the taskbar, and signing out doesn't close it.
        Require(!ended.IsDisposed && GetParent(endedWindow) != tab.Handle && !IsWindowVisible(endedWindow), "a waiting control has left the tab's window and isn't shown");

        LiveLabChecks.PumpUntil(() => ended.IsDisposed, TimeSpan.FromSeconds(5));
        Require(ended.IsDisposed && clock.ElapsedMilliseconds >= 700, $"a control whose connection has ended is destroyed after the time to settle ({clock.ElapsedMilliseconds} ms)");
        Require(!connected.IsDisposed && SettlingControls.Count == 1, "one that still reports a connection waits longer");

        // RDPlex closing keeps the message loop going until the last one is gone.
        SettlingControls.WaitForAll();
        Require(connected.IsDisposed && clock.ElapsedMilliseconds >= 2_500, $"it is destroyed at the limit ({clock.ElapsedMilliseconds} ms)");
        Require(SettlingControls.Count == 0 && !IsWindow(endedWindow) && !IsWindow(connectedWindow), "nothing is left");
        clock.Restart();
        SettlingControls.WaitForAll();
        Require(clock.ElapsedMilliseconds < 200, "with no control waiting, closing doesn't wait");
    }

    /// <summary>The real control, never connected: only what RDPlex notes about it differs.</summary>
    public static void RealControl()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                Require(WaitingAfterClosing(static _ => { }) == 0, "a tab that never connected lets its control go at once");
                Require(WaitingAfterClosing(static session => session.NoteConnected(session.ControlGeneration - 1)) == 0, "an earlier control's connection doesn't count");
                Require(WaitingAfterClosing(static session => session.NoteConnected(session.ControlGeneration)) == 1, "closing a tab just after it connected leaves its control waiting");
                Require(WaitingAfterClosing(static session =>
                {
                    session.NoteConnected(session.ControlGeneration);
                    Call(session, "ReplaceNativeControl");
                }) == 1, "a fresh control just after connecting leaves the old one waiting, and the fresh one goes at once");
                Require(WaitingAfterClosing(static session =>
                {
                    session.NoteConnected(session.ControlGeneration);
                    Call(session, "ContinueAutoReconnect", session.ControlGeneration, 1);
                }) == 0, "a control that is reconnecting is destroyed at once: only that ends its attempts");
                Require(WaitingAfterClosing(static session =>
                {
                    session.NoteConnected(session.ControlGeneration);
                    Call(session, "OnNativeWindowError", new SEHException(), 0L);
                }) == 0, "a control that raised a native error is destroyed at once");
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw failure;
    }

    private static int WaitingAfterClosing(Action<EmbeddedRdpControl> before)
    {
        using var window = new System.Windows.Forms.Form { ShowInTaskbar = false, Opacity = 0, StartPosition = System.Windows.Forms.FormStartPosition.Manual };
        var session = new EmbeddedRdpControl(SessionIdentity.Capture(new ConnectionProfile { Name = "Settling", Host = "settling.example.com" }));
        window.Controls.Add(session);
        window.CreateControl();
        _ = window.Handle;
        _ = session.Handle;
        _ = session.Controls[0].Handle;
        before(session);
        session.Dispose();
        var waiting = SettlingControls.Count;
        SettlingControls.WaitForAll();
        Require(SettlingControls.Count == 0, "every waiting control goes in the end");
        return waiting;
    }

    private static void Call(EmbeddedRdpControl session, string method, params object[] arguments) =>
        typeof(EmbeddedRdpControl).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(session, arguments);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    private static void Require(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException($"Settling controls: expected that {what}.");
    }
}
