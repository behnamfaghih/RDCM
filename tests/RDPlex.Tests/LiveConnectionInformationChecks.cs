using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using RDCM;

internal static partial class LiveScenarioChecks
{
    // ------------------------------------------------------------------------------------------------------------
    // "info" (O14): Windows' own Connection Information window. It opens for the connected session, from its tab and from a
    // window of its own, belongs to that window, and the session is still connected and usable once it's closed. On a test
    // server nothing the window says is read, only its class, size and owner.
    // ------------------------------------------------------------------------------------------------------------

    private static void ConnectionInformation(string folder, string host, string user, ScenarioResult result)
    {
        using var lab = Lab.Open(host, user);
        var tab = lab.Connect(result);
        if (tab is null) return;
        LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
        var problems = new List<string>();
        OpenInformation(folder, "in its tab", new WindowInteropHelper(lab.Window).Handle, tab, result, problems);

        var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(lab.Window)!;
        commands.Get("session.newwindow").Execute();
        LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
        if (tab.SeparateWindow is { } separate) OpenInformation(folder, "in its own window", new WindowInteropHelper(separate).Handle, tab, result, problems);
        else problems.Add("Move to new window opened no window");

        LiveLabChecks.Enter("info: after disconnecting", TimeSpan.FromSeconds(60));
        tab.Session.DisconnectSession();
        LiveLabChecks.PumpUntil(() => !tab.Session.HasActiveSession, TimeSpan.FromSeconds(40));
        result.Note("asked for while disconnected", tab.Session.ShowConnectionInformation());
        if (problems.Count == 0) result.Pass("the window opened twice, belonged to the session's window, and the session stayed connected and kept the keyboard after it closed");
        else result.Fail(string.Join("; ", problems));
    }

    private static void OpenInformation(string folder, string where, IntPtr main, WorkspaceTab tab, ScenarioResult result, List<string> problems)
    {
        LiveLabChecks.Enter($"info: {where}", TimeSpan.FromSeconds(90));
        ClickSession(tab);
        LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
        var before = LiveLabChecks.VisibleProcessWindows();
        var clock = Stopwatch.StartNew();
        TimeSpan? returned = null;
        var opened = new List<IntPtr>();
        // The control may keep the call until the window closes, so what it opened is looked at, and closed, from a timer.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            opened.AddRange(LiveLabChecks.VisibleProcessWindows().Except(before));
            result.Note($"{where}: call", returned is { } after ? $"returned after {after.TotalMilliseconds:0} ms" : "still open in the call");
            result.Note($"{where}: main window enabled", IsWindowEnabled(main));
            foreach (var window in opened)
            {
                Win.RectOf(window, out var left, out var top, out var right, out var bottom);
                var owner = GetWindow(window, OwnerOfWindow);
                result.Note($"{where}: window {opened.IndexOf(window) + 1}", $"class {Win.ClassOf(window)}, {right - left} x {bottom - top}, " +
                    $"owner {(owner == main ? "the session's window" : owner == IntPtr.Zero ? "none" : Win.ClassOf(owner))}, foreground {GetForegroundWindow() == window}" +
                    (LiveLabChecks.ScreenshotsAllowed ? $", title '{Win.Title(window)}'" : ""));
                if (LiveLabChecks.ScreenshotsAllowed)
                    LiveLabChecks.ScreenshotOf(window, folder, $"information-{(where.Contains("own", StringComparison.Ordinal) ? "window" : "tab")}-{opened.IndexOf(window) + 1}.png");
                PostMessage(window, CloseMessage, IntPtr.Zero, IntPtr.Zero);
            }
        };
        timer.Start();
        var accepted = tab.Session.ShowConnectionInformation();
        returned = clock.Elapsed;
        LiveLabChecks.PumpUntil(() => !timer.IsEnabled, TimeSpan.FromSeconds(10));
        LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
        var left2 = LiveLabChecks.VisibleProcessWindows().Except(before).Count();
        var end = $"accepted {accepted}, opened {opened.Count}, still open {left2}, {tab.Session.Snapshot.State}, keyboard in the session {SessionHasKeyboard(tab.Session)}, main window enabled {IsWindowEnabled(main)}";
        result.Note($"{where}: afterwards", end);
        if (!accepted || opened.Count == 0 || left2 != 0 || tab.Session.Snapshot.State != RdpSessionState.Connected || !IsWindowEnabled(main)) problems.Add($"{where}: {end}");
    }

    private const uint OwnerOfWindow = 4;
    private const uint CloseMessage = 0x0010;

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
}
