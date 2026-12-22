using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using RDCM;

/// <summary>
/// B1 full screen (TD-05): the control's own full screen, checked with scripted fakes only. Nothing here connects,
/// reads user data, changes Windows settings or creates a Remote Desktop session.
/// </summary>
internal static class FullScreenChecks
{
    private const int NotImplemented = unchecked((int)0x80004001);

    public static void RunAll(Action<string, Action> run)
    {
        run("full screen: nothing is sent while full screen (a queued resize included), then exactly one update and no new attempt",
            EnterAndLeave);
        run("full screen: events from a released generation and duplicate enter or leave events change nothing", StaleAndDuplicateEvents);
        run("full screen: a dropped connection, replacement or auto-reconnect returns to windowed without an extra update",
            DropReplacementAndReconnect);
        run("full screen: an unsupported or failing control keeps the session windowed, explains why and logs only error codes",
            Unavailable);
        run("full screen: the watchdog recovers a lost enter or leave event once and gives up an unconfirmed request", Watchdog);
        run("full screen: the connection bar shows a safe profile name, never a Quick Connect address", ConnectionBarText);
        run("full screen: a temporary session's bar and title are protected before connecting; unprotected, RDPlex never requests " +
            "full screen and retries exit after an unexpected event", PrivateLabel);
        run("full screen: windowed-only fallback is confirmed before Connect, including on retry", WindowedOnly);
        run("full screen: native events use DISPIDs 5 and 6 and the connection bar text is vtable slot 35", NativeContract);
        run("B3 monitors: UseMultimon is declared at the vtable slots mstscax's type library gives IMsRdpClientNonScriptable5",
            MultimonContract);
        run("full screen: RDPlex activates the control's full-screen window and returns to the tab only from its own foreground (R1-D4)",
            ForegroundRules);
        run("B3 monitors: both container-handled full-screen requests reach the session, never as entry or exit, and a failing " +
            "receiver stays out of COM", SpanningRequests);
        run("B3 monitors: a session connected across every monitor gets one display update that fits it to its tab, and one for the " +
            "monitor full screen covers when the host laid out the tab's size", SpanningConnectFitsTab);
        run("B3 monitors: after an auto-reconnect in full screen, a host that laid out the tab's size again is asked once more to fill " +
            "the monitor, and leaving still fits the tab once", SpanningReconnectAsksAgain);
        run("B3 monitors: full screen covers every monitor when the host gives them all, else the one it gave, else the monitor RDPlex is on",
            SpanningBounds);
        run("B3 monitors: the spanning window covers the virtual screen, is owned by RDPlex, ignores scale changes, turns a close into " +
            "leaving full screen and gives the session's control back to its tab", SpanningWindowHoldsAndReturns);
    }

    private static void SpanningRequests()
    {
        static int DispId(string name) => typeof(IMsTscAxEvents).GetMethod(name)!.GetCustomAttribute<DispIdAttribute>()!.Value;
        var library = TypeLibraryMembers(typeof(IMsTscAxEvents).GUID);
        int Declared(string name) => library.SingleOrDefault(member => member.Name == name).MemberId;
        Require(DispId(nameof(IMsTscAxEvents.OnRequestGoFullScreen)) == Declared("OnRequestGoFullScreen") &&
                DispId(nameof(IMsTscAxEvents.OnRequestLeaveFullScreen)) == Declared("OnRequestLeaveFullScreen") &&
                DispId(nameof(IMsTscAxEvents.OnEnterFullScreenMode)) == Declared("OnEnterFullScreenMode") &&
                DispId(nameof(IMsTscAxEvents.OnLeaveFullScreenMode)) == Declared("OnLeaveFullScreenMode"),
            $"The full-screen events and requests use the DISPIDs the installed control's type library gives them " +
            $"({Declared("OnRequestGoFullScreen")} and {Declared("OnRequestLeaveFullScreen")} for the requests).");
        var events = new List<bool>();
        var requests = 0;
        var sink = new RdpClientEventSink(_ => throw new InvalidOperationException("Not dispatched to the controller."), _ => true,
            fullScreenChanged: events.Add, fullScreenRequested: () => requests++);
        sink.OnRequestGoFullScreen();
        sink.OnRequestLeaveFullScreen();
        Require(requests == 2 && events.Count == 0, "Each request reaches the session's receiver, and neither is taken as entry or exit.");
        var failing = new RdpClientEventSink(_ => { }, _ => true, fullScreenRequested: () => throw new InvalidOperationException("Receiver failed."));
        failing.OnRequestGoFullScreen();
        failing.OnRequestLeaveFullScreen();
        var silent = new RdpClientEventSink(_ => { }, _ => true);
        silent.OnRequestGoFullScreen();
        silent.OnRequestLeaveFullScreen();
    }

    private static void SpanningReconnectAsksAgain()
    {
        static string Sizes(FakeDisplayClient client) =>
            string.Join(", ", client.Applied.Select(s => $"{s.DesktopWidth}x{s.DesktopHeight}"));
        var monitor = new SessionAreaMetrics(1920, 1080, new Dpi(120));

        // The host accepted the monitor's size, then an auto-reconnect restored the tab's desktop (black bars again).
        var client = new FakeDisplayClient { Connected = true };
        var delay = new FakeSettleDelay();
        var display = new RemoteDisplayCoordinator(client, () => client.Connected, delay.Restart,
            () => new SessionAreaMetrics(1024, 768, new Dpi(96)));
        display.SetSessionArea(new SessionAreaMetrics(1024, 768, new Dpi(96)));
        display.SettingsForConnect();
        display.OnConnected();
        delay.Elapse(display);
        display.SuspendForFullScreen();
        display.FitFullScreen(monitor);
        Require(client.Applied is [{ DesktopWidth: 1920, DesktopHeight: 1080 }], $"Full screen fills the monitor first ({Sizes(client)}).");
        client.Connected = false;
        display.FitFullScreen(monitor);
        client.Connected = true;
        display.OnConnected();
        display.OnRemoteSizeAcrossMonitors(1024, 768);
        delay.Elapse(display);
        Require(display.IsSuspended && client.Applied.Count == 1 && display.FullScreenUpdatesTried == 1,
            "Reconnecting in full screen, and the host reporting the tab's size again, send nothing by themselves.");
        display.FitFullScreen(monitor);
        display.FitFullScreen(monitor);
        Require(client.Applied is [_, { DesktopWidth: 1920, DesktopHeight: 1080 }] && display.FullScreenUpdatesTried == 2,
            $"After the reconnect the host is asked once more for the monitor, and only once ({Sizes(client)}; " +
            $"{display.FullScreenUpdatesTried} tried).");
        display.ResumeAfterFullScreen(resync: true);
        delay.Elapse(display);
        Require(client.Applied is [_, _, { DesktopWidth: 1024, DesktopHeight: 768 }], $"Leaving fits the tab once ({Sizes(client)}).");

        // A host that refused is asked again once after a reconnect, never more within it.
        var refusing = new FakeDisplayClient { Connected = true };
        var refusingDelay = new FakeSettleDelay();
        var refused = new RemoteDisplayCoordinator(refusing, () => refusing.Connected, refusingDelay.Restart,
            () => new SessionAreaMetrics(1024, 768, new Dpi(96)));
        refused.SetSessionArea(new SessionAreaMetrics(1024, 768, new Dpi(96)));
        refused.SettingsForConnect();
        refused.OnConnected();
        refusingDelay.Elapse(refused);
        refused.SuspendForFullScreen();
        refusing.Reject = true;
        refused.FitFullScreen(monitor);
        refused.FitFullScreen(monitor);
        refused.OnConnected();
        refused.FitFullScreen(monitor);
        refused.FitFullScreen(monitor);
        Require(refused.FullScreenUpdatesTried == 2 && refused.FullScreenUpdatesAccepted == 0,
            $"A refusing host is asked once per connection ({refused.FullScreenUpdatesTried} tried).");
        // Leaving tries the tab's size once; later settles with the tab unchanged don't try again.
        var failures = 0;
        refused.UpdateFailed += (_, _, _) => failures++;
        refused.ResumeAfterFullScreen(resync: true);
        refusingDelay.Elapse(refused);
        refused.OnControlResized();
        refusingDelay.Elapse(refused);
        refused.OnControlResized();
        refusingDelay.Elapse(refused);
        Require(failures <= 1, $"After leaving, a refusing host isn't asked again at every settle ({failures} refused updates).");

        // A reconnect out of full screen changes nothing here: the usual fit check runs instead.
        var windowed = new FakeDisplayClient { Connected = true };
        var windowedDelay = new FakeSettleDelay();
        var tab = new RemoteDisplayCoordinator(windowed, () => windowed.Connected, windowedDelay.Restart,
            () => new SessionAreaMetrics(1024, 768, new Dpi(96)));
        tab.SetSessionArea(new SessionAreaMetrics(1024, 768, new Dpi(96)));
        tab.SettingsForConnect();
        tab.OnConnected();
        windowedDelay.Elapse(tab);
        tab.OnConnected();
        windowedDelay.Elapse(tab);
        tab.FitFullScreen(monitor);
        Require(windowed.Applied.Count == 0 && tab.FullScreenUpdatesTried == 0,
            $"A reconnect in the tab sends nothing when the tab's size is unchanged ({Sizes(windowed)}).");
    }

