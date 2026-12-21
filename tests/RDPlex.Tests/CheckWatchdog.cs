using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;

/// <summary>
/// Fails a check that stops returning, so a modal dialog nobody closes, or a wait that never ends, costs minutes
/// instead of holding CI until GitHub's six-hour job limit. After the stall limit it reports the check's UI-thread
/// stack and the process's visible windows, then keeps closing modal dialogs (WM_CLOSE, which they treat as Cancel)
/// so the check can return and the run can go on. If the check still hasn't returned after the exit grace, it calls
/// the exit action, which ends the run.
/// </summary>
internal sealed class CheckWatchdog : IDisposable
{
    /// <summary>Generous: the slowest check takes a few seconds locally, and the whole suite about half a minute.</summary>
    public static readonly TimeSpan DefaultStallLimit = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan DefaultExitGrace = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan CloseInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LongestStackWait = TimeSpan.FromSeconds(10);
    private const uint WmClose = 0x0010;
    private const uint WmGetText = 0x000D;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint SmtoErrorOnExit = 0x0020;

    private readonly TimeSpan _stallLimit;
    private readonly TimeSpan _exitGrace;
    private readonly Action<string> _write;
    private readonly Action<string> _exit;
    private readonly object _gate = new();
    private readonly Thread _thread;
    private Watch? _current;
    private bool _disposed;

    public CheckWatchdog(TimeSpan stallLimit, TimeSpan exitGrace, Action<string> write, Action<string> exit)
    {
        _stallLimit = stallLimit;
        _exitGrace = exitGrace;
        _write = write;
        _exit = exit;
        _thread = new Thread(Loop) { IsBackground = true, Name = "RDPlex check watchdog" };
        _thread.Start();
    }

