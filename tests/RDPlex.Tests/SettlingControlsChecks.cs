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
        Require(ended is { IsDisposed: false, Visible: false }, "a waiting control isn't shown");
        Require(ended.FindForm() is { Visible: false, ShowInTaskbar: false }, "the window they wait in isn't shown, nor in the taskbar");

        LiveLabChecks.PumpUntil(() => ended.IsDisposed, TimeSpan.FromSeconds(5));
        Require(ended.IsDisposed && clock.ElapsedMilliseconds >= 700, $"a control whose connection has ended is destroyed after the time to settle ({clock.ElapsedMilliseconds} ms)");
        Require(!connected.IsDisposed && SettlingControls.Count == 1, "one that still reports a connection waits longer");
        var holder = connected.FindForm()!;

        // RDPlex closing keeps the message loop going until the last one is gone.
        SettlingControls.WaitForAll();
        Require(connected.IsDisposed && clock.ElapsedMilliseconds >= 2_500, $"it is destroyed at the limit ({clock.ElapsedMilliseconds} ms)");
        Require(holder.IsDisposed && SettlingControls.Count == 0, "nothing is left, the hidden window neither");
        clock.Restart();
        SettlingControls.WaitForAll();
        Require(clock.ElapsedMilliseconds < 200, "with no control waiting, closing doesn't wait");
    }

    private static void Require(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException($"Settling controls: expected that {what}.");
    }
}