    private static void SpanningConnectFitsTab()
    {
        var client = new FakeDisplayClient { Connected = true };
        var delay = new FakeSettleDelay();
        var display = new RemoteDisplayCoordinator(client, () => client.Connected, delay.Restart,
            () => new SessionAreaMetrics(1024, 768, new Dpi(96)));
        display.SetSessionArea(new SessionAreaMetrics(1024, 768, new Dpi(96)));
        display.SettingsForConnect();
        display.OnConnectAcrossMonitors();
        display.OnConnected();
        delay.Elapse(display);
        Require(client.Applied is [{ DesktopWidth: 1024, DesktopHeight: 768 }],
            $"One update fits the session to its tab ({string.Join(", ", client.Applied.Select(s => $"{s.DesktopWidth}x{s.DesktopHeight}"))}).");
        display.OnControlResized();
        delay.Elapse(display);
        Require(client.Applied.Count == 1, "Only once: the tab's size is then the size sent.");
        display.OnRemoteSizeAcrossMonitors(1024, 768);
        delay.Elapse(display);
        Require(client.Applied.Count == 1, "The remote desktop reporting the size sent changes nothing.");
        display.OnRemoteSizeAcrossMonitors(3440, 2520);
        delay.Elapse(display);
        Require(client.Applied is [_, { DesktopWidth: 1024, DesktopHeight: 768 }],
            "Laid out across the monitors again (a host's hand-over) in its tab, the session is fitted to the tab once more.");
        display.SuspendForFullScreen();
        display.OnRemoteSizeAcrossMonitors(3440, 2520);
        delay.Elapse(display);
        Require(client.Applied.Count == 2, "Nothing is sent while full screen.");
        // The host laid out one monitor at the tab's size: one update for the monitor full screen covers, then the tab again.
        display.FitFullScreen(new SessionAreaMetrics(1920, 1080, new Dpi(120)));
        display.FitFullScreen(new SessionAreaMetrics(1920, 1080, new Dpi(120)));
        Require(client.Applied is [_, _, { DesktopWidth: 1920, DesktopHeight: 1080 }] && display.FullScreenUpdatesAccepted == 1,
            $"In full screen on one monitor, one update fills it ({string.Join(", ", client.Applied.Select(s => $"{s.DesktopWidth}x{s.DesktopHeight}"))}).");
        display.ResumeAfterFullScreen(resync: true);
        delay.Elapse(display);
        Require(client.Applied is [_, _, _, { DesktopWidth: 1024, DesktopHeight: 768 }], "Leaving full screen fits the tab again.");
        display.SuspendForFullScreen();
        client.Connected = false;
        display.FitFullScreen(new SessionAreaMetrics(1920, 1080, new Dpi(120)));
        client.Connected = true;
        display.SetResolution(RemoteDisplayOptions.Resolutions.Single(item => item.Width == 1920));
        display.FitFullScreen(new SessionAreaMetrics(2560, 1440, new Dpi(96)));
        display.SetResolution(RemoteDisplayOptions.Resolutions[0]);
        display.ResumeAfterFullScreen(resync: false);
        delay.Elapse(display);
        Require(display.FullScreenUpdatesTried == 1 && client.Applied.Count == 4,
            $"Nothing is asked for a monitor while not connected or with a fixed resolution ({display.FullScreenUpdatesTried} tried).");
        display.FitFullScreen(new SessionAreaMetrics(1920, 1080, new Dpi(120)));
        Require(client.Applied.Count == 4, "Out of full screen, nothing is sent for a monitor.");
        display.SuspendForFullScreen();
        client.Reject = true;
        display.FitFullScreen(new SessionAreaMetrics(1920, 1080, new Dpi(120)));
        display.FitFullScreen(new SessionAreaMetrics(1920, 1080, new Dpi(120)));
        Require(display.FullScreenUpdatesTried == 2 && display.FullScreenUpdatesAccepted == 1 && client.Applied.Count == 4,
            $"A host that refuses is asked once a full screen ({display.FullScreenUpdatesTried} tried, {display.FullScreenUpdatesAccepted} accepted).");
        client.Reject = false;

        var clampClient = new FakeDisplayClient { Connected = true };
        var clampDelay = new FakeSettleDelay();
        var clamping = new RemoteDisplayCoordinator(clampClient, () => clampClient.Connected, clampDelay.Restart,
            () => new SessionAreaMetrics(1024, 768, new Dpi(96)));
        clamping.SetSessionArea(new SessionAreaMetrics(1024, 768, new Dpi(96)));
        clamping.SettingsForConnect();
        clamping.OnConnectAcrossMonitors();
        clamping.OnConnected();
        clampDelay.Elapse(clamping);
        clamping.OnRemoteSizeAcrossMonitors(800, 600);
        clampDelay.Elapse(clamping);
        clamping.OnRemoteSizeAcrossMonitors(800, 600);
        clampDelay.Elapse(clamping);
        Require(clampClient.Applied.Count == 2,
            $"A host that answers with another size is asked once more, not again for the same answer ({clampClient.Applied.Count} updates).");
        clamping.OnRemoteSizeAcrossMonitors(1024, 768);
        clamping.OnRemoteSizeAcrossMonitors(800, 600);
        clampDelay.Elapse(clamping);
        Require(clampClient.Applied.Count == 3, "Once the host has shown the size sent, a later different layout is answered again.");

        var single = new FakeDisplayClient { Connected = true };
        var singleDelay = new FakeSettleDelay();
        var oneMonitor = new RemoteDisplayCoordinator(single, () => single.Connected, singleDelay.Restart,
            () => new SessionAreaMetrics(1024, 768, new Dpi(96)));
        oneMonitor.SetSessionArea(new SessionAreaMetrics(1024, 768, new Dpi(96)));
        oneMonitor.SettingsForConnect();
        oneMonitor.OnConnected();
        singleDelay.Elapse(oneMonitor);
        Require(single.Applied.Count == 0, "A session on one monitor still connects at its tab's size and needs no update.");

        var fixedClient = new FakeDisplayClient { Connected = false };
        var fixedDelay = new FakeSettleDelay();
        var fixedSize = new RemoteDisplayCoordinator(fixedClient, () => fixedClient.Connected, fixedDelay.Restart,
            () => new SessionAreaMetrics(1024, 768, new Dpi(96)));
        fixedSize.SetSessionArea(new SessionAreaMetrics(1024, 768, new Dpi(96)));
        fixedSize.SetResolution(RemoteDisplayOptions.Resolutions.Single(item => item.Width == 1920));
        fixedSize.SettingsForConnect();
        fixedSize.OnConnectAcrossMonitors();
        fixedClient.Connected = true;
        fixedSize.OnConnected();
        fixedDelay.Elapse(fixedSize);
        Require(fixedClient.Applied is [{ DesktopWidth: 1920, DesktopHeight: 1080 }],
            "A fixed resolution is sent once too, so the tab shows that resolution rather than the layout across the monitors.");
    }

    private static void SpanningBounds()
    {
        System.Drawing.Rectangle top = new(-702, -1440, 3440, 1440), primary = new(0, 0, 1920, 1080), all = new(-702, -1440, 3440, 2520);
        System.Drawing.Rectangle[] monitors = [top, primary];
        Require(SpanningWindow.BoundsFor(all, monitors, primary, matchesLocal: true, System.Drawing.Rectangle.FromLTRB(-702, -1440, 2738, 1080)) == all,
            "A remote layout that matches the local monitors spans the virtual screen.");
        Require(SpanningWindow.BoundsFor(all, monitors, top, matchesLocal: false, primary) == primary,
            "A host that gave one monitor, at the primary monitor's place, gets that monitor, wherever RDPlex is.");
        Require(SpanningWindow.BoundsFor(all, monitors, top, matchesLocal: false, new System.Drawing.Rectangle(0, 0, 944, 620)) == top &&
                SpanningWindow.BoundsFor(all, monitors, primary, matchesLocal: false, null) == primary,
            "A layout at no monitor's place (a host that kept the tab's size), or none known, gets the monitor RDPlex is on.");
        System.Drawing.Rectangle left = new(-1920, 0, 1920, 1080);
        Require(SpanningWindow.BoundsFor(new(-1920, 0, 3840, 1080), [left, primary], left, matchesLocal: false, primary) == left,
            "A desktop filling a monitor the size of RDPlex's stays on RDPlex's, even at another same-size monitor's place.");
        Require(SpanningWindow.ShowsSmallerDesktop(new(944, 620), new(1920, 1080)) && SpanningWindow.ShowsSmallerDesktop(new(1920, 620), new(1920, 1080)) &&
                !SpanningWindow.ShowsSmallerDesktop(new(1920, 1080), new(1920, 1080)) && !SpanningWindow.ShowsSmallerDesktop(new(3440, 2520), new(1920, 1080)) &&
                !SpanningWindow.ShowsSmallerDesktop(new(2000, 600), new(1920, 1080)),
            "Only a desktop smaller than the covered monitor is asked to fill it; an exact or larger layout is left alone.");
    }

