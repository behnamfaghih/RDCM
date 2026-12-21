using System.Runtime.InteropServices;

/// <summary>
/// B3 with monitors at different scales (Phase 8): what a full-screen session across monitors looks like to Windows, judged
/// from geometry and DPI awareness only, never from the remote screen's content. For each local monitor the full screen
/// covers: the control's output window there must cover the monitor's physical rectangle exactly (otherwise black bars),
/// unless the session kept the desktop size it had in the tab (RDPlex sends no display update in full screen, TD-05), every
/// window under the full-screen window must be per-monitor aware (v2), so Windows never stretches it as a bitmap or scales
/// the pointer's coordinates, and a pointer moved onto the monitor must reach the control as the same physical offset
/// (otherwise the remote cursor is offset). When the host gave every monitor, its layout must be the virtual screen.
/// </summary>
internal sealed class MixedScaleProbe
{
    private const int WmMouseMove = 0x0200;
    private static readonly IntPtr PerMonitorAwareV2 = new(-4);

    public List<string> Problems { get; } = [];
    public List<string> Lines { get; } = [];
    /// <summary>The session kept the desktop it had in the tab, centred with black bars around it: not a scaling effect.</summary>
    public string? KeptTabDesktop { get; private set; }

    /// <param name="root">The full-screen window (the spanning window, or the control's own when it covers one monitor).</param>
    /// <param name="covered">Where full screen must be, in physical pixels.</param>
    /// <param name="remoteBox">The control's remote monitors' bounding box, right and bottom exclusive, when it has one.</param>
    /// <param name="tabDesktop">The remote desktop's size in the tab, before full screen.</param>
    /// <param name="allGiven">The host gave every local monitor.</param>
    public static MixedScaleProbe Measure(IntPtr root, System.Drawing.Rectangle covered, System.Drawing.Rectangle? remoteBox, bool? layoutMatches,
        System.Drawing.Size? tabDesktop, bool allGiven, Action<TimeSpan> pump)
    {
        var probe = new MixedScaleProbe();
        probe.Run(root, covered, remoteBox, layoutMatches, tabDesktop, allGiven, pump);
        return probe;
    }