    /// <summary>Starts watching a check that runs on the calling thread. Dispose the result when the check returns.</summary>
    public Watch Start(string name)
    {
        var watch = new Watch(this, name, Dispatcher.FromThread(Thread.CurrentThread));
        lock (_gate) _current = watch;
        return watch;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            System.Threading.Monitor.PulseAll(_gate);
        }
        _thread.Join();
    }

    private void End(Watch watch)
    {
        lock (_gate)
        {
            watch.Ended = true;
            if (ReferenceEquals(_current, watch)) _current = null;
        }
    }

    private void Loop()
    {
        var lastClose = TimeSpan.Zero;
        while (true)
        {
            Watch? watch;
            lock (_gate)
            {
                if (!_disposed) System.Threading.Monitor.Wait(_gate, PollInterval);
                if (_disposed) return;
                watch = _current is { Ended: false, ExitRequested: false } current && current.Elapsed >= _stallLimit ? current : null;
            }
            if (watch is null) continue;

            var elapsed = watch.Elapsed;
            if (!watch.Stalled)
            {
                // Set before any dialog closes, so a check that then returns normally still fails.
                watch.Stalled = true;
                Report(watch, elapsed);
                lastClose = watch.Elapsed;
            }
            else if (elapsed >= _stallLimit + _exitGrace)
            {
                watch.ExitRequested = true;
                _exit(watch.Name);
            }
            else if (elapsed - lastClose >= CloseInterval)
            {
                CloseModals(announceNone: false);
                lastClose = elapsed;
            }
        }
    }

    private void Report(Watch watch, TimeSpan elapsed)
    {
        _write($"STALLED {watch.Name}: no result after {elapsed.TotalSeconds:0} s.");
        foreach (var line in DescribeWindows()) _write(line);
        _write(CaptureStack(watch.Dispatcher));
        CloseModals(announceNone: true);
    }

    /// <summary>The stalled thread's stack, taken on that thread: a modal dialog's loop still runs dispatcher work.</summary>
    private string CaptureStack(Dispatcher? dispatcher)
    {
        if (dispatcher is null) return "  Stack: unavailable, because the check doesn't run on a WPF dispatcher thread.";
        var operation = dispatcher.BeginInvoke(DispatcherPriority.Send, new Func<string>(() => Environment.StackTrace));
        var wait = _stallLimit < LongestStackWait ? _stallLimit : LongestStackWait;
        if (operation.Wait(wait) != DispatcherOperationStatus.Completed)
        {
            operation.Abort();
            return "  Stack: unavailable, because the check's thread isn't processing messages (it's blocked outside a message loop).";
        }
        var frames = ((string)operation.Result).Split(Environment.NewLine).Where(frame => !IsInfrastructure(frame));
        return "  Stack of the check's thread, innermost first:" + Environment.NewLine + string.Join(Environment.NewLine, frames);
    }

    private static bool IsInfrastructure(string frame)
    {
        var text = frame.TrimStart();
        return text.Length == 0 || new[]
        {
            "at System.Environment.", "at MS.", "at System.Windows.Threading.", "at System.Threading.", "at System.Runtime.",
            "at CheckWatchdog."
        }.Any(prefix => text.StartsWith(prefix, StringComparison.Ordinal));
    }

    private static List<string> DescribeWindows()
    {
        var windows = VisibleWindows();
        if (windows.Count == 0) return ["  Visible windows: none."];
        var lines = new List<string> { "  Visible windows of this process (a disabled window waits for a modal dialog on its thread):" };
        lines.AddRange(windows.Select(window =>
            $"    {(window.Enabled ? "enabled " : "disabled")} thread {window.ThreadId} {window.ClassName} \"{window.Title}\""));
        return lines;
    }

    /// <summary>Posts WM_CLOSE to each enabled window whose thread also shows a disabled window: that's a modal dialog.</summary>
    private void CloseModals(bool announceNone)
    {
        var windows = VisibleWindows();
        var waiting = windows.Where(window => !window.Enabled).Select(window => window.ThreadId).ToHashSet();
        var modals = windows.Where(window => window.Enabled && waiting.Contains(window.ThreadId)).ToList();
        if (modals.Count == 0 && announceNone) _write("  No modal dialog is open, so the check is waiting on something else.");
        foreach (var modal in modals)
        {
            _write($"  Closing \"{modal.Title}\" ({modal.ClassName}) as Cancel so the check can return.");
            PostMessage(modal.Handle, WmClose, IntPtr.Zero, IntPtr.Zero);
        }
    }

    private sealed record NativeWindow(IntPtr Handle, uint ThreadId, bool Enabled, string ClassName, string Title);

    private static List<NativeWindow> VisibleWindows()
    {
        var processId = (uint)Environment.ProcessId;
        var found = new List<NativeWindow>();
        EnumWindows((hwnd, _) =>
        {
            var threadId = GetWindowThreadProcessId(hwnd, out var owner);
            if (owner == processId && IsWindowVisible(hwnd))
            {
                found.Add(new NativeWindow(hwnd, threadId, IsWindowEnabled(hwnd), ClassName(hwnd), Title(hwnd)));
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static string ClassName(IntPtr hwnd)
    {
        var name = new StringBuilder(256);
        return GetClassName(hwnd, name, name.Capacity) > 0 ? name.ToString() : "(unknown class)";
    }

    /// <summary>GetWindowText would send WM_GETTEXT and wait forever on a blocked thread; this gives up after half a second.</summary>
    internal static string Title(IntPtr hwnd)
    {
        var text = new StringBuilder(256);
        return SendMessageTimeout(hwnd, WmGetText, text.Capacity, text, SmtoAbortIfHung | SmtoErrorOnExit, 500, out _) == IntPtr.Zero
            ? "(no answer)"
            : text.ToString();
    }

    /// <summary>Ends the process at once: a stalled check's thread can't be relied on to let a normal exit finish.</summary>
    public static void Terminate(int exitCode, bool flushConsole = true)
    {
        // Flushing takes the console's lock, which a stopped thread may hold.
        if (flushConsole) Console.Out.Flush();
        TerminateProcess(GetCurrentProcess(), (uint)exitCode);
    }

    public sealed class Watch : IDisposable
    {
        private readonly CheckWatchdog _owner;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private volatile bool _stalled;
        private volatile bool _exitRequested;

        internal Watch(CheckWatchdog owner, string name, Dispatcher? dispatcher)
        {
            _owner = owner;
            Name = name;
            Dispatcher = dispatcher;
        }

        public string Name { get; }
        public bool Stalled { get => _stalled; internal set => _stalled = value; }
        internal Dispatcher? Dispatcher { get; }
        internal TimeSpan Elapsed => _clock.Elapsed;
        internal bool Ended { get; set; }
        internal bool ExitRequested { get => _exitRequested; set => _exitRequested = value; }

        /// <summary>A check that returned only because the watchdog closed its dialog still fails.</summary>
        public void ThrowIfStalled()
        {
            if (Stalled)
            {
                throw new TimeoutException(
                    $"The check didn't return within {_owner._stallLimit.TotalSeconds:0} s. The STALLED report above shows where it waited.");
            }
        }

        public void Dispose() => _owner.End(this);
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int capacity);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, nint wParam, StringBuilder lParam, uint flags,
        uint timeoutMilliseconds, out IntPtr result);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);
}