    private const int WmDpiChanged = 0x02E0;
    private const int WmClose = 0x0010;
    private const uint GwOwner = 4;

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    private static void SpanningWindowHoldsAndReturns()
    {
        using var main = new System.Windows.Forms.Form { Text = "RDPlex stand-in", StartPosition = System.Windows.Forms.FormStartPosition.Manual,
            Bounds = new System.Drawing.Rectangle(40, 40, 640, 480), ShowInTaskbar = false };
        var home = new System.Windows.Forms.Panel { Dock = System.Windows.Forms.DockStyle.Fill };
        var session = new System.Windows.Forms.Panel { Dock = System.Windows.Forms.DockStyle.Fill };
        home.Controls.Add(session);
        main.Controls.Add(home);
        main.Show();
        var leaves = 0;
        var spanning = new SpanningWindow("Web 01", System.Drawing.Color.Black, () => leaves++);
        try
        {
            spanning.Present(session, main.Handle);
            var virtualScreen = System.Windows.Forms.SystemInformation.VirtualScreen;
            Require(ReferenceEquals(session.Parent, spanning) && spanning.Visible && spanning.Bounds == virtualScreen,
                $"The session's control is in the window, which covers the virtual screen ({spanning.Bounds} for {virtualScreen}).");
            Require(spanning.FormBorderStyle == System.Windows.Forms.FormBorderStyle.None && !spanning.ShowInTaskbar &&
                    GetWindow(spanning.Handle, GwOwner) == main.Handle && spanning.Text == "Web 01",
                "Borderless, owned by RDPlex's main window (so not in the taskbar or Alt+Tab on its own), named for the connection.");

            var suggested = Marshal.AllocHGlobal(16);
            try
            {
                Marshal.WriteInt32(suggested, 0, 10);
                Marshal.WriteInt32(suggested, 4, 10);
                Marshal.WriteInt32(suggested, 8, 410);
                Marshal.WriteInt32(suggested, 12, 310);
                SendMessage(spanning.Handle, WmDpiChanged, (144 << 16) | 144, suggested);
            }
            finally
            {
                Marshal.FreeHGlobal(suggested);
            }
            Require(spanning.Bounds == virtualScreen, $"A monitor's scale change doesn't resize it ({spanning.Bounds}).");

            spanning.Close();
            Require(leaves == 1 && !spanning.IsDisposed && ReferenceEquals(session.Parent, spanning) && !session.IsDisposed,
                "Closing it (Alt+F4) asks to leave full screen instead, and the session's control stays in it, not disposed.");

            spanning.ReturnTo(home, session);
            Require(ReferenceEquals(session.Parent, home) && !session.IsDisposed && spanning.IsDisposed,
                "Leaving gives the control back to its tab and closes the window.");

            var outside = new SpanningWindow("Web 01", System.Drawing.Color.Black, () => leaves++);
            outside.Present(session, main.Handle);
            SendMessage(outside.Handle, WmClose, IntPtr.Zero, IntPtr.Zero);
            Require(leaves == 2 && outside.IsDisposed && session.Parent is null && !session.IsDisposed,
                "Closed from outside (another program, or Windows), the window goes but takes the control out first, and asks to leave.");
            outside.ReturnTo(home, session);
            Require(ReferenceEquals(session.Parent, home) && !session.IsDisposed, "Leaving then gives the control back to its tab.");

            var released = new System.Windows.Forms.Panel();
            var again = new SpanningWindow("Web 01", System.Drawing.Color.Black, () => leaves++);
            again.Present(released, main.Handle);
            again.ReturnTo(home, session);
            Require(released.Parent is null && !released.IsDisposed && again.IsDisposed && ReferenceEquals(session.Parent, home),
                "A control that is no longer the session's (a released generation) leaves the window without being disposed by it, " +
                "and isn't put in the tab.");
            released.Dispose();
        }
        finally
        {
            if (!spanning.IsDisposed)
            {
                spanning.Controls.Clear();
                spanning.Dispose();
            }
        }
    }

    private static void ForegroundRules()
    {
        IntPtr main = 0x100, fullScreen = 0x200, other = 0x300;
        Require(SessionFullScreen.WindowToActivateAfterEntering(main, main, fullScreen, focusRootIsOwn: true) == fullScreen,
            "RDPlex's main window in the foreground hands it to the control's full-screen window, which has keyboard focus.");
        Require(SessionFullScreen.WindowToActivateAfterEntering(main, other, fullScreen, focusRootIsOwn: true) == IntPtr.Zero,
            "Another program in the foreground keeps it.");
        Require(SessionFullScreen.WindowToActivateAfterEntering(main, fullScreen, fullScreen, focusRootIsOwn: true) == IntPtr.Zero,
            "Nothing changes once the full-screen window is the foreground window.");
        Require(SessionFullScreen.WindowToActivateAfterEntering(main, main, main, focusRootIsOwn: true) == IntPtr.Zero &&
                SessionFullScreen.WindowToActivateAfterEntering(main, main, IntPtr.Zero, focusRootIsOwn: false) == IntPtr.Zero,
            "Keyboard focus still in RDPlex's main window, or nowhere, activates nothing.");
        Require(SessionFullScreen.WindowToActivateAfterEntering(main, main, other, focusRootIsOwn: false) == IntPtr.Zero,
            "Another process's window is never activated.");
        Require(SessionFullScreen.WindowToActivateAfterEntering(IntPtr.Zero, IntPtr.Zero, fullScreen, focusRootIsOwn: true) == IntPtr.Zero,
            "Without a main window nothing is activated.");

        Require(SessionFullScreen.ReturnsToTabAfterLeaving(connected: true, tabSelected: true, foregroundIsOwn: true),
            "A connected session in the selected tab returns RDPlex to the foreground with keyboard focus in the session.");
        Require(!SessionFullScreen.ReturnsToTabAfterLeaving(connected: true, tabSelected: true, foregroundIsOwn: false) &&
                !SessionFullScreen.ReturnsToTabAfterLeaving(connected: true, tabSelected: false, foregroundIsOwn: true) &&
                !SessionFullScreen.ReturnsToTabAfterLeaving(connected: false, tabSelected: true, foregroundIsOwn: true),
            "Another program's foreground, another selected tab or an ended session (its own path) changes nothing.");
    }

    private static void EnterAndLeave()
    {
        // One synthetic session: its controller (attempts), display and full screen are the ones the request goes through.
        var identity = new SessionIdentity(Guid.NewGuid(), Guid.NewGuid(), "Web 01", "web-01.example.test", 3389, "", "");
        var f = new SyntheticSession(identity);
        var controller = f.Controller;
        var native = f.Native;
        Require(controller.State == RdpSessionState.Connected && native.ConnectCalls == 1 && f.Client.Applied.Count == 0,
            "The scripted session connects once and fits its tab.");
        f.Display.SetSessionArea(new SessionAreaMetrics(1600, 900, new Dpi(96)));
        Require(f.Delay.Pending, "A resize is queued before full screen.");
        Require(f.EnterFullScreen(closing: false) is null, "Full screen is requested for a connected session.");
        Require(f.Control.Journal.SequenceEqual(["text Web 01", "title Web 01", "text Web 01", "title Web 01", "full screen on"]) &&
                f.Control.Requests.SequenceEqual([true]),
            "The bar text and title are set before connecting and again before full screen is requested once.");
        Require(f.FullScreen.IsActive && !f.FullScreen.IsEntered && f.Display.IsSuspended, "Updates are suspended from the request.");
        f.Delay.Elapse(f.Display);
        Require(f.FullScreen.OnEntered(1) && f.FullScreen.IsEntered, "The control's event confirms full screen.");
        f.Display.SetSessionArea(new SessionAreaMetrics(1920, 1080, new Dpi(144)));
        f.Display.OnControlResized();
        f.Delay.Elapse(f.Display);
        f.Display.OnSettleDelayElapsed();
        Require(f.Display.SetScale(RemoteDisplayOptions.Scales[^1]), "A scale chosen while full screen is kept.");
        Require(f.Client.Applied.Count == 0, $"Nothing is sent while full screen, not {f.Client.Applied.Count} updates.");

        Require(f.FullScreen.OnLeft(1, connected: true) && !f.FullScreen.IsActive, "Leaving is accepted.");
        Require(!f.Display.IsSuspended && f.Delay.Pending && f.Client.Applied.Count == 0, "The re-sync waits for the settle delay.");
        f.Delay.Elapse(f.Display);
        Require(f.Client.Applied.Count == 1, $"Exactly one display update on leaving, not {f.Client.Applied.Count}.");
        var applied = f.Client.Applied[0];
        Require(applied.DesktopWidth == 1920 && applied.DesktopHeight == 1080 && applied.DesktopScaleFactor == RemoteDisplayOptions.Scales[^1].Percent,
            "It fits the tab as it is now, with the scale chosen meanwhile.");
        f.Display.OnSettleDelayElapsed();
        f.Delay.Elapse(f.Display);
        Require(f.Client.Applied.Count == 1, "No further update follows.");
        Require(controller.State == RdpSessionState.Connected && native.ConnectCalls == 1 && native.DisconnectCalls == 0 &&
                native.ReplaceCalls == 0, "The session's attempt is unchanged.");
    }

    private static void StaleAndDuplicateEvents()
    {
        var journal = new List<string>();
        var slot = new RdpControlSlot<FakeControlInstance>(generation => new FakeControlInstance(generation, journal), (_, _) => { });
        Require(slot.TryCreate() && slot.Current!.Generation == 1, "Generation 1 is current.");
        var f = Create(slot.IsCurrent);
        Require(f.FullScreen.Enter(1, RdpSessionState.Connected, true, "A") is null, "Full screen is requested.");
        Require(f.FullScreen.OnEntered(1) && !f.FullScreen.OnEntered(1), "A duplicate enter event is ignored.");
        var changes = f.Changes();
        Require(!f.FullScreen.OnLeft(2, connected: true), "Another generation can't end full screen.");
        f.Delay.Elapse(f.Display);
        Require(f.FullScreen.IsActive && f.Display.IsSuspended && f.Client.Applied.Count == 0 && f.Changes() == changes,
            "A stale leave event changes nothing.");
        Require(f.FullScreen.OnLeft(1, connected: true) && !f.FullScreen.OnLeft(1, connected: true), "A duplicate leave event is ignored.");
        f.Delay.Elapse(f.Display);
        f.Display.OnSettleDelayElapsed();
        Require(f.Client.Applied.Count == 1, $"Two leave events give one re-sync, not {f.Client.Applied.Count}.");

        // The control's own Ctrl+Alt+Break can enter too; replacement releases that generation (as ReplaceNativeControl does).
        Require(f.FullScreen.OnEntered(1) && f.Display.IsSuspended, "Full screen entered by the control is followed.");
        Require(f.FullScreen.RequestExit(), "Exit is requested before the generation is released.");
        f.FullScreen.Reset();
        Require(slot.Replace() && slot.Current!.Generation == 2, "Generation 2 replaces generation 1.");
        Require(!f.FullScreen.OnEntered(1) && !f.FullScreen.OnLeft(1, true) && !f.FullScreen.IsActive,
            "Events from the released generation change nothing.");
        Require(f.FullScreen.Enter(1, RdpSessionState.Connected, true, "A") == SessionFullScreen.ControlNotReadyReason,
            "A released generation can't be taken full screen.");
        f.Delay.Elapse(f.Display);
        Require(f.Client.Applied.Count == 1 && f.Control.Requests.SequenceEqual([true, false]), "Replacement sends no display update.");
        Require(f.FullScreen.Enter(2, RdpSessionState.Connected, true, "A") is null, "The fresh generation starts windowed and can enter.");
    }

