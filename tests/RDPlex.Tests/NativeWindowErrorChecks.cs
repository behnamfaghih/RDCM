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
    public static void OnlyThatTabEnds() => WithConnectingTabs(["Work window tab", "Session area tab", "Other tab"], (window, tabs) =>
    {
        var (workTab, areaTab, other) = (tabs[0], tabs[1], tabs[2]);
        Require(tabs.All(tab => tab.Session.GuardedControlWindows.Count == 1) &&
                tabs.SelectMany(tab => tab.Session.GuardedControlWindows).Distinct().Count() == 3,
            $"Each tab's guard holds its own control's work window ({string.Join(", ", tabs.Select(tab => tab.Session.GuardedControlWindows.Count))}).");

        var faultedWorkWindow = workTab.Session.GuardedControlWindows.Single();
        RaiseAndWait(workTab, parent => RaisingWindow.Subclass(faultedWorkWindow), "its control's work window");
        RaiseAndWait(areaTab, parent => RaisingWindow.CreateChild(areaTab.Session.Handle), "a window in its session area");

        RequireOthersUnaffected(window, other, 3);
        Require(workTab.Session.GuardedControlWindows.Count == 1 && areaTab.Session.GuardedControlWindows.Count == 1,
            "Each fresh control's work window is held by its own tab again.");
        Require(!IsWindow(faultedWorkWindow) && !workTab.Session.GuardedControlWindows.Contains(faultedWorkWindow),
            "The faulted control's work window went with it, so no session can claim it.");
    });

    /// <summary>
    /// The E3 gap left by 2.0.1: the control's host window (its ActiveX window, subclassed by Windows Forms) and the tab's
    /// panel are Windows Forms windows, so a native error inside their window procedure was caught by Windows Forms before
    /// RDCM's guard saw it, and went to Windows Forms' error handling (its error dialog, or a handler that closes RDCM).
    /// Each window here raises a native exception from its SizeChanged handler while it handles a sent
    /// WM_WINDOWPOSCHANGED, so the exception unwinds through that window's Windows Forms window procedure as one from
    /// the control's own window procedure would. Only that tab may fail, with E6's message and a fresh control.
    /// </summary>
    public static void HostWindowErrorStaysInItsTab() => WithConnectingTabs(["Host window tab", "Panel tab", "Other tab"], (window, tabs) =>
    {
        var reached = new List<Exception>();
        System.Threading.ThreadExceptionEventHandler record = (_, args) => reached.Add(args.Exception);
        // Per thread, and it replaces any handler this thread had (RDCM's own is attached by App, which doesn't run here).
        System.Windows.Forms.Application.ThreadException += record;
        try
        {
            var (hostTab, panelTab, other) = (tabs[0], tabs[1], tabs[2]);
            RaiseInWindowProcedure(hostTab, hostTab.Session.Controls.Cast<System.Windows.Forms.Control>().Single(), "the control's host window", reached);
            RaiseInWindowProcedure(panelTab, panelTab.Session, "its tab's panel", reached);
            RequireOthersUnaffected(window, other, 3);
        }
        finally
        {
            System.Windows.Forms.Application.ThreadException -= record;
        }
    });

    /// <summary>
    /// A1: a native error during any kind of call into a session's control fails only that tab (E6's message, or
    /// "Couldn't start the connection" for Connect) and replaces its control, while RDCM and the other tab are unaffected
    /// and nothing reaches Windows Forms' error handling. The error is a real native exception raised from the test hook
    /// at the start of the call, on a tab connecting to a silent loopback listener. Calls RDCM makes only in a connected
    /// session (the display, full screen, the sign-in method, the disconnect description) are made through the tab's own
    /// adapters, the objects RDCM makes them through.
    /// </summary>
    public static void CallErrorsStayInTheirTab() => WithConnectingTabs(["Calls tab", "Other tab"], (window, tabs) =>
    {
        var (tab, other) = (tabs[0], tabs[1]);
        var session = tab.Session;
        var main = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        var reached = new List<Exception>();
        System.Threading.ThreadExceptionEventHandler record = (_, args) => reached.Add(args.Exception);
        System.Windows.Forms.Application.ThreadException += record;
        string? armed = null;
        var seen = new List<string>();
        EmbeddedRdpControl.BeforeNativeCallForTests = (target, during) =>
        {
            var entry = (ReferenceEquals(target, session) ? "this tab: " : "another tab: ") + during;
            if (!seen.Contains(entry)) seen.Add(entry);
            if (!ReferenceEquals(target, session) || during != armed) return;
            armed = null;
            RaiseException(ExceptionCode, 0, 0, IntPtr.Zero);
        };
        try
        {
            var calls = new (string During, Action Make)[]
            {
                // The session's poll, as its timer runs it (this pump never reaches WM_TIMER, the lowest-priority message).
                ("reading the connection state", () => typeof(EmbeddedRdpControl).GetMethod("Poll", NonPublicInstance)!.Invoke(session, null)),
                ("disconnecting", session.DisconnectSession),
                ("moving keyboard focus into it", () => Require(!session.FocusRemoteDesktop(), "Focus reports failure.")),
                ("making RDPlex the active window again", () => Require(!session.ActivateMainWindow(main), "Activation reports failure.")),
                ("describing why the connection ended", () => Require(Adapter<IRdpNativeClient>(session, "_controller", "_client").DescribeDisconnect(516).Description is null,
                    "No description after the error.")),
                ("reading how the session signed in", () => Require(Adapter<IRdpNativeClient>(session, "_controller", "_client").ReadConnectedAuthenticationType() is null,
                    "No sign-in method after the error.")),
                ("changing the display settings", () => Expect<RemoteDisplayUpdateException>(() =>
                    Adapter<IRemoteDisplayClient>(session, "_display", "_client").Apply(new RemoteDisplaySettings(1024, 768, 0, 0, 100, 100)))),
                ("changing full screen", () => Expect<RdpClientException>(() => Adapter<IFullScreenControl>(session, "_fullScreen", "_control").SetFullScreen(false))),
                ("reading full screen", () => Require(Adapter<IFullScreenControl>(session, "_fullScreen", "_control").ReadFullScreen() is null,
                    "Full screen unknown after the error.")),
                ("setting the connection bar text", () => Expect<RdpClientException>(() =>
                    Adapter<IFullScreenControl>(session, "_fullScreen", "_control").SetConnectionBarText("Synthetic"))),
                ("setting the full-screen title", () => Expect<RdpClientException>(() =>
                    Adapter<IFullScreenControl>(session, "_fullScreen", "_control").SetFullScreenTitle("Synthetic"))),
                ("restricting it to its window", () => Expect<RdpClientException>(() =>
                    Adapter<IFullScreenControl>(session, "_fullScreen", "_control").RestrictToWindow())),
            };
            foreach (var (during, make) in calls)
            {
                ConnectAgain(tab);
                var generationBefore = session.ControlGeneration;
                armed = during;
                make();
                WaitForFailure(tab, generationBefore, reached);
                Require(armed is null, $"The call '{during}' went through the hook (calls seen: {string.Join(", ", seen)}).");
                Require(reached.Count == 0, $"A native error while {during} stays out of Windows Forms' error handling ({reached.FirstOrDefault()?.GetType().Name}).");
                RequireFailedWithE6(tab, generationBefore, $"the call '{during}'");
            }

            // A call error inside a guarded message that also showed the control's sign-in window doesn't end that message,
            // so the window may still be open: the session fails, but its control stays until the window has closed
            // (releasing it earlier blocks inside the control).
            ConnectAgain(tab);
            var beforeDialog = session.ControlGeneration;
            var controller = (RdpConnectionController)typeof(EmbeddedRdpControl).GetField("_controller", NonPublicInstance)!.GetValue(session)!;
            var guardDispatch = typeof(RdpMessageGuard).GetField("_currentDispatch", BindingFlags.NonPublic | BindingFlags.Static)!;
            var outer = guardDispatch.GetValue(null);
            guardDispatch.SetValue(null, 4242L);
            try
            {
                controller.OnNativeDialogShown(4242);
                armed = "moving keyboard focus into it";
                Require(!session.FocusRemoteDesktop(), "Focus reports failure inside the guarded message.");
            }
            finally
            {
                guardDispatch.SetValue(null, outer);
            }
            LiveLabChecks.PumpUntil(() => session.Snapshot.State == RdpSessionState.Failed, TimeSpan.FromSeconds(5));
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
            Require(session.Snapshot is { State: RdpSessionState.Failed, Message: RdpConnectionController.NativeWindowErrorMessage, NativeDialogOpen: true } &&
                    session.ControlGeneration == beforeDialog,
                $"A call error in the message that showed the sign-in window keeps the control while the window is open " +
                $"(state {session.Snapshot.State}, dialog open {session.Snapshot.NativeDialogOpen}, control {beforeDialog} -> {session.ControlGeneration}).");
            // As the control reports the window closing; then the session's poll, as its timer would run it.
            controller.OnNativeDialogClosed();
            typeof(EmbeddedRdpControl).GetMethod("Poll", NonPublicInstance)!.Invoke(session, null);
            LiveLabChecks.PumpUntil(() => session.ControlGeneration != beforeDialog, TimeSpan.FromSeconds(5));
            Require(session.ControlGeneration != beforeDialog, "Once the sign-in window closed, the control was replaced.");

            // Connect itself, from the failed tab: the attempt fails with its existing message and the control is replaced.
            LiveLabChecks.PumpUntil(() => session.Snapshot.State == RdpSessionState.Failed, TimeSpan.FromSeconds(5));
            var beforeConnect = session.ControlGeneration;
            armed = "connecting";
            session.ReconnectSession();
            WaitForFailure(tab, beforeConnect, reached);
            Require(armed is null && reached.Count == 0, "Connect went through the hook and nothing reached Windows Forms.");
            RequireFailedWithE6(tab, beforeConnect, "Connect", "Couldn't start the connection");

            RequireOthersUnaffected(window, other, 2);
        }
        finally
        {
            EmbeddedRdpControl.BeforeNativeCallForTests = null;
            System.Windows.Forms.Application.ThreadException -= record;
        }
    });

    /// <summary>Brings a failed tab back to connecting on its fresh control (once that control has started).</summary>
    private static void ConnectAgain(WorkspaceTab tab)
    {
        if (tab.Session.Snapshot.State != RdpSessionState.Connecting)
        {
            tab.Session.ReconnectSession();
        }
        LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
        Require(tab.Session.Snapshot.State == RdpSessionState.Connecting,
            $"The tab is connecting again before the next call (state {tab.Session.Snapshot.State}, message '{tab.Session.Snapshot.Message}').");
    }

    private static void WaitForFailure(WorkspaceTab tab, int generationBefore, List<Exception> reached) =>
        LiveLabChecks.PumpUntil(() => reached.Count > 0 ||
                                      (tab.Session.Snapshot.State == RdpSessionState.Failed && tab.Session.ControlGeneration != generationBefore),
            TimeSpan.FromSeconds(10));

    /// <summary>The object a session makes its calls into the control through: a field of one of its own fields.</summary>
    private static T Adapter<T>(EmbeddedRdpControl session, string owner, string field)
    {
        var holder = typeof(EmbeddedRdpControl).GetField(owner, NonPublicInstance)!.GetValue(session)!;
        return (T)holder.GetType().GetField(field, NonPublicInstance)!.GetValue(holder)!;
    }

    private static void Expect<TException>(Action action) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }
        throw new InvalidOperationException($"Native window error check failed: the call didn't fail with {typeof(TException).Name}.");
    }

    private static void RaiseInWindowProcedure(WorkspaceTab tab, System.Windows.Forms.Control target, string where, List<Exception> reached)
    {
        var generationBefore = tab.Session.ControlGeneration;
        var armed = true;
        EventHandler raise = (_, _) =>
        {
            if (!armed) return;
            armed = false;
            RaiseException(ExceptionCode, 0, 0, IntPtr.Zero);
        };
        target.SizeChanged += raise;
        Exception? escaped = null;
        try
        {
            // SetWindowPos sends WM_WINDOWPOSCHANGED to the window procedure before it returns.
            SetWindowPos(target.Handle, IntPtr.Zero, 0, 0, target.Width + 7, target.Height + 5, SwpNoMove | SwpNoZOrder | SwpNoActivate);
            LiveLabChecks.PumpUntil(() => reached.Count > 0 ||
                                          (tab.Session.Snapshot.State == RdpSessionState.Failed && tab.Session.ControlGeneration != generationBefore),
                TimeSpan.FromSeconds(10));
        }
        catch (Exception exception)
        {
            escaped = exception;
        }
        finally
        {
            target.SizeChanged -= raise;
        }
        Require(!armed, $"The test raised its error in {where}'s window procedure.");
        Require(reached.Count == 0 && escaped is null,
            $"A native error in {where}'s window procedure stays out of Windows Forms' error handling (it reached it as " +
            $"{reached.FirstOrDefault()?.GetType().Name ?? escaped?.GetType().Name}, which shows Windows Forms' error dialog or closes RDPlex).");
        RequireFailedWithE6(tab, generationBefore, where);
    }

    private static void RequireFailedWithE6(WorkspaceTab tab, int generationBefore, string where, string message = RdpConnectionController.NativeWindowErrorMessage)
    {
        var snapshot = tab.Session.Snapshot;
        Require(snapshot is { State: RdpSessionState.Failed, Failure.Category: RdpFailureCategory.ClientError } &&
                snapshot.Message == message && !snapshot.NativeDialogOpen &&
                (message != RdpConnectionController.NativeWindowErrorMessage ||
                 (snapshot.EndReason == RdpEndReason.ControlError && snapshot.Detail == RdpConnectionController.NativeWindowErrorDetail)),
            $"A native error from {where} fails its tab with '{message}' (state {snapshot.State}, message '{snapshot.Message}').");
        Require(tab.Session.ControlGeneration != generationBefore && tab.Session.ControlGeneration != 0,
            $"After a native error from {where}, the tab's control was replaced by a fresh one, so Reconnect can work.");
    }

    private static void RequireOthersUnaffected(MainWindow window, WorkspaceTab other, int tabCount)
    {
        Require(window.IsVisible && window.IsEnabled && window.Tabs.Count == tabCount, $"RDPlex's window is open and enabled, with all {tabCount} tabs.");
        Require(other.Session.Snapshot.State == RdpSessionState.Connecting && other.Session.Snapshot.EndReason != RdpEndReason.ControlError,
            $"The other tab is still connecting, unaffected (state {other.Session.Snapshot.State}).");
    }

    /// <summary>
    /// Opens one tab per name, each connecting to a loopback listener that accepts and never answers, so the tabs stay
    /// connecting with no call into the control under way. Nothing reaches a real host. Closes the tabs and RDCM after.
    /// </summary>
    private static void WithConnectingTabs(string[] names, Action<MainWindow, IReadOnlyList<WorkspaceTab>> body)
    {
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen(8);
        var port = ((IPEndPoint)listener.LocalEndPoint!).Port;
        using var fixture = new Fixture();
        fixture.Profiles.Save(names.Select(name => new ConnectionProfile { Name = name, Host = "127.0.0.1", Port = port }).ToList());
        var window = fixture.Open();
        try
        {
            var tabs = names.Select(name => OpenConnectingTab(window, name)).ToList();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1.5));
            Require(tabs.All(tab => tab.Session.Snapshot.State == RdpSessionState.Connecting),
                $"Every tab is connecting before the errors (states {string.Join(", ", tabs.Select(tab => tab.Session.Snapshot.State))}).");
            body(window, tabs);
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

    private static WorkspaceTab OpenConnectingTab(MainWindow window, string name)
    {
        var open = typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!;
        open.Invoke(window, [window.Profiles.Single(item => item.Name == name)]);
        var tab = window.Tabs.Last();
        tab.Session.EnsureHandle();
        return tab;
    }

    private const uint ExceptionCode = 0xE0000E06; // customer bit set: not a code the runtime maps to its own types
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    [DllImport("kernel32.dll")]
    private static extern void RaiseException(uint code, uint flags, uint argumentCount, IntPtr arguments);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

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
            $"A native error from {where} stays out of the message loop (it left it as {escaped?.GetType().Name}, which closes RDPlex).");
        RequireFailedWithE6(tab, generationBefore, where);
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

        // A native error while Poll reads the state: E6's result (no longer "close the tab and connect again"), the
        // control replaced in that same poll, and Reconnect connects on the fresh one.
        var read = new FakeSessionHost(Identity("Read error"));
        read.StartCurrent();
        read.Raise(read.Current, controller => controller.OnNativeConnecting());
        read.NativeErrorOnReadFor = read.Current.Generation;
        read.Controller.Poll();
        Require(read.Controller.Snapshot is { State: RdpSessionState.Failed, EndReason: RdpEndReason.ControlError,
                    Message: RdpConnectionController.NativeWindowErrorMessage, Detail: RdpConnectionController.NativeWindowErrorDetail,
                    Failure.Category: RdpFailureCategory.ClientError },
            $"A native error while reading the state fails the session with E6's message (message '{read.Controller.Snapshot.Message}').");
        Require(read.Created.Count == 2 && read.Created[0].Disposed && read.Slot.Current?.Generation == 2,
            "The faulted control was replaced in the same poll.");
        read.StartCurrent();
        read.Controller.Reconnect();
        Require(read.Current.ConnectCalls == 1 && read.Controller.State == RdpSessionState.Connecting,
            "Reconnect connects on the fresh control after a native error while reading the state.");

        // A fresh control that fails too before anyone asks to connect again stays until Reconnect: a control that always
        // fails can't make RDCM replace controls without end. Reconnect allows one more replacement.
        var again = new FakeSessionHost(Identity("Fails again"));
        again.StartCurrent();
        again.Raise(again.Current, controller => controller.OnNativeConnecting());
        again.Controller.OnNativeWindowError(unchecked((int)0x80004005));
        again.RunPendingWork();
        again.StartCurrent();
        var second = again.Current;
        again.Controller.OnNativeWindowError(unchecked((int)0x80004005));
        again.RunPendingWork();
        Require(again.Created.Count == 2 && !second.Disposed && again.Slot.Current == second &&
                again.Controller.Snapshot is { State: RdpSessionState.Failed, Message: RdpConnectionController.NativeWindowErrorMessage },
            $"A second native error before a new request to connect keeps the control (controls created: {again.Created.Count}).");
        again.Controller.Reconnect();
        again.RunPendingWork();
        Require(again.Created.Count == 3 && second.Disposed && second.ConnectCalls == 0,
            $"Reconnect replaces the kept control before connecting, never connecting it (controls created: {again.Created.Count}, " +
            $"connect calls on it: {second.ConnectCalls}).");
        again.StartCurrent();
        Require(again.Current.ConnectCalls == 1 && again.Controller.State == RdpSessionState.Connecting,
            "The new attempt connects on the fresh control.");
        // Once that control has connected, a later native error gets its own replacement at once.
        var third = again.Current;
        again.Raise(third, controller => controller.OnNativeConnecting());
        again.Raise(third, controller => controller.OnNativeConnected());
        again.Controller.OnNativeWindowError(unchecked((int)0x80004005));
        again.RunPendingWork();
        Require(again.Created.Count == 4 && third.Disposed,
            $"A native error after a successful connection replaces the control at once (controls created: {again.Created.Count}).");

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
