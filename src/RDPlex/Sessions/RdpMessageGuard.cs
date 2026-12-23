using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;

namespace RDCM;

/// <summary>
/// E6: keeps a native error from a Remote Desktop control inside its session. The control can raise one while RDCM's
/// message loop dispatches a message to one of its windows: live, with a GNOME Remote Login host handing the client over
/// to the user's session, it came from a message to the control's own message-only work window (class
/// "…-PAL_SYS_WIN32_THREAD_WNDCLASS", one per control, created with the control's window). No RDCM code is on that call
/// stack, so the error would leave the message loop and end RDCM with every session.
/// <para>
/// One guard per session. For a non-keyboard message to the session's windows (inside its root, owned by them, or a work
/// window claimed when its control's window was created), the guard does what WPF's loop would do next, DispatchMessage,
/// inside a handler, and gives a native error to that session only. Keyboard messages keep WPF's own path, which
/// translates them and lets WPF and Windows Forms preprocess them first (TD-09). A message to a window no guard claims
/// keeps WPF's path too. UI thread only: guards belong to the thread that made them.
/// </para>
/// </summary>
public sealed class RdpMessageGuard : IDisposable
{
    internal const string WorkWindowClassSuffix = "-PAL_SYS_WIN32_THREAD_WNDCLASS";
    private const int WmKeyFirst = 0x0100;
    private const int WmKeyLast = 0x0109;
    private const uint GwOwner = 4;
    private const uint GaRoot = 2;
    private const int MaxOwnerDepth = 8;
    private static readonly IntPtr MessageOnlyParent = new(-3);

    [ThreadStatic] private static List<RdpMessageGuard>? _guards;
    [ThreadStatic] private static HashSet<IntPtr>? _retired;
    [ThreadStatic] private static long _dispatchCount;
    [ThreadStatic] private static long _currentDispatch;

    private readonly Func<IntPtr> _root;
    private readonly Action<SEHException, long> _onError;
    private readonly List<RdpMessageGuard> _thread;
    private readonly HashSet<IntPtr> _workWindows = [];
    private bool _disposed;

    /// <summary>
    /// Guards the windows inside <paramref name="root"/> (a window handle, or zero while there is none), the windows they
    /// own and the work windows this guard claims. <paramref name="onError"/> runs on the UI thread after the failed
    /// message has unwound, with the number of the failed dispatch (see <see cref="CurrentDispatch"/>).
    /// </summary>
    public RdpMessageGuard(Func<IntPtr> root, Action<SEHException, long> onError)
    {
        _root = root;
        _onError = onError;
        _thread = _guards ??= [];
        if (_thread.Count == 0)
        {
            ComponentDispatcher.ThreadPreprocessMessage += OnThreadPreprocessMessage;
        }
        _thread.Add(this);
    }

    /// <summary>
    /// The guarded dispatch running on this thread (the innermost), or 0 when none is. Each dispatch has its own number,
    /// and a native error is reported with the number of the dispatch it unwound.
    /// </summary>
    internal static long CurrentDispatch => _currentDispatch;

    /// <summary>The control's work windows this guard holds (diagnostics and tests).</summary>
    public IReadOnlyCollection<IntPtr> WorkWindows => _workWindows;

    /// <summary>
    /// Call when this session's control window has just been created: the work windows of this thread that no guard
    /// holds yet were created with it, so they belong to this session.
    /// </summary>
    public void ClaimControlWindows()
    {
        if (_disposed)
        {
            return;
        }
        var thread = GetCurrentThreadId();
        for (var window = FindWindowEx(MessageOnlyParent, IntPtr.Zero, null, null); window != IntPtr.Zero;
             window = FindWindowEx(MessageOnlyParent, window, null, null))
        {
            if (GetWindowThreadProcessId(window, out _) == thread &&
                ClassName(window).EndsWith(WorkWindowClassSuffix, StringComparison.Ordinal) &&
                !_thread.Any(guard => guard._workWindows.Contains(window)) && _retired?.Contains(window) != true)
            {
                _workWindows.Add(window);
            }
        }
    }

    /// <summary>Holds the work windows of a control that this guard takes over (see <see cref="SettlingControls"/>).</summary>
    internal void HoldControlWindows(IEnumerable<IntPtr> windows) => _workWindows.UnionWith(windows);

    /// <summary>
    /// Call before this session's control is released. Its work windows are never claimed again, even by another
    /// session, in case one outlives the control.
    /// </summary>
    public void ForgetControlWindows()
    {
        var retired = _retired ??= [];
        retired.RemoveWhere(window => !IsWindow(window));
        retired.UnionWith(_workWindows);
        _workWindows.Clear();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        ForgetControlWindows();
        _disposed = true;
        if (_thread.Remove(this) && _thread.Count == 0)
        {
            ComponentDispatcher.ThreadPreprocessMessage -= OnThreadPreprocessMessage;
        }
    }

    private static void OnThreadPreprocessMessage(ref MSG msg, ref bool handled)
    {
        if (handled || msg.hwnd == IntPtr.Zero || msg.message is >= WmKeyFirst and <= WmKeyLast ||
            Find(msg.hwnd) is not { } guard)
        {
            return;
        }
        handled = true;
        var outer = _currentDispatch;
        var dispatch = _currentDispatch = ++_dispatchCount;
        try
        {
            DispatchMessage(ref msg);
        }
        catch (SEHException exception)
        {
            _currentDispatch = outer;
            guard.Report(exception, msg.message, ClassName(msg.hwnd), dispatch);
        }
        finally
        {
            _currentDispatch = outer;
        }
    }

    /// <summary>The guard holding the window as a work window, or whose root contains it or a window that owns it.</summary>
    private static RdpMessageGuard? Find(IntPtr window)
    {
        if (_guards is not { Count: > 0 } guards)
        {
            return null;
        }
        foreach (var guard in guards)
        {
            if (guard._workWindows.Contains(window))
            {
                return guard;
            }
        }
        for (var depth = 0; window != IntPtr.Zero && depth < MaxOwnerDepth; depth++)
        {
            foreach (var guard in guards)
            {
                var root = guard._root();
                if (root != IntPtr.Zero && (window == root || IsChild(root, window)))
                {
                    return guard;
                }
            }
            window = GetWindow(GetAncestor(window, GaRoot), GwOwner);
        }
        return null;
    }

    private void Report(SEHException exception, int message, string windowClass, long dispatch)
    {
        // The class of a work window starts with an address; only its kind is logged.
        var kind = windowClass.EndsWith(WorkWindowClassSuffix, StringComparison.Ordinal) ? "work" : windowClass;
        AppLog.Error($"The Remote Desktop control raised a native error while handling message 0x{message:X4} " +
                     $"for its {kind} window. Only its session ends.", exception);
        try
        {
            _onError(exception, dispatch);
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            AppLog.Error("Ending the session after the control's native error failed.", failure);
        }
    }

    private static string ClassName(IntPtr window)
    {
        var name = new StringBuilder(256);
        return GetClassName(window, name, name.Capacity) > 0 ? name.ToString() : "unknown";
    }

    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static extern IntPtr DispatchMessage(ref MSG msg);

    [DllImport("user32.dll")]
    private static extern bool IsChild(IntPtr parent, IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? className, string? windowName);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
}