    private static void DropReplacementAndReconnect()
    {
        var f = Create();
        Require(f.FullScreen.Enter(1, RdpSessionState.Connected, true, "A") is null && f.FullScreen.OnEntered(1), "Full screen.");
        // Restored by the control's auto-reconnect while full screen: still suspended.
        f.Display.OnConnected();
        f.Delay.Elapse(f.Display);
        Require(f.Display.IsSuspended && f.Client.Applied.Count == 0, "Auto-reconnect while full screen sends nothing.");

        // The connection drops: what EmbeddedRdpControl does outside the native callback.
        f.Client.Connected = false;
        Require(f.FullScreen.RequestExit(), "Exit is requested.");
        f.FullScreen.Reset();
        Require(!f.FullScreen.IsActive && !f.Display.IsSuspended && f.Control.Requests.SequenceEqual([true, false]),
            "The session is windowed again.");
        Require(!f.FullScreen.OnLeft(1, connected: false), "The control's late leave event changes nothing.");
        f.Delay.Elapse(f.Display);
        Require(f.Client.Applied.Count == 0, "No display update for an ended session.");

        // The control leaves by itself after the session ended.
        f.Client.Connected = true;
        f.Display.SettingsForConnect();
        f.Display.OnConnected();
        f.Delay.Elapse(f.Display);
        Require(f.FullScreen.Enter(1, RdpSessionState.Connected, true, "A") is null && f.FullScreen.OnEntered(1), "Full screen again.");
        f.Client.Connected = false;
        Require(f.FullScreen.OnLeft(1, connected: false), "Leaving is accepted.");
        f.Delay.Elapse(f.Display);
        Require(f.Client.Applied.Count == 0 && !f.Display.IsSuspended, "Leaving after the session ended sends nothing.");

        // Left while connected, then disconnected before the settle delay: the owed re-sync is dropped and not inherited.
        f.Client.Connected = true;
        f.Display.SettingsForConnect();
        f.Display.OnConnected();
        Require(f.FullScreen.Enter(1, RdpSessionState.Connected, true, "A") is null && f.FullScreen.OnEntered(1), "Full screen again.");
        Require(f.FullScreen.OnLeft(1, connected: true), "Leaving is accepted.");
        f.Client.Connected = false;
        f.Delay.Elapse(f.Display);
        f.Client.Connected = true;
        f.Display.SettingsForConnect();
        f.Display.OnConnected();
        f.Delay.Elapse(f.Display);
        Require(f.Client.Applied.Count == 0, $"A new connection doesn't inherit a re-sync, not {f.Client.Applied.Count} updates.");
    }

    private static void Unavailable()
    {
        RdpSessionState[] notConnected =
        [
            RdpSessionState.Created, RdpSessionState.Connecting, RdpSessionState.Reconnecting, RdpSessionState.AutoReconnecting,
            RdpSessionState.Disconnecting, RdpSessionState.Disconnected, RdpSessionState.Failed
        ];
        foreach (var state in notConnected)
        {
            Require(SessionFullScreen.UnavailableReason(state, false, true, false) == SessionFullScreen.NotConnectedReason,
                $"{state} explains that full screen needs a connected session.");
        }
        Require(SessionFullScreen.UnavailableReason(RdpSessionState.Disposed, false, true, false) == SessionFullScreen.ClosingReason &&
                SessionFullScreen.UnavailableReason(RdpSessionState.Connected, true, true, false) == SessionFullScreen.ClosingReason,
            "A closing tab can't go full screen.");
        Require(SessionFullScreen.UnavailableReason(RdpSessionState.Connected, false, true, true) == SessionFullScreen.AlreadyFullScreenReason &&
                SessionFullScreen.AlreadyFullScreenReason.Contains(SessionFullScreen.ExitKeys), "Already full screen names the exit keys.");
        Require(SessionFullScreen.UnavailableReason(RdpSessionState.Connected, false, false, false) == SessionFullScreen.ControlNotReadyReason,
            "A control without events can't go full screen.");
        Require(SessionFullScreen.UnavailableReason(RdpSessionState.Connected, false, true, false) is null, "A connected session can.");
        Require(SessionFullScreen.Help.Contains(SessionFullScreen.ExitKeys) && SessionFullScreen.Help.Contains("Restore") &&
                SessionFullScreen.Help.Contains("Windows key"), "The help names the exit keys, Restore and the Windows key behaviour.");

        var g = Create();
        Require(g.FullScreen.Enter(1, RdpSessionState.Connecting, true, "A") == SessionFullScreen.NotConnectedReason &&
                g.FullScreen.Enter(1, RdpSessionState.Connected, false, "A") == SessionFullScreen.ControlNotReadyReason &&
                g.FullScreen.Enter(0, RdpSessionState.Connected, true, "A") == SessionFullScreen.ControlNotReadyReason,
            "Nothing is requested while unavailable.");
        Require(g.Control.Requests.Count == 0 && g.Control.BarTexts.Count == 0 && !g.Display.IsSuspended, "The control isn't touched.");

        var f = Create();
        f.Control.RejectBarText = true;
        f.Control.RejectFullScreen = true;
        Require(f.FullScreen.Enter(1, RdpSessionState.Connected, true, "Private Name") == SessionFullScreen.EnterFailedMessage,
            "A refused request is reported with a next step.");
        Require(!f.FullScreen.IsActive && !f.Display.IsSuspended, "The session stays windowed.");
        Require(f.Log.Count == 2 && f.Log.All(line => line.Contains("0x80004001") && !line.Contains("Private")),
            $"Only categories and error codes are logged: {string.Join(" | ", f.Log)}");
        f.Display.SetSessionArea(new SessionAreaMetrics(1280, 720, new Dpi(96)));
        f.Delay.Elapse(f.Display);
        Require(f.Client.Applied.Count == 1, "Windowed display updates continue after a refused request.");
        f.Control.RejectFullScreen = false;
        Require(f.FullScreen.Enter(1, RdpSessionState.Connected, true, "A") is null && f.FullScreen.IsActive,
            "A connection bar that can't take the text doesn't block full screen.");
    }

    private static void WindowedOnly()
    {
        const string label = "Quick Connect";
        var f = Create(temporary: true);
        f.Control.RejectTitle = true;
        var connections = 0;
        void Connect()
        {
            Require(f.Control.WindowedOnly && f.FullScreen.IsWindowedOnly(1), "Native entry still possible before Connect.");
            connections++;
        }
        f.FullScreen.ConnectSafely(1, label, Connect);
        Require(connections == 1 && !f.Control.NativeShortcutEnters && !f.FullScreen.IsWindowedOnly(2),
            "A temporary connection did not take the windowed fallback.");
        f.Control.RejectTitle = false;
        f.Control.WindowedOnly = false;
        f.FullScreen.ConnectSafely(1, label, Connect);
        Require(connections == 2 && f.FullScreen.Enter(1, RdpSessionState.Connected, true, label) ==
            SessionFullScreen.PrivateLabelUnavailableMessage && f.Control.Requests.Count == 0,
            "The reused control lost its windowed restriction.");
        foreach (var reject in new[] { false, true })
        {
            var unavailable = Create(temporary: true);
            unavailable.Control.RejectBarText = true;
            unavailable.Control.RejectRestriction = reject;
            unavailable.Control.IgnoreRestriction = !reject;
            try
            {
                unavailable.FullScreen.ConnectSafely(1, label, () => connections++);
                throw new InvalidOperationException("Unsafe connection allowed.");
            }
            catch (RdpClientException error)
            {
                Require(connections == 2 && !error.Message.Contains(PrivateEndpoint), "A rejected protection reached Connect.");
            }
        }
        var mismatch = Create(temporary: true);
        mismatch.Control.Mismatch = true;
        var safe = false;
        mismatch.FullScreen.ConnectSafely(1, label, () => safe = mismatch.Control.WindowedOnly);
        Require(safe && mismatch.Control.Journal.SequenceEqual(["text Quick Connect", "title Quick Connect", "restrict"]),
            "A write without matching readback must fall back before connecting.");
        foreach (var error in new Exception[] { new InvalidCastException(), new Microsoft.CSharp.RuntimeBinder.RuntimeBinderException() })
        {
            try
            {
                EmbeddedRdpControl.InvokeFullScreen(() => throw error, "Unconfirmed mode.");
                throw new InvalidOperationException("Missing translation.");
            }
            catch (RdpClientException translated)
            {
                Require(translated.InnerException == error, "The COM adapter did not retain the original error.");
            }
        }
        var normal = Create(temporary: true);
        normal.FullScreen.ConnectSafely(1, label, () => connections++);
        Require(connections == 3 && normal.Control.NativeShortcutEnters && !normal.FullScreen.IsWindowedOnly(1) &&
            normal.Control.Shown().All(x => x == label), "An already protected control should keep native full screen.");
    }

