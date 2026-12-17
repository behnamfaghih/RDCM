using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using RDCM;

/// <summary>
/// E6: the Remote Desktop control can raise a native exception from its own window procedure while WPF's message loop
/// dispatches a message to one of its windows (live: a GNOME Remote Login host handing the client over to the user's
/// session, 17 Dec 2026). No RDCM code is on that call stack, so before E6 the error left the message loop and ended RDCM
/// with every session. The desktop check raises a native exception on that path without an RDP host: a hidden child window
/// inside one tab's session area is subclassed with a window procedure that calls the native <c>RaiseException</c> for one
/// private message, which WPF's loop dispatches, so the exception unwinds through user32's DispatchMessage. (Control Flow
/// Guard refuses RaiseException itself as a window procedure.) A native error during a call into the control, such as
/// Connect, which runs its own message loop, is checked through the controller with a fake control.
/// </summary>
internal static class NativeWindowErrorChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;

    /// <summary>
    /// Two tabs fail on their own, one from its control's work window (the live path) and one from a window inside its
    /// session area, each with its message and a fresh control; RDCM and the third tab stay open and unaffected.
    /// </summary>
    public static void OnlyThatTabEnds()
    {
        // A loopback listener that accepts and never answers: the tabs stay connecting, with no call into the control
        // under way, so WPF's loop is what dispatches the test messages. Nothing reaches a real host.
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen(8);
        var port = ((IPEndPoint)listener.LocalEndPoint!).Port;
        using var fixture = new Fixture();
        var names = new[] { "Work window tab", "Session area tab", "Other tab" };
        fixture.Profiles.Save(names.Select(name => new ConnectionProfile { Name = name, Host = "127.0.0.1", Port = port }).ToList());
        var window = fixture.Open();
        try
        {
            var open = typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!;
            var tabs = names.Select(name =>
            {
                open.Invoke(window, [window.Profiles.Single(item => item.Name == name)]);
                var tab = window.Tabs.Last();
                tab.Session.EnsureHandle();
                return tab;
            }).ToList();
            var (workTab, areaTab, other) = (tabs[0], tabs[1], tabs[2]);
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1.5));
            Require(tabs.All(tab => tab.Session.Snapshot.State == RdpSessionState.Connecting),
                $"Every tab is connecting before the errors (states {string.Join(", ", tabs.Select(tab => tab.Session.Snapshot.State))}).");
            Require(tabs.All(tab => tab.Session.GuardedControlWindows.Count == 1) &&
                    tabs.SelectMany(tab => tab.Session.GuardedControlWindows).Distinct().Count() == 3,
                $"Each tab's guard holds its own control's work window ({string.Join(", ", tabs.Select(tab => tab.Session.GuardedControlWindows.Count))}).");

            var faultedWorkWindow = workTab.Session.GuardedControlWindows.Single();
            RaiseAndWait(workTab, parent => RaisingWindow.Subclass(faultedWorkWindow), "its control's work window");
            RaiseAndWait(areaTab, parent => RaisingWindow.CreateChild(areaTab.Session.Handle), "a window in its session area");

            Require(window.IsVisible && window.IsEnabled && window.Tabs.Count == 3, "RDCM's window is open and enabled, with all three tabs.");
            Require(other.Session.Snapshot.State == RdpSessionState.Connecting && other.Session.Snapshot.EndReason != RdpEndReason.ControlError,
                $"The third tab is still connecting, unaffected (state {other.Session.Snapshot.State}).");
            Require(workTab.Session.GuardedControlWindows.Count == 1 && areaTab.Session.GuardedControlWindows.Count == 1,
                "Each fresh control's work window is held by its own tab again.");
            Require(!IsWindow(faultedWorkWindow) && !workTab.Session.GuardedControlWindows.Contains(faultedWorkWindow),
                "The faulted control's work window went with it, so no session can claim it.");
        }
        finally
        {
            // Closing the tabs first keeps the "sessions are still active" question from holding the window open.
            var close = typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!;
            foreach (var tab in window.Tabs.ToList()) close.Invoke(window, [tab, false]);
            LiveLabChecks.Pump(TimeSpan.FromMilliseconds(500));
            window.Close();
        }
    }

    private static void RaiseAndWait(WorkspaceTab tab, Func<IntPtr, RaisingWindow> create, string where)
    {
        var generationBefore = tab.Session.ControlGeneration;
        Exception? escaped = null;
        using (var raising = create(tab.Session.Handle))
        {
            raising.Raise();
            try
            {
                LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State == RdpSessionState.Failed &&
                                              tab.Session.ControlGeneration != generationBefore, TimeSpan.FromSeconds(10));
            }
            catch (Exception exception)
            {
                escaped = exception;
            }
        }
        Require(escaped is null,
            $"A native error from {where} stays out of the message loop (it left it as {escaped?.GetType().Name}, which closes RDCM).");
        var snapshot = tab.Session.Snapshot;
        Require(snapshot is { State: RdpSessionState.Failed, EndReason: RdpEndReason.ControlError } &&
                snapshot.Message == RdpConnectionController.NativeWindowErrorMessage &&
                snapshot.Detail == RdpConnectionController.NativeWindowErrorDetail &&
                snapshot.Failure is { Category: RdpFailureCategory.ClientError } && !snapshot.NativeDialogOpen,
            $"A native error from {where} fails its tab with E6's message (state {snapshot.State}, message '{snapshot.Message}').");
        Require(tab.Session.ControlGeneration != generationBefore && tab.Session.ControlGeneration != 0,
            $"After a native error from {where}, the tab's control was replaced by a fresh one, so Reconnect can work.");
    }

    /// <summary>
    /// Host-free: a native error from Connect (which runs the control's own message loop) and one from the control's
    /// window each fail only that session, keep its result, replace the control once, and Reconnect uses the fresh one.
    /// </summary>
    public static void ControllerReplacesFaultedControl()
    {
        // A native error during Connect: the existing "couldn't start" result, then the control is replaced.
        var connect = new FakeSessionHost(Identity("Connect error")) { NativeErrorOnConnectFor = 1 };
        connect.StartCurrent();
        Require(connect.Controller.Snapshot is { State: RdpSessionState.Failed, EndReason: RdpEndReason.ConnectFailed,
                    Message: "Couldn't start the connection", Failure.Category: RdpFailureCategory.ClientError },
            "A native error in Connect fails the attempt with the existing message.");
        Require(connect.Controller.HasPendingWork, "The faulted control is to be replaced.");
        connect.RunPendingWork();
        Require(connect.Created.Count == 2 && connect.Created[0].Disposed && connect.Slot.Current?.Generation == 2,
            "The faulted control was released and a fresh one created.");
        Require(connect.Controller.Snapshot is { State: RdpSessionState.Failed, Message: "Couldn't start the connection" },
            "The replacement keeps the reported result.");
        connect.StartCurrent();
        connect.Controller.Reconnect();
        Require(connect.Current.ConnectCalls == 1 && connect.Controller.State == RdpSessionState.Connecting,
            "Reconnect connects on the fresh control.");

        // A native error from the control's window while connected, in the message that showed its sign-in dialog: the
        // dialog ended with it, so the E6 result and one replacement; later errors are ignored.
        var window = new FakeSessionHost(Identity("Window error"));
        window.StartCurrent();
        var first = window.Current;
        window.Raise(first, controller => controller.OnNativeConnecting());
        window.Raise(first, controller => controller.OnNativeConnected());
        window.Raise(first, controller => controller.OnNativeDialogShown(duringDispatch: 7));
        window.Controller.OnNativeWindowError(unchecked((int)0x80004005), failedDispatch: 7);
        window.Controller.OnNativeWindowError(unchecked((int)0x80004005), failedDispatch: 9);
        Require(window.Controller.Snapshot is { State: RdpSessionState.Failed, EndReason: RdpEndReason.ControlError,
                    Message: RdpConnectionController.NativeWindowErrorMessage, NativeDialogOpen: false,
                    Failure: { Category: RdpFailureCategory.ClientError, ErrorCode: unchecked((int)0x80004005) } },
            "A native error from the control's window fails the session with its own message; the dialog it had open ended.");
        window.RunPendingWork();
        Require(window.Created.Count == 2 && first.Disposed && window.Slot.Current?.Generation == 2,
            "One replacement, even after a second error.");
        Require(window.Controller.Snapshot.Message == RdpConnectionController.NativeWindowErrorMessage,
            "The replacement keeps the E6 result.");

        // A dialog shown outside the failed message may still be open outside RDCM: releasing the control then would
        // block inside it, so the session fails at once and the replacement waits for the dialog to close.
        foreach (var shownIn in new long[] { 0, 3, 8 })
        {
            var prompt = new FakeSessionHost(Identity("Dialog outside"));
            prompt.StartCurrent();
            var faulted = prompt.Current;
            prompt.Raise(faulted, controller => controller.OnNativeConnecting());
            prompt.Raise(faulted, controller => controller.OnNativeDialogShown(shownIn));
            prompt.Controller.OnNativeWindowError(unchecked((int)0x80004005), failedDispatch: 5);
            prompt.RunPendingWork();
            Require(prompt.Controller.Snapshot is { State: RdpSessionState.Failed, NativeDialogOpen: true } &&
                    prompt.Controller.Snapshot.Message == RdpConnectionController.NativeWindowErrorMessage &&
                    prompt.Created.Count == 1 && !faulted.Disposed,
                $"A dialog shown outside the failed message (in {shownIn}) keeps the control until it closes; the session failed.");
            prompt.Raise(faulted, controller => controller.OnNativeDialogClosed());
            prompt.RunPendingWork();
            Require(prompt.Created.Count == 2 && faulted.Disposed && prompt.Slot.Current?.Generation == 2,
                "Once that dialog closed, the faulted control was replaced.");
        }

        // A session that had already ended keeps its result; its faulted control is still replaced.
        var ended = new FakeSessionHost(Identity("Ended"));
        ended.StartCurrent();
        ended.Raise(ended.Current, controller => controller.OnNativeConnecting());
        ended.Raise(ended.Current, controller => controller.OnNativeDisconnected(516));
        var endedMessage = ended.Controller.Snapshot.Message;
        ended.Controller.OnNativeWindowError(unchecked((int)0x80004005));
        ended.RunPendingWork();
        Require(ended.Controller.Snapshot.Message == endedMessage && ended.Created.Count == 2,
            "An ended session keeps its result and gets a fresh control.");
    }

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr window);

    private static SessionIdentity Identity(string name) =>
        new(Guid.NewGuid(), Guid.NewGuid(), name, "host.example", 3389, "user", "Group");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Native window error check failed: {message}");
    }

    /// <summary>A hidden child window whose window procedure raises a native exception for one posted message.</summary>
    private sealed class RaisingWindow : IDisposable
    {
        private const int WsChild = 0x40000000;
        private const int GwlpWndProc = -4;
        private const int RaiseMessage = 0x8000 + 0xE6; // WM_APP + 0xE6, private to this window
        private const uint ExceptionCode = 0xE0000E06; // customer bit set: not a code the runtime maps to its own types
        private readonly IntPtr _window;
        private readonly WindowProc _procedure;
        private IntPtr _original;

        private readonly bool _created;

        private RaisingWindow(IntPtr window, bool created)
        {
            _window = window;
            _created = created;
            _procedure = (target, message, wParam, lParam) =>
            {
                if (message == RaiseMessage) RaiseException(ExceptionCode, 0, 0, IntPtr.Zero);
                return CallWindowProc(_original, target, message, wParam, lParam);
            };
            _original = SetWindowLongPtr(_window, GwlpWndProc, Marshal.GetFunctionPointerForDelegate(_procedure));
            Require(_original != IntPtr.Zero, "The test window was subclassed.");
        }

        /// <summary>A new hidden child window of <paramref name="parent"/>.</summary>
        public static RaisingWindow CreateChild(IntPtr parent)
        {
            var window = CreateWindowEx(0, "STATIC", null, WsChild, 0, 0, 1, 1, parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Require(window != IntPtr.Zero, "The test window was created inside the session area.");
            return new RaisingWindow(window, created: true);
        }

        /// <summary>An existing window; every other message still reaches its own window procedure.</summary>
        public static RaisingWindow Subclass(IntPtr window) => new(window, created: false);

        public void Raise() => Require(PostMessage(_window, RaiseMessage, IntPtr.Zero, IntPtr.Zero), "The message was posted.");

        public void Dispose()
        {
            // A subclassed control window may already be gone with its released control; then there is nothing to restore.
            if (_original != IntPtr.Zero && IsWindow(_window)) SetWindowLongPtr(_window, GwlpWndProc, _original);
            _original = IntPtr.Zero;
            if (_created) DestroyWindow(_window);
            GC.KeepAlive(_procedure);
        }

        private delegate IntPtr WindowProc(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowEx(int exStyle, string className, string? windowName, int style, int x, int y,
            int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);

        [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
        private static extern IntPtr CallWindowProc(IntPtr previous, IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", EntryPoint = "PostMessageW")]
        private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr window);

        [DllImport("kernel32.dll")]
        private static extern void RaiseException(uint code, uint flags, uint argumentCount, IntPtr arguments);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("rdcm-native-error-");
        public ProfileStore Profiles => new(Path.Combine(_folder.FullName, "connections.json"));
        private AppSettingsStore Settings => new(Path.Combine(_folder.FullName, "settings.json"));

        public MainWindow Open()
        {
            var window = new MainWindow(Profiles, Settings) { ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);
            return window;
        }

        public void Dispose() => _folder.Delete(recursive: true);
    }
}
