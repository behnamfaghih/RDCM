using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using RDCM;

/// <summary>B18: how long a session has been connected, in its tab's tooltip and, for the current tab, in the status bar.</summary>
internal static class SessionDurationChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;
    private const BindingFlags NonPublicStatic = BindingFlags.NonPublic | BindingFlags.Static;

    public static void Desktop()
    {
        var format = (Func<TimeSpan, string>)typeof(MainWindow).GetMethod("FormatDuration", NonPublicStatic)!
            .CreateDelegate(typeof(Func<TimeSpan, string>));
        Check(format(TimeSpan.FromSeconds(59)) == "less than a minute" && format(TimeSpan.FromMinutes(1)) == "1 min" &&
              format(TimeSpan.FromSeconds(59 * 60 + 59)) == "59 min" && format(TimeSpan.FromMinutes(60)) == "1 h 00 min" &&
              format(TimeSpan.FromMinutes(65)) == "1 h 05 min" && format(TimeSpan.FromHours(25.5)) == "1 d 1 h",
            "durations read as minutes, hours and minutes, or days and hours");

        // A reserved loopback port: nothing listens, so the tabs never reach a remote computer.
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reserved.LocalEndPoint!).Port;
        var directory = Directory.CreateTempSubdirectory("rdcm-b18-");
        try
        {
            var store = new ProfileStore(Path.Combine(directory.FullName, "connections.json"));
            store.Load();
            store.Save(
            [
                new ConnectionProfile { Name = "Synthetic first", Host = "127.0.0.1", Port = port, Group = "Lab" },
                new ConnectionProfile { Name = "Synthetic second", Host = "127.0.0.1", Port = port, Username = "lab\\synthetic", Group = "Lab" }
            ]);
            var owner = new MainWindow(store, new AppSettingsStore(Path.Combine(directory.FullName, "settings.json")))
            {
                ShowActivated = false, ShowInTaskbar = false
            };
            try
            {
                var clock = new FakeClock { Now = TimeSpan.FromHours(3) };
                owner.RecoveryClock = clock;
                // The real mouse pointer may rest where the window opens; a tab shows no tooltip while its page is pointed at.
                owner.IsHitTestVisible = false;
                owner.Show();
                Idle(owner);
                var summary = Find<TextBlock>(owner, "SessionSummaryText");
                var tabs = Find<TabControl>(owner, "WorkspaceTabs");
                foreach (var profile in owner.Profiles.ToList())
                {
                    typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!.Invoke(owner, [profile]);
                }
                Idle(owner);
                var first = owner.Tabs.Single(tab => tab.Identity.Name == "Synthetic first");
                var second = owner.Tabs.Single(tab => tab.Identity.Name == "Synthetic second");
                tabs.SelectedItem = first.Container;
                Idle(owner);
                var address = $"127.0.0.1:{port}";

                // Numbered above anything the real control sends, so its own updates are ignored from here on.
                var sequence = 1_000_000L;
                Apply(owner, first, RdpSessionState.Connecting, ++sequence);
                Check(ToolTip(first) == $"{address} · Lab" && !summary.Text.Contains("connected for") && !TimerRunning(owner),
                    $"no duration while connecting (tooltip: {ToolTip(first)}; status bar: {summary.Text})");

                clock.Now += TimeSpan.FromSeconds(10);
                Apply(owner, first, RdpSessionState.Connected, ++sequence);
                Check(ToolTip(first) == $"{address} · Lab\nConnected for less than a minute" &&
                      summary.Text.EndsWith(" · current tab connected for less than a minute", StringComparison.Ordinal) && TimerRunning(owner),
                    $"connected: the tooltip and the status bar show the duration (tooltip: {ToolTip(first)}; status bar: {summary.Text})");

                clock.Now += TimeSpan.FromMinutes(65);
                Tick(owner);
                Check(ToolTip(first).EndsWith("\nConnected for 1 h 05 min", StringComparison.Ordinal) &&
                      summary.Text.EndsWith(" · current tab connected for 1 h 05 min", StringComparison.Ordinal),
                    $"the status bar follows the clock (status bar: {summary.Text})");
                var shown = ToolTip(first);
                CloseToolTip(first);
                Check(shown.Contains("Connected for") && first.Container.ToolTip as string == $"{address} · Lab" && HelpText(first) == $"{address} · Lab",
                    $"a closed tooltip leaves no duration behind, and the tab's description never has one (description: {HelpText(first)})");

                // Automatic reconnection keeps the start; it shows no duration while it reconnects.
                Apply(owner, first, RdpSessionState.AutoReconnecting, ++sequence);
                Check(ToolTip(first) == $"{address} · Lab" && !summary.Text.Contains("connected for") && !TimerRunning(owner),
                    $"no duration while reconnecting (status bar: {summary.Text})");
                clock.Now += TimeSpan.FromMinutes(2);
                Apply(owner, first, RdpSessionState.Connected, ++sequence);
                Check(ToolTip(first).EndsWith("\nConnected for 1 h 07 min", StringComparison.Ordinal),
                    $"an automatic reconnection keeps counting from the first connection (tooltip: {ToolTip(first)})");

                // Another tab: the status bar shows only the current tab; the connected tab's tooltip keeps its duration.
                tabs.SelectedItem = second.Container;
                Idle(owner);
                Check(!summary.Text.Contains("connected for") && !TimerRunning(owner) && ToolTip(first).EndsWith("Connected for 1 h 07 min", StringComparison.Ordinal) &&
                      ToolTip(second) == $"{address} · lab\\synthetic · Lab",
                    $"a background tab keeps its duration in its tooltip (status bar: {summary.Text}; second: {ToolTip(second)})");
                tabs.SelectedItem = first.Container;
                Idle(owner);
                Check(summary.Text.EndsWith(" · current tab connected for 1 h 07 min", StringComparison.Ordinal) && TimerRunning(owner),
                    $"selecting the connected tab again shows its duration (status bar: {summary.Text})");

                // A new connection after a disconnection starts again.
                Apply(owner, first, RdpSessionState.Disconnected, ++sequence);
                Check(ToolTip(first) == $"{address} · Lab" && !summary.Text.Contains("connected for") && !TimerRunning(owner),
                    $"a disconnected session shows no duration (tooltip: {ToolTip(first)}; status bar: {summary.Text}; timer: {TimerRunning(owner)})");
                clock.Now += TimeSpan.FromMinutes(5);
                Apply(owner, first, RdpSessionState.Connected, ++sequence);
                Check(ToolTip(first).EndsWith("\nConnected for less than a minute", StringComparison.Ordinal), "reconnecting starts the count again");

                foreach (var tab in owner.Tabs.ToList())
                {
                    typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!.Invoke(owner, [tab, false]);
                }
                Idle(owner);
                Check(summary.Text == "No open sessions" && !TimerRunning(owner), "no timer runs without a connected current tab");
            }
            finally
            {
                owner.Close();
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void Apply(MainWindow owner, WorkspaceTab tab, RdpSessionState state, long sequence)
    {
        typeof(MainWindow).GetMethod("ApplySnapshot", NonPublicInstance)!.Invoke(owner,
            [tab, new RdpSessionSnapshot(sequence, state, RdpEndReason.None, $"Synthetic {state}", null, tab.Identity)]);
        Idle(owner);
    }

    /// <summary>The tooltip the tab shows when it opens now.</summary>
    private static string ToolTip(WorkspaceTab tab)
    {
        var opening = (ToolTipEventArgs)Activator.CreateInstance(typeof(ToolTipEventArgs), NonPublicInstance, null, [true], null)!;
        tab.Container.RaiseEvent(opening);
        return tab.Container.ToolTip as string ?? "";
    }

    private static void CloseToolTip(WorkspaceTab tab) =>
        tab.Container.RaiseEvent((ToolTipEventArgs)Activator.CreateInstance(typeof(ToolTipEventArgs), NonPublicInstance, null, [false], null)!);

    /// <summary>The tab's description for screen readers, as UI Automation reports it.</summary>
    private static string HelpText(WorkspaceTab tab) =>
        UIElementAutomationPeer.CreatePeerForElement(tab.Container)?.GetHelpText() ?? "";

    private static DispatcherTimer? Timer(MainWindow owner) =>
        (DispatcherTimer?)typeof(MainWindow).GetField("_sessionDurationTimer", NonPublicInstance)!.GetValue(owner);

    private static bool TimerRunning(MainWindow owner) => Timer(owner) is { IsEnabled: true } timer && timer.Interval <= TimeSpan.FromSeconds(30);

    private static void Tick(MainWindow owner)
    {
        Check(TimerRunning(owner), "the status bar's duration timer runs");
        // The timer's own tick, as the dispatcher would raise it; stopped first so no queued tick stays behind (the
        // update starts it again).
        var timer = Timer(owner)!;
        timer.Stop();
        var fire = typeof(DispatcherTimer).GetMethod("FireTick", NonPublicInstance)!;
        fire.Invoke(timer, new object?[fire.GetParameters().Length]);
        Idle(owner);
    }

    private static T Find<T>(FrameworkElement scope, string name) where T : class =>
        scope.FindName(name) as T ?? throw new InvalidOperationException($"{name} is missing or isn't a {typeof(T).Name}.");

    private static void Idle(FrameworkElement element) =>
        element.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, element.UpdateLayout);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class FakeClock : IRecoveryClock
    {
        public TimeSpan Now { get; set; }
        public Task Delay(TimeSpan delay, CancellationToken cancellation) => Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
    }
}