    private static void PrivateLabel()
    {
        const string label = "Quick Connect";
        static bool Private(FakeFullScreenControl control) =>
            control.Shown().All(text => !text.Contains(PrivateEndpoint, StringComparison.Ordinal));

        // The fake shows the computer's address on its bar and title until RDCM sets them, as the control does.
        var a = Create(temporary: true);
        Require(!Private(a.Control), "The fake's defaults name the address, like the control's.");
        Require(a.FullScreen.PrepareBeforeConnect(1, label) && a.FullScreen.IsProtected(1) &&
                a.Control.Journal.SequenceEqual(["text Quick Connect", "title Quick Connect"]) && Private(a.Control),
            "Before connecting (so before any Ctrl+Alt+Break), the bar and title show the private label.");
        Require(a.FullScreen.OnEntered(1) && !a.FullScreen.ExitRequired && a.FullScreen.ExitReason is null && Private(a.Control),
            "A native entry is already protected and stays full screen.");

        // Rejected labels now lock the session to the tab. Never trade the Restore button for a hidden bar.
        var b = Create(temporary: true);
        b.Control.RejectBarText = true;
        var connected = false;
        b.FullScreen.ConnectSafely(1, label, () => connected = b.Control.WindowedOnly);
        Require(connected && !b.Control.NativeShortcutEnters &&
                b.Control.Journal.SequenceEqual(["text rejected", "title Quick Connect", "restrict"]) &&
                b.FullScreen.Enter(1, RdpSessionState.Connected, true, label) == SessionFullScreen.PrivateLabelUnavailableMessage &&
                b.Control.Requests.Count == 0, "Windowed session allowed unsafe entry.");

        // Exercise the last-resort watchdog independently of the pre-connect gate.
        var c = Create(temporary: true);
        c.Control.RejectBarText = true;
        Require(!c.FullScreen.PrepareBeforeConnect(1, label) && !c.FullScreen.IsProtected(1), "Neither protection is available.");
        Require(c.FullScreen.Enter(1, RdpSessionState.Connected, true, label) == SessionFullScreen.PrivateLabelUnavailableMessage &&
                c.Control.Requests.Count == 0 && !c.FullScreen.IsActive && !c.Display.IsSuspended,
            "RDPlex never requests full screen while the address could show; windowed updates continue.");

        // Unexpected event despite the entry guard: flagged in the callback, left outside it until the control leaves.
        Require(c.FullScreen.OnEntered(1) && c.FullScreen.ExitRequired && c.FullScreen.ExitReason == SessionFullScreen.PrivateLabelExitMessage &&
                c.Control.Requests.Count == 0, "An unprotected native entry is flagged; nothing is asked inside the callback.");
        c.Control.RejectFullScreen = true;
        Require(!c.FullScreen.RequestPrivateExit() && !c.FullScreen.RequestPrivateExit() && c.FullScreen.ExitRequired &&
                c.FullScreen.IsEntered && c.Display.IsSuspended, "An unsuccessful exit keeps the flag, so the next poll asks again.");
        Require(c.Log.Count(line => line.StartsWith("leaving full screen failed", StringComparison.Ordinal)) == 1,
            "A repeated failure is logged once.");
        c.Control.Reported = null;
        c.FullScreen.Reconcile(1, connected: true);
        Require(c.FullScreen.ExitRequired && c.FullScreen.IsEntered, "An unreadable property doesn't clear the flag.");
        c.Control.RejectFullScreen = false;
        Require(c.FullScreen.RequestPrivateExit() && c.FullScreen.ExitRequired && c.FullScreen.RequestPrivateExit() &&
                c.Control.Requests.SequenceEqual([false, false]), "An accepted request is repeated until the control has left.");
        Require(c.FullScreen.OnLeft(1, connected: true) && !c.FullScreen.ExitRequired && !c.FullScreen.RequestPrivateExit(),
            "Leaving clears the flag; nothing more is asked.");
        c.Delay.Elapse(c.Display);
        Require(c.Client.Applied.Count == 1 && c.FullScreen.ExitReason == SessionFullScreen.PrivateLabelExitMessage,
            "The tab fits again after one update, and the reason stays for the status bar.");

        // The full-screen window title can't be set: it would name the address, so that is unprotected too.
        var d = Create(temporary: true);
        d.Control.RejectTitle = true;
        Require(!d.FullScreen.PrepareBeforeConnect(1, label) &&
                d.FullScreen.Enter(1, RdpSessionState.Connected, true, label) == SessionFullScreen.PrivateLabelUnavailableMessage &&
                d.Control.Requests.Count == 0, "A rejected title is refused like a rejected bar.");

        // A later connection doesn't inherit protection; established again at entry, it precedes the request.
        var e = Create(temporary: true);
        Require(e.FullScreen.PrepareBeforeConnect(1, label), "Protected for the first connection.");
        e.Control.RejectBarText = true;
        Require(!e.FullScreen.PrepareBeforeConnect(1, label) && !e.FullScreen.IsProtected(1), "A later connection starts unprotected.");
        e.Control.RejectBarText = false;
        Require(e.FullScreen.Enter(1, RdpSessionState.Connected, true, label) is null &&
                e.Control.Journal.TakeLast(3).SequenceEqual(["text Quick Connect", "title Quick Connect", "full screen on"]),
            "Protection established at entry precedes the request.");
        Require(!e.FullScreen.IsProtected(2), "Another control generation isn't protected by this one.");

        // A saved profile keeps its bar: no hiding, and the control's default (its own computer name) may show.
        var saved = Create();
        saved.Control.RejectBarText = true;
        saved.Control.RejectTitle = true;
        Require(saved.FullScreen.PrepareBeforeConnect(1, "Web 01") && !saved.Control.Journal.Contains("restrict") &&
                saved.FullScreen.Enter(1, RdpSessionState.Connected, true, "Web 01") is null && saved.FullScreen.OnEntered(1) &&
                !saved.FullScreen.ExitRequired, "A saved profile may use the control's defaults.");

        Require(new[] { a, b, c, d, e, saved }.SelectMany(fixture => fixture.Log).All(line =>
                !line.Contains(PrivateEndpoint, StringComparison.Ordinal) && !line.Contains(label, StringComparison.Ordinal)),
            "No log line names an address or label.");
    }

    private static void Watchdog()
    {
        var f = Create();
        Require(f.FullScreen.Enter(1, RdpSessionState.Connected, true, "A") is null, "Full screen is requested.");
        f.Control.Reported = true;
        f.FullScreen.Reconcile(1, connected: true);
        Require(f.FullScreen.IsEntered, "A lost enter event is recovered from the control's property.");
        f.FullScreen.Reconcile(2, connected: true);
        f.Control.Reported = null;
        f.FullScreen.Reconcile(1, connected: true);
        Require(f.FullScreen.IsEntered, "A stale generation or an unreadable property changes nothing.");
        f.Control.Reported = false;
        f.FullScreen.Reconcile(1, connected: true);
        Require(!f.FullScreen.IsActive && !f.Display.IsSuspended, "A lost leave event is recovered.");
        Require(!f.FullScreen.OnLeft(1, connected: true), "The late leave event is a duplicate.");
        f.Delay.Elapse(f.Display);
        f.Delay.Elapse(f.Display);
        Require(f.Client.Applied.Count == 1, $"One re-sync, not {f.Client.Applied.Count}.");

        Require(f.FullScreen.Enter(1, RdpSessionState.Connected, true, "A") is null, "Full screen is requested again.");
        for (var poll = 1; poll < SessionFullScreen.UnconfirmedPollLimit; poll++)
        {
            f.FullScreen.Reconcile(1, connected: true);
            Require(f.FullScreen.IsActive, $"Still waiting for the control after poll {poll}.");
        }
        f.FullScreen.Reconcile(1, connected: true);
        Require(!f.FullScreen.IsActive && !f.Display.IsSuspended, "An unconfirmed request is given up.");
        f.Delay.Elapse(f.Display);
        Require(f.Client.Applied.Count == 1, "Giving up sends no update when the tab didn't change.");

        // The property can't be read and the enter event never comes: given up within the same bound.
        Require(f.FullScreen.Enter(1, RdpSessionState.Connected, true, "A") is null, "Full screen is requested once more.");
        f.Control.Reported = null;
        for (var poll = 1; poll < SessionFullScreen.UnconfirmedPollLimit; poll++)
        {
            f.FullScreen.Reconcile(1, connected: true);
            Require(f.FullScreen.IsActive, $"Still waiting after unreadable poll {poll}.");
        }
        f.FullScreen.Reconcile(1, connected: true);
        Require(!f.FullScreen.IsActive && !f.Display.IsSuspended, "An unconfirmed request is given up when the property can't be read.");
        f.Display.SetSessionArea(new SessionAreaMetrics(1280, 720, new Dpi(96)));
        f.Delay.Elapse(f.Display);
        Require(f.Client.Applied.Count == 2, $"Resizing resumes after giving up, not {f.Client.Applied.Count} updates.");
        Require(!f.FullScreen.OnLeft(1, connected: true), "A late leave event is ignored.");
        f.Delay.Elapse(f.Display);
        Require(f.Client.Applied.Count == 2, "A late leave event sends nothing.");

        // A late enter event means the control really is full screen; failed reads then never clear it.
        Require(f.FullScreen.OnEntered(1) && f.Display.IsSuspended, "A late enter event is followed.");
        for (var poll = 0; poll < SessionFullScreen.UnconfirmedPollLimit * 3; poll++)
        {
            f.FullScreen.Reconcile(1, connected: true);
        }
        Require(f.FullScreen.IsEntered && f.Display.IsSuspended, "Confirmed full screen survives transient read failures.");
        f.Control.Reported = false;
        f.FullScreen.Reconcile(1, connected: true);
        f.Delay.Elapse(f.Display);
        Require(!f.FullScreen.IsActive && f.Client.Applied.Count == 3, "A definite answer ends it with one re-sync.");
    }