    private void Run(IntPtr root, System.Drawing.Rectangle covered, System.Drawing.Rectangle? remoteBox, bool? layoutMatches,
        System.Drawing.Size? tabDesktop, bool allGiven, Action<TimeSpan> pump)
    {
        if (root == IntPtr.Zero)
        {
            // EnumChildWindows would list every top-level window on the desktop.
            Problems.Add("no full-screen window to measure");
            return;
        }
        var monitors = System.Windows.Forms.Screen.AllScreens
            .Select(screen => (Bounds: screen.Bounds, Dpi: DpiOf(screen.Bounds))).ToList();
        Lines.Add("monitors " + string.Join(", ", monitors.Select(monitor => $"{Describe(monitor.Bounds)} at {monitor.Dpi} dpi ({monitor.Dpi * 100 / 96} %)")));
        Lines.Add($"scales differ {monitors.Select(monitor => monitor.Dpi).Distinct().Count() > 1}; this thread {Awareness(GetThreadDpiAwarenessContext())}; " +
                  $"tab desktop before full screen {(tabDesktop is { } size ? $"{size.Width}×{size.Height}" : "unknown")}");

        var windows = new List<IntPtr> { root };
        EnumChildWindows(root, (window, _) => { if (IsWindowVisible(window)) windows.Add(window); return true; }, IntPtr.Zero);
        var notPerMonitor = new List<string>();
        foreach (var window in windows)
        {
            GetWindowRect(window, out var rect);
            var awareness = Awareness(GetWindowDpiAwarenessContext(window));
            Lines.Add($"window {ClassOf(window)} {Describe(rect.ToRectangle())} {awareness}, dpi {GetDpiForWindow(window)}, " +
                      $"thread {(GetWindowThreadProcessId(window, out _) == GetCurrentThreadId() ? "UI" : "other")}");
            if (!AreDpiAwarenessContextsEqual(GetWindowDpiAwarenessContext(window), PerMonitorAwareV2))
                notPerMonitor.Add($"{ClassOf(window)} ({awareness})");
        }
        if (notPerMonitor.Count > 0)
            Problems.Add($"not per-monitor aware v2, so Windows scales them: {string.Join(", ", notPerMonitor.Distinct())}");

        GetWindowRect(root, out var rootRect);
        if (rootRect.ToRectangle() != covered)
            Problems.Add($"the full-screen window is {Describe(rootRect.ToRectangle())}, not {Describe(covered)}");
        var keptTab = remoteBox is { } layoutBox && tabDesktop == layoutBox.Size;
        if (allGiven && !keptTab && remoteBox is { } box && (box != System.Windows.Forms.SystemInformation.VirtualScreen || layoutMatches != true))
            Problems.Add($"the remote layout {Describe(box)} (matches local {layoutMatches}) isn't the virtual screen {Describe(System.Windows.Forms.SystemInformation.VirtualScreen)}");

        var inside = monitors.Where(monitor => covered.Contains(monitor.Bounds)).ToList();
        if (inside.Count == 0)
            Problems.Add("no local monitor lies inside the full-screen area");
        // The control draws the remote desktop in its output windows (OPWindowClass, one for each remote monitor); the windows
        // above them always fill the full-screen window, so only the outputs show black bars.
        var outputs = windows.Where(window => ClassOf(window) == "OPWindowClass").Select(RectOf).ToList();
        if (outputs.Count == 0)
            Problems.Add("the control has no output window (OPWindowClass) to measure");
        foreach (var monitor in inside.Where(_ => outputs.Count > 0))
        {
            if (outputs.Contains(monitor.Bounds))
                continue;
            // Exempt only the size the session had in the tab: a DPI-scaled size the host accepted is a scaling bug.
            var kept = outputs.FirstOrDefault(output => monitor.Bounds.Contains(output) && remoteBox?.Size == output.Size &&
                                                        tabDesktop == output.Size);
            if (!kept.IsEmpty)
            {
                KeptTabDesktop = $"the session kept its {kept.Width}×{kept.Height} tab desktop on the {monitor.Dpi} dpi monitor " +
                                 $"{Describe(monitor.Bounds)} (no display update in full screen), centred with black bars around it";
                Lines.Add(KeptTabDesktop);
                continue;
            }
            Problems.Add($"no output covers the {monitor.Dpi} dpi monitor {Describe(monitor.Bounds)} exactly (outputs {string.Join(", ", outputs.Select(Describe))})");
        }
        PointerOnEachMonitor(windows, inside.Select(monitor => (monitor.Bounds, monitor.Dpi)).ToList(), pump);
    }

    /// <summary>
    /// Moves the pointer onto each covered monitor (away from the top edge, where the connection bar drops down; no click) and
    /// reads the WM_MOUSEMOVE the control's window gets: its client point must be the physical offset from that window's
    /// client origin. Puts the pointer back afterwards.
    /// </summary>
    private void PointerOnEachMonitor(IReadOnlyList<IntPtr> windows, IReadOnlyList<(System.Drawing.Rectangle Bounds, int Dpi)> monitors,
        Action<TimeSpan> pump)
    {
        GetCursorPos(out var home);
        var threads = windows.Select(window => GetWindowThreadProcessId(window, out _)).Where(thread => thread != 0).Distinct().ToList();
        using var hook = new MoveHook(threads);
        Lines.Add($"pointer hooks on {hook.Count} of {threads.Count} threads");
        try
        {
            foreach (var (bounds, dpi) in monitors)
            {
                var target = new System.Drawing.Point(bounds.Left + bounds.Width * 3 / 10, bounds.Top + bounds.Height * 4 / 10);
                hook.Clear();
                SetCursorPos(target.X - 7, target.Y - 5);
                pump(TimeSpan.FromMilliseconds(150));
                SetCursorPos(target.X, target.Y);
                pump(TimeSpan.FromMilliseconds(400));
                GetCursorPos(out var at);
                if (!bounds.Contains(at.X, at.Y))
                {
                    Problems.Add($"the pointer was at {at.X},{at.Y}, not on the {dpi} dpi monitor {Describe(bounds)} (moved or clipped)");
                    continue;
                }
                var moves = hook.Moves.Where(move => windows.Contains(move.Window)).ToList();
                if (moves.Count == 0)
                {
                    Problems.Add($"no WM_MOUSEMOVE reached the control's windows on the {dpi} dpi monitor (pointer at {at.X},{at.Y}; " +
                                 $"{hook.Moves.Count} to other windows)");
                    continue;
                }
                var last = moves[^1];
                var origin = new NativePoint();
                ClientToScreen(last.Window, ref origin);
                var expected = (X: at.X - origin.X, Y: at.Y - origin.Y);
                Lines.Add($"pointer at {at.X},{at.Y} on the {dpi} dpi monitor: {ClassOf(last.Window)} got client {last.X},{last.Y} " +
                          $"(expected {expected.X},{expected.Y}; message point {last.PointX},{last.PointY})");
                if ((last.X, last.Y) != expected)
                    Problems.Add($"the pointer at {at.X},{at.Y} on the {dpi} dpi monitor reached {ClassOf(last.Window)} as {last.X},{last.Y}, not {expected.X},{expected.Y}");
            }
        }
        finally
        {
            SetCursorPos(home.X, home.Y);
        }
    }

    private static System.Drawing.Rectangle RectOf(IntPtr window) =>
        GetWindowRect(window, out var rect) ? rect.ToRectangle() : System.Drawing.Rectangle.Empty;

    private static int DpiOf(System.Drawing.Rectangle bounds)
    {
        var monitor = MonitorFromPoint(new NativePoint { X = bounds.Left + bounds.Width / 2, Y = bounds.Top + bounds.Height / 2 }, 2);
        return GetDpiForMonitor(monitor, 0, out var x, out _) == 0 ? (int)x : 0;
    }

    private static string Awareness(IntPtr context) =>
        AreDpiAwarenessContextsEqual(context, PerMonitorAwareV2) ? "per-monitor v2"
        : GetAwarenessFromDpiAwarenessContext(context) switch { 0 => "unaware", 1 => "system aware", 2 => "per-monitor v1", var other => $"awareness {other}" };

    private static string Describe(System.Drawing.Rectangle rect) => $"{rect.Width}×{rect.Height} at {rect.X},{rect.Y}";

    private static string ClassOf(IntPtr window)
    {
        var text = new System.Text.StringBuilder(256);
        GetClassName(window, text, text.Capacity);
        return text.ToString();
    }

    /// <summary>WH_GETMESSAGE on each thread that owns one of the control's windows: the mouse moves they retrieve.</summary>
    private sealed class MoveHook : IDisposable
    {
        private readonly HookProc _proc;
        private readonly List<IntPtr> _hooks = [];
        private readonly List<(IntPtr Window, int X, int Y, int PointX, int PointY)> _moves = [];

        public MoveHook(IEnumerable<uint> threads)
        {
            _proc = OnMessage;
            foreach (var thread in threads)
            {
                var hook = SetWindowsHookEx(3, _proc, IntPtr.Zero, thread); // WH_GETMESSAGE
                if (hook != IntPtr.Zero) _hooks.Add(hook);
            }
        }

        public int Count => _hooks.Count;

        public List<(IntPtr Window, int X, int Y, int PointX, int PointY)> Moves { get { lock (_moves) return [.. _moves]; } }

        public void Clear() { lock (_moves) _moves.Clear(); }

        private IntPtr OnMessage(int code, IntPtr removal, IntPtr message)
        {
            if (code >= 0 && Marshal.PtrToStructure<NativeMessage>(message) is { Message: WmMouseMove } move)
            {
                var value = move.LParam.ToInt64();
                lock (_moves) _moves.Add((move.Window, (short)(value & 0xFFFF), (short)((value >> 16) & 0xFFFF), move.Point.X, move.Point.Y));
            }
            return CallNextHookEx(IntPtr.Zero, code, removal, message);
        }

        public void Dispose()
        {
            foreach (var hook in _hooks) UnhookWindowsHookEx(hook);
            _hooks.Clear();
            GC.KeepAlive(_proc);
        }
    }

    private delegate bool EnumProc(IntPtr window, IntPtr parameter);
    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly System.Drawing.Rectangle ToRectangle() => System.Drawing.Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public IntPtr Window;
        public int Message;
        public IntPtr WParam, LParam;
        public uint Time;
        public NativePoint Point;
    }

    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref NativePoint point);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int count);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDpiAwarenessContext();
    [DllImport("user32.dll")] private static extern int GetAwarenessFromDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern bool AreDpiAwarenessContextsEqual(IntPtr first, IntPtr second);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int type, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
}