    private static void ConnectionBarText()
    {
        static SessionIdentity Saved(string name) =>
            new(Guid.NewGuid(), Guid.NewGuid(), name, "db-07.corp.example.test", 3389, "operator", "");
        Require(SessionFullScreen.ConnectionBarText(Saved("Web 01")) == "Web 01", "The profile name is shown.");
        Require(SessionFullScreen.ConnectionBarText(Saved("Web\r\n\t01\u0007")) == "Web 01", "Control characters are removed.");
        Require(SessionFullScreen.ConnectionBarText(Saved(" \u0001 ")) == "Remote Desktop", "An empty name falls back to a neutral label.");
        var longName = SessionFullScreen.ConnectionBarText(Saved(new string('a', 200)));
        Require(longName.Length <= 80 && longName.EndsWith('…'), "A long name is shortened.");
        var surrogate = SessionFullScreen.ConnectionBarText(Saved(new string('a', 78) + "\U0001F600\U0001F600"));
        Require(!char.IsHighSurrogate(surrogate[^2]), "A character is never split.");
        var quick = new SessionIdentity(Guid.NewGuid(), null, "Quick Connect · 10.20.30.40:3390", "10.20.30.40", 3390, "", "");
        var text = SessionFullScreen.ConnectionBarText(quick);
        Require(text == "Quick Connect" && !text.Contains("10.20"), "A Quick Connect address isn't shown.");
    }

    private static void NativeContract()
    {
        static int DispId(string name) => typeof(IMsTscAxEvents).GetMethod(name)!.GetCustomAttribute<DispIdAttribute>()!.Value;
        Require(DispId(nameof(IMsTscAxEvents.OnEnterFullScreenMode)) == 5 && DispId(nameof(IMsTscAxEvents.OnLeaveFullScreenMode)) == 6,
            "OnEnterFullScreenMode and OnLeaveFullScreenMode use DISPIDs 5 and 6.");
        var events = new List<bool>();
        var sink = new RdpClientEventSink(_ => throw new InvalidOperationException("Not dispatched to the controller."), _ => true, null,
            events.Add);
        sink.OnRequestGoFullScreen();
        Require(events.Count == 0 && DispId(nameof(IMsTscAxEvents.OnRequestGoFullScreen)) == 8, "A request must not trigger entry.");
        sink.OnEnterFullScreenMode();
        sink.OnLeaveFullScreenMode();
        Require(events.SequenceEqual([true, false]), "The sink forwards both events, without the connection lifecycle.");
        var silent = new RdpClientEventSink(_ => { }, _ => true);
        silent.OnEnterFullScreenMode();
        silent.OnLeaveFullScreenMode();

        var nonScriptable = typeof(IMsRdpClientNonScriptable3);
        Require(nonScriptable.GUID == new Guid("B3378D90-0728-45C7-8ED7-B6159FB92219") &&
                nonScriptable.GetCustomAttribute<InterfaceTypeAttribute>()!.Value == ComInterfaceType.InterfaceIsIUnknown,
            "IMsRdpClientNonScriptable3 is the IUnknown interface from the type library.");
        // Declaration order is vtable order: IUnknown's 3 slots, then 32 placeholders (slots 3 to 34), then the setter at 35.
        var methods = nonScriptable.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .OrderBy(method => method.MetadataToken).ToArray();
        var expected = Enumerable.Range(3, 32).Select(slot => $"Slot{slot:D2}")
            .Append(nameof(IMsRdpClientNonScriptable3.SetConnectionBarText))
            .Append(nameof(IMsRdpClientNonScriptable3.GetConnectionBarText)).ToArray();
        Require(methods.Select(method => method.Name).SequenceEqual(expected),
            $"Slot03 to Slot34 precede put_ConnectionBarText: {string.Join(", ", methods.Select(method => method.Name))}");
        Require(methods.Take(32).All(method => method.ReturnType == typeof(void) && method.GetParameters().Length == 0),
            "Each placeholder takes exactly one vtable slot.");
        var put = methods[^2];
        Require(3 + Array.IndexOf(methods, put) == 35, "put_ConnectionBarText is vtable slot 35.");
        var parameter = put.GetParameters().Single();
        Require(parameter.ParameterType == typeof(string) &&
                parameter.GetCustomAttribute<MarshalAsAttribute>()!.Value == UnmanagedType.BStr, "The text is passed as a BSTR.");
    }

    // B3: the slots come from the installed control's own type library (FUNCDESC.oVft), not from counting the IDL.
    private static void MultimonContract()
    {
        var declared = typeof(IMsRdpClientNonScriptable5);
        Require(declared.GetCustomAttribute<InterfaceTypeAttribute>()!.Value == ComInterfaceType.InterfaceIsIUnknown,
            "IMsRdpClientNonScriptable5 is declared vtable only.");
        var methods = declared.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .OrderBy(method => method.MetadataToken).ToArray();
        Require(methods.Where(method => method.Name.StartsWith("Slot", StringComparison.Ordinal)).All(method => method.ReturnType == typeof(void) && method.GetParameters().Length == 0),
            "Each placeholder takes exactly one vtable slot.");
        var slots = TypeLibraryMembers(declared.GUID).ToDictionary(member => (member.Name, member.Kind), member => member.Slot);
        var put = slots.GetValueOrDefault(("UseMultimon", System.Runtime.InteropServices.ComTypes.INVOKEKIND.INVOKE_PROPERTYPUT), -1);
        var get = slots.GetValueOrDefault(("UseMultimon", System.Runtime.InteropServices.ComTypes.INVOKEKIND.INVOKE_PROPERTYGET), -1);
        Require(put == 3 + Array.IndexOf(methods, declared.GetMethod(nameof(IMsRdpClientNonScriptable5.SetUseMultimon))) &&
                get == 3 + Array.IndexOf(methods, declared.GetMethod(nameof(IMsRdpClientNonScriptable5.GetUseMultimon))),
            $"put_UseMultimon and get_UseMultimon are slots {put} and {get} in the type library, and declared there.");
        Require(declared.GetMethod(nameof(IMsRdpClientNonScriptable5.SetUseMultimon))!.GetParameters().Single()
                    .GetCustomAttribute<MarshalAsAttribute>()!.Value == UnmanagedType.VariantBool,
            "The value is passed as a VARIANT_BOOL.");
        int Slot(string name, System.Runtime.InteropServices.ComTypes.INVOKEKIND kind) => slots.GetValueOrDefault((name, kind), -1);
        int Declared(string name) => 3 + Array.IndexOf(methods, declared.GetMethod(name));
        var countSlot = Slot("RemoteMonitorCount", System.Runtime.InteropServices.ComTypes.INVOKEKIND.INVOKE_PROPERTYGET);
        var box = Slot("GetRemoteMonitorsBoundingBox", System.Runtime.InteropServices.ComTypes.INVOKEKIND.INVOKE_FUNC);
        var matches = Slot("RemoteMonitorLayoutMatchesLocal", System.Runtime.InteropServices.ComTypes.INVOKEKIND.INVOKE_PROPERTYGET);
        Require(countSlot == Declared(nameof(IMsRdpClientNonScriptable5.GetRemoteMonitorCount)) &&
                box == Declared(nameof(IMsRdpClientNonScriptable5.GetRemoteMonitorsBoundingBox)) &&
                matches == Declared(nameof(IMsRdpClientNonScriptable5.GetRemoteMonitorLayoutMatchesLocal)),
            $"The remote monitor count, bounding box and layout match are slots {countSlot}, {box} and {matches} in the type library, and declared there.");
        Require(declared.GetMethod(nameof(IMsRdpClientNonScriptable5.GetRemoteMonitorsBoundingBox))!.GetParameters()
                    .All(parameter => parameter.IsOut && parameter.ParameterType == typeof(int).MakeByRefType()) &&
                declared.GetMethod(nameof(IMsRdpClientNonScriptable5.GetRemoteMonitorLayoutMatchesLocal))!.GetParameters().Single()
                    .GetCustomAttribute<MarshalAsAttribute>()!.Value == UnmanagedType.VariantBool,
            "The bounding box is four LONGs and the layout match a VARIANT_BOOL, each passed out.");
    }

    /// <summary>The members of an interface or dispinterface in the installed control's own type library (mstscax.dll).</summary>
    internal static List<(string Name, System.Runtime.InteropServices.ComTypes.INVOKEKIND Kind, int Slot, int MemberId)> TypeLibraryMembers(Guid interfaceId)
    {
        var library = LoadTypeLibEx(Path.Combine(Environment.SystemDirectory, "mstscax.dll"), 2);
        library.GetTypeInfoOfGuid(ref interfaceId, out var info);
        var members = new List<(string, System.Runtime.InteropServices.ComTypes.INVOKEKIND, int, int)>();
        info.GetTypeAttr(out var attributes);
        try
        {
            var count = Marshal.PtrToStructure<System.Runtime.InteropServices.ComTypes.TYPEATTR>(attributes).cFuncs;
            for (var index = 0; index < count; index++)
            {
                info.GetFuncDesc(index, out var pointer);
                try
                {
                    var function = Marshal.PtrToStructure<System.Runtime.InteropServices.ComTypes.FUNCDESC>(pointer);
                    var names = new string[1];
                    info.GetNames(function.memid, names, 1, out _);
                    members.Add((names[0], function.invkind, function.oVft / IntPtr.Size, function.memid));
                }
                finally { info.ReleaseFuncDesc(pointer); }
            }
        }
        finally { info.ReleaseTypeAttr(attributes); }
        return members;
    }

    [DllImport("oleaut32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    internal static extern System.Runtime.InteropServices.ComTypes.ITypeLib LoadTypeLibEx(string file, int registration);

    /// <summary>The toolbar button without a session (MainWindow wires its tab-specific name and state).</summary>
    public static void Desktop()
    {
        var view = new SessionView { Width = 1000, Height = 400 };
        var window = new Window { Content = view, SizeToContent = SizeToContent.WidthAndHeight, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            var button = (Button)view.FindName("FullScreenButton");
            var more = (Button)view.FindName("MoreButton");
            foreach (var width in new[] { 1000d, 540d })
            {
                view.Width = width;
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);
                var name = new ButtonAutomationPeer(button).GetName();
                Require(name == "Full screen", $"The button is named 'Full screen' at {width} DIP, not '{name}'.");
                Require(button.IsVisible && button.TranslatePoint(new System.Windows.Point(button.ActualWidth, 0), view).X <= width, $"The button is shown at {width} DIP.");
            }
            // A session's window snapped to a third of a small screen: "…" has the command, so the button gives way.
            view.Width = 460;
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);
            Require(!button.IsVisible && more.IsVisible && more.TranslatePoint(new System.Windows.Point(more.ActualWidth, 0), view).X <= 460,
                "At 460 DIP the session's other commands stay in view and the button gives way to them.");
            Require(!button.IsEnabled && ToolTipService.GetShowOnDisabled(button), "Disabled until connected, with its tooltip still shown.");
            Require(Equals(button.ToolTip, SessionFullScreen.NotConnectedReason) &&
                    AutomationProperties.GetHelpText(button) == SessionFullScreen.NotConnectedReason, "The reason is in the tooltip and help text.");
            Require(button.Focusable && button.IsTabStop, "The button is reachable with the keyboard once enabled.");
            var place = (UIElement)button.Parent;
            var actions = (Panel)System.Windows.Media.VisualTreeHelper.GetParent(place);
            Require(actions.Children.IndexOf(place) < actions.Children.IndexOf(more),
                "Full screen comes before the session's other commands.");
        }
        finally
        {
            window.Close();
        }
    }

    private const string PrivateEndpoint = "fullscreen-private-endpoint.example.invalid";
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>
    /// Toolbar, tab menu and Go to… states with synthetic tabs in a real MainWindow (the SessionPaletteChecks pattern):
    /// no Remote Desktop control exists, nothing connects, and the stores live in a temporary folder.
    /// </summary>
    public static void CommandAndMenu()
    {
        var directory = Directory.CreateTempSubdirectory("rdcm-fullscreen-");
        var store = new ProfileStore(Path.Combine(directory.FullName, "connections.json"));
        var preferences = new AppSettingsStore(Path.Combine(directory.FullName, "settings.json"));
        preferences.Save(new() { Appearance = "Light" });
        var owner = new MainWindow(store, preferences) { ShowInTaskbar = false };
        var tabs = (TabControl)owner.FindName("WorkspaceTabs");
        try
        {
            owner.Show();
            var saved = AddTab(owner, tabs, "Web 01", RdpSessionState.Connecting, privateNumber: 0);
            var temporary = AddTab(owner, tabs, "Quick Connect · " + PrivateEndpoint, RdpSessionState.Connected, privateNumber: 1);
            var registry = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(owner)!;
            var command = registry.Get("session.fullscreen");
            Require(command.Title == "Full screen current session" && command.Icon == "" && command.ShowInPalette &&
                    command.Category == registry.Get("session.reconnect").Category, "Go to… lists Full screen with the session commands.");
            var status = (TextBlock)owner.FindName("StatusText");

            foreach (var (tab, closing, reason) in new[]
            {
                (saved, false, SessionFullScreen.NotConnectedReason),
                (temporary, false, SessionFullScreen.ControlNotReadyReason),
                (temporary, true, SessionFullScreen.ClosingReason)
            })
            {
                tab.PendingClose = closing;
                tabs.SelectedItem = tab.Container;
                Idle(owner);
                Require(!command.CanExecute() && command.UnavailableReason?.Invoke() == reason, $"The command is unavailable: {reason}");
                var entry = ((IReadOnlyList<PaletteItem>)Invoke(owner, "BuildPaletteItems")!).Single(item => item.Title == command.Title);
                Require(entry.Subtitle == reason && !entry.IsSuggested && entry.AutomationName.Contains(reason, StringComparison.Ordinal),
                    $"Go to… lists the reason: {reason}");
                status.Text = "";
                entry.Execute();
                Require(status.Text == reason && ReferenceEquals(tabs.SelectedItem, tab.Container), "Choosing it explains and changes nothing.");

                var menu = (ContextMenu)Invoke(owner, "CreateSessionContextMenu", tab)!;
                menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
                var items = menu.Items.OfType<MenuItem>().ToArray();
                var item = items.Single(menuItem => Equals(menuItem.Header, "Full screen"));
                Require(Array.IndexOf(items, item) == 1 && !item.IsEnabled && ToolTipService.GetShowOnDisabled(item) &&
                        Equals(item.ToolTip, reason) && AutomationProperties.GetHelpText(item) == reason,
                    $"The tab menu item follows Focus remote desktop and is disabled with the reason: {reason}");

                var view = new SessionView();
                var button = (Button)view.FindName("FullScreenButton");
                tab.FullScreenButton = button;
                typeof(MainWindow).GetMethod("UpdateSessionControls", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [tab]);
                Require(!button.IsEnabled && Equals(button.ToolTip, reason) && AutomationProperties.GetHelpText(button) == reason,
                    $"The toolbar button is disabled with the reason: {reason}");

                Invoke(owner, "EnterFullScreen", tab);
                Require(status.Text.EndsWith(reason, StringComparison.Ordinal) && !status.Text.Contains(PrivateEndpoint, StringComparison.Ordinal),
                    "The toolbar and menu action explain without an address.");
            }

            var privateItem = ((ContextMenu)Invoke(owner, "CreateSessionContextMenu", temporary)!).Items.OfType<MenuItem>()
                .Single(menuItem => Equals(menuItem.Header, "Full screen"));
            Require(AutomationProperties.GetName(privateItem) == "Show Private Quick Connect 1 session full screen" &&
                    status.Text.StartsWith("Private Quick Connect 1: ", StringComparison.Ordinal),
                "A temporary tab is named by its private label, never its address.");

            // Ready sessions through the tab seam: enabled states, private names, the intended tab, no other attempt.
            var readySaved = AddTab(owner, tabs, "Web 02", RdpSessionState.Connected, privateNumber: 0, ready: true);
            var readyTemporary = AddTab(owner, tabs, "Quick Connect · " + PrivateEndpoint, RdpSessionState.Connected, privateNumber: 2, ready: true);
            var savedSession = (SyntheticSession)readySaved.FullScreenTarget!;
            var temporarySession = (SyntheticSession)readyTemporary.FullScreenTarget!;
            tabs.SelectedItem = readySaved.Container;
            Idle(owner);

            var readyMenu = (ContextMenu)Invoke(owner, "CreateSessionContextMenu", readyTemporary)!;
            readyMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, readyMenu));
            var readyItem = readyMenu.Items.OfType<MenuItem>().Single(menuItem => Equals(menuItem.Header, "Full screen"));
            Require(readyItem.IsEnabled && Equals(readyItem.ToolTip, SessionFullScreen.Help) &&
                    AutomationProperties.GetHelpText(readyItem) == SessionFullScreen.Help &&
                    AutomationProperties.GetName(readyItem) == "Show Private Quick Connect 2 session full screen",
                "The tab menu item is enabled with the help, named privately.");
            readyItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, readyItem));
            Idle(owner);
            Require(ReferenceEquals(tabs.SelectedItem, readyTemporary.Container) && temporarySession.Control.Requests.SequenceEqual([true]) &&
                    temporarySession.Control.BarTexts.SequenceEqual(["Quick Connect", "Quick Connect"]) &&
                    temporarySession.Control.Shown().All(text => !text.Contains(PrivateEndpoint, StringComparison.Ordinal)) &&
                    savedSession.Control.Requests.Count == 0,
                "The menu selects its own tab, and only that session goes full screen with its private label.");
            Require(temporarySession.FullScreen.OnEntered(1) && temporarySession.FullScreen.OnLeft(1, connected: true), "It enters and leaves.");
            temporarySession.Delay.Elapse(temporarySession.Display);
            Invoke(owner, "OnFullScreenChanged", readyTemporary);
            Require(status.Text == "Private Quick Connect 2 is back in its tab." && temporarySession.Client.Applied.Count == 1,
                "Back in its tab after one update, announced by its private label.");

            var readyView = new SessionView();
            var readyButton = (Button)readyView.FindName("FullScreenButton");
            Invoke(owner, "WireFullScreenButton", readySaved, readyButton);
            UpdateControls(readySaved);
            Require(readyButton.IsEnabled && Equals(readyButton.ToolTip, SessionFullScreen.Help) &&
                    AutomationProperties.GetName(readyButton) == "Show Web 02 session full screen", "The toolbar button is enabled and named.");
            readyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, readyButton));
            Idle(owner);
            Require(ReferenceEquals(tabs.SelectedItem, readySaved.Container) && savedSession.Control.Requests.SequenceEqual([true]) &&
                    !readyButton.IsEnabled && Equals(readyButton.ToolTip, SessionFullScreen.AlreadyFullScreenReason),
                "The toolbar selects its own tab, requests full screen once, then explains it's already full screen.");
            Require(savedSession.FullScreen.OnLeft(1, connected: true), "It leaves.");
            UpdateControls(readySaved);
            Require(readyButton.IsEnabled, "The button is enabled again after leaving.");

            Require(command.CanExecute() && command.UnavailableReason?.Invoke() is null, "Go to… can run for the ready current tab.");
            var readyEntry = ((IReadOnlyList<PaletteItem>)Invoke(owner, "BuildPaletteItems")!).Single(item => item.Title == command.Title);
            Require(readyEntry.Subtitle is null && readyEntry.IsSuggested && !readyEntry.AutomationName.Contains(PrivateEndpoint, StringComparison.Ordinal),
                "Go to… suggests it without a reason.");
            readyEntry.Execute();
            Idle(owner);
            Require(savedSession.Control.Requests.SequenceEqual([true, true]) && temporarySession.Control.Requests.Count == 1,
                "Go to… goes full screen on the current tab only.");

            var temporaryButton = (Button)new SessionView().FindName("FullScreenButton");
            Invoke(owner, "WireFullScreenButton", readyTemporary, temporaryButton);
            Require(AutomationProperties.GetName(temporaryButton) == "Show Private Quick Connect 2 session full screen",
                "A temporary tab's toolbar button is named by its private label.");
            Require(new[] { savedSession, temporarySession }.All(session => session.Native.ConnectCalls == 1 &&
                    session.Native.DisconnectCalls == 0 && session.Native.ReplaceCalls == 0 && session.Controller.State == RdpSessionState.Connected),
                "No entry point started another connection attempt.");
        }
        finally
        {
            owner.Tabs.Clear();
            tabs.Items.Clear();
            owner.Close();
            directory.Delete(recursive: true);
        }
    }

    private static WorkspaceTab AddTab(MainWindow owner, TabControl tabs, string name, RdpSessionState state, int privateNumber,
        bool ready = false)
    {
        var identity = new SessionIdentity(Guid.NewGuid(), privateNumber == 0 ? Guid.NewGuid() : null, name,
            privateNumber == 0 ? "fullscreen-saved.example.invalid" : PrivateEndpoint, 3389, "", "");
        var tab = new WorkspaceTab(identity, null!)
        {
            Container = new TabItem { Header = name, Content = new Border() },
            Snapshot = new(1, state, RdpEndReason.None, "Synthetic full-screen state", null, identity, null),
            // The ready-control seam: a synthetic connected session instead of a Remote Desktop control.
            FullScreenTarget = ready ? new SyntheticSession(identity) : null
        };
        typeof(WorkspaceTab).GetProperty("PrivateSessionNumber", NonPublicInstance)!.SetValue(tab, privateNumber);
        tab.Container.Tag = tab;
        owner.Tabs.Add(tab);
        tabs.Items.Add(tab.Container);
        Invoke(owner, "UpdateWorkspace");
        return tab;
    }

    private static object? Invoke(object target, string method, params object?[] arguments) =>
        target.GetType().GetMethod(method, NonPublicInstance)!.Invoke(target, arguments);

    private static void Idle(FrameworkElement window) =>
        window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);

    private static void UpdateControls(WorkspaceTab tab) =>
        typeof(MainWindow).GetMethod("UpdateSessionControls", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [tab]);

    private sealed record Fixture(
        SessionFullScreen FullScreen,
        FakeFullScreenControl Control,
        RemoteDisplayCoordinator Display,
        FakeDisplayClient Client,
        FakeSettleDelay Delay,
        List<string> Log,
        Func<int> Changes);

    /// <summary>A connected session fitted to a 1024 × 768 tab, with full screen on control generation 1.</summary>
    private static Fixture Create(Func<int, bool>? isCurrent = null, bool temporary = false)
    {
        var client = new FakeDisplayClient { Connected = true };
        var delay = new FakeSettleDelay();
        var display = new RemoteDisplayCoordinator(client, () => client.Connected, delay.Restart,
            () => new SessionAreaMetrics(1024, 768, new Dpi(96)));
        var control = new FakeFullScreenControl();
        var log = new List<string>();
        var fullScreen = new SessionFullScreen(control, display, isCurrent ?? (generation => generation == 1), log.Add, () => temporary);
        var changes = 0;
        fullScreen.Changed += () => changes++;
        display.SetSessionArea(new SessionAreaMetrics(1024, 768, new Dpi(96)));
        display.SettingsForConnect();
        display.OnConnected();
        delay.Elapse(display);
        Require(client.Applied.Count == 0, "A session that fits its tab needs no display update.");
        return new Fixture(fullScreen, control, display, client, delay, log, () => changes);
    }

    /// <summary>
    /// A connected session made of the real lifecycle parts with scripted natives: controller (attempts), display coordinator
    /// and full screen on control generation 1, protected before connecting. It is the tab's full-screen seam, so an entry
    /// point that started another attempt would show in <see cref="Native"/>.
    /// </summary>
    private sealed class SyntheticSession : IFullScreenTarget
    {
        public readonly FakeRdpClient Native = new();
        public readonly FakeDisplayClient Client = new();
        public readonly FakeSettleDelay Delay = new();
        public readonly FakeFullScreenControl Control = new();
        public readonly RdpConnectionController Controller;
        public readonly RemoteDisplayCoordinator Display;
        public readonly SessionFullScreen FullScreen;

        public SyntheticSession(SessionIdentity identity)
        {
            Controller = new RdpConnectionController(identity, Native) { NativeEventsAvailable = true };
            Display = new RemoteDisplayCoordinator(Client, () => Controller.State == RdpSessionState.Connected, Delay.Restart,
                () => new SessionAreaMetrics(1024, 768, new Dpi(96)));
            FullScreen = new SessionFullScreen(Control, Display, generation => generation == 1, _ => { }, () => identity.IsTransient);
            Display.SetSessionArea(new SessionAreaMetrics(1024, 768, new Dpi(96)));
            Controller.Start();
            // Where NativeClient.Connect does it: before the control connects.
            FullScreen.PrepareBeforeConnect(1, SessionFullScreen.ConnectionBarText(identity));
            Display.SettingsForConnect();
            Controller.OnNativeConnecting();
            Native.State = RdpConnectionController.NativeConnected;
            Controller.OnNativeConnected();
            Display.OnConnected();
            Delay.Elapse(Display);
        }

        public RdpSessionSnapshot Snapshot => Controller.Snapshot;
        public bool IsFullScreen => FullScreen.IsActive;
        public string? FullScreenExitReason => FullScreen.ExitReason;

        public string? FullScreenUnavailableReason(bool closing) =>
            SessionFullScreen.UnavailableReason(Controller.State, closing, controlReady: true, FullScreen.IsActive);

        public string? EnterFullScreen(bool closing) => FullScreenUnavailableReason(closing) ??
            FullScreen.Enter(1, Controller.State, controlReady: true, SessionFullScreen.ConnectionBarText(Controller.Identity));
    }

    /// <summary>
    /// The control's full-screen surface: like the real one, its connection bar and window title show the computer's
    /// address (<see cref="PrivateEndpoint"/>) until they are set. <see cref="Journal"/> records every call in order.
    /// </summary>
    private sealed class FakeFullScreenControl : IFullScreenControl
    {
        public readonly List<bool> Requests = [];
        public readonly List<string> BarTexts = [];
        public readonly List<string> Titles = [];
        public readonly List<string> Journal = [];
        public bool RejectFullScreen { get; set; }
        public bool RejectBarText { get; set; }
        public bool Mismatch { get; set; }
        public bool RejectRestriction { get; set; }
        public bool IgnoreRestriction { get; set; }
        public bool RejectTitle { get; set; }
        public bool WindowedOnly { get; set; }
        public bool NativeShortcutEnters => !WindowedOnly;
        public bool? Reported { get; set; }

        /// <summary>What the control's own full screen would show now: its bar and its window title.</summary>
        public string[] Shown()
        {
            var title = Titles.Count > 0 ? Titles[^1] : PrivateEndpoint;
            return [BarTexts.Count > 0 ? BarTexts[^1] : PrivateEndpoint, title];
        }

        public void SetConnectionBarText(string text)
        {
            Write("text", RejectBarText, text);
            BarTexts.Add(text);
            EmbeddedRdpControl.InvokeFullScreen(() => RdpExtendedSettings.ConfirmBarText(text, Mismatch ? PrivateEndpoint : text),
                "The connection bar text could not be set.");
        }

        public bool RestrictToWindow()
        {
            Write("restrict", RejectRestriction, null);
            return WindowedOnly = !IgnoreRestriction;
        }

        public void SetFullScreenTitle(string title)
        {
            Write("title", RejectTitle, title);
            Titles.Add(title);
        }

        public void SetFullScreen(bool fullScreen)
        {
            Write("full screen", RejectFullScreen, fullScreen ? "on" : "off");
            Requests.Add(fullScreen);
        }

        public bool? ReadFullScreen() => Reported;

        private void Write(string call, bool reject, string? value)
        {
            if (reject)
            {
                Journal.Add($"{call} rejected");
                throw new RdpClientException("Rejected.", new COMException("simulated", NotImplemented));
            }
            Journal.Add(value is null ? call : $"{call} {value}");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
