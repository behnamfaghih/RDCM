using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using RDCM;

/// <summary>
/// The network status event of the control's IMsTscAxEvents (DISPID 32 in the installed type library), typed as RDPlex's own
/// sink would take it. Only the probe listens to it.
/// </summary>
[ComImport]
[Guid("336D5562-EFA8-482E-8CB3-C5C0FC7A7DB6")]
[InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
public interface INetworkStatusEvents
{
    [DispId(32)] void OnNetworkStatusChanged(uint qualityLevel, int bandwidth, int rtt);
}

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
public sealed class NetworkStatusSink(Action<uint, int, int> changed) : INetworkStatusEvents
{
    public void OnNetworkStatusChanged(uint qualityLevel, int bandwidth, int rtt) => changed(qualityLevel, bandwidth, rtt);
}

internal static partial class LiveScenarioChecks
{
    // ------------------------------------------------------------------------------------------------------------
    // Phase 11 O4: does the control raise OnNetworkStatusChanged, and with what values? "nq" listens in RDPlex's own tab with
    // the settings RDPlex ships, "nq-bare" in the bare control with each choice of the detection settings, and "nq-bad"
    // (hosted lab only) in RDPlex's tab through LiveSlowLink. A trace: it passes when the session signed in and the time was
    // measured, whether or not an event came. Mouse moves are synthetic. Every event is in nq-events.log.
    // ------------------------------------------------------------------------------------------------------------

    private sealed record NetworkEvent(double Seconds, string Phase, uint Quality, int Bandwidth, int RoundTrip)
    {
        public override string ToString() => string.Create(CultureInfo.InvariantCulture,
            $"{Seconds:0.0} s: quality {Quality}, bandwidth {Bandwidth}, rtt {RoundTrip}");
    }

    private sealed class NetworkLog : IDisposable
    {
        private readonly AxHost.ConnectionPointCookie _cookie;
        private readonly object _control;
        private readonly Action<object, object, object> _raw;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly string _label;
        private readonly string _file;

        public List<NetworkEvent> Events { get; } = [];
        public int RawEntries { get; private set; }
        public string Phase { get; set; } = "before the sign-in";
        public double Seconds => _clock.Elapsed.TotalSeconds;

        public NetworkLog(object control, string folder, string label)
        {
            (_control, _label, _file) = (control, label, Path.Combine(folder, "nq-events.log"));
            // The untyped listener shows the arguments' order as Windows passes them; the typed one is what RDPlex would use.
            _raw = (first, second, third) =>
            {
                RawEntries++;
                Write($"raw {first} / {second} / {third}");
            };
            ComEventsHelper.Combine(control, typeof(INetworkStatusEvents).GUID, 32, _raw);
            _cookie = new AxHost.ConnectionPointCookie(control, new NetworkStatusSink((quality, bandwidth, roundTrip) =>
            {
                var entry = new NetworkEvent(Seconds, Phase, quality, bandwidth, roundTrip);
                Events.Add(entry);
                Write($"typed {entry}");
            }), typeof(INetworkStatusEvents));
        }

        private void Write(string text) => File.AppendAllText(_file, string.Create(CultureInfo.InvariantCulture,
            $"{DateTime.UtcNow:HH:mm:ss.fff}Z {_label} [{Phase}] {text}{Environment.NewLine}"));

        public string Describe(string phase, double from)
        {
            var events = Events.Where(entry => entry.Phase == phase).ToList();
            return events.Count == 0 ? "no event" : $"{events.Count}: " + string.Join("; ", events.Take(14)
                .Select(entry => entry with { Seconds = entry.Seconds - from })) + (events.Count > 14 ? "; …" : "");
        }

        public void Dispose()
        {
            _cookie.Disconnect();
            try { ComEventsHelper.Remove(_control, typeof(INetworkStatusEvents).GUID, 32, _raw); }
            catch (Exception exception) when (exception is COMException or InvalidComObjectException) { }
        }
    }

    private static string DetectionSettings(dynamic client) =>
        $"NetworkConnectionType {ReadSetting(() => (object)client.AdvancedSettings9.NetworkConnectionType)}, " +
        $"BandwidthDetection {ReadSetting(() => (object)client.AdvancedSettings9.BandwidthDetection)}, " +
        $"PerformanceFlags {ReadSetting(() => (object)client.AdvancedSettings9.PerformanceFlags)}";

    /// <summary>Records one phase while the mouse moves slowly inside the session, or not at all.</summary>
    private static void Measure(NetworkLog log, string phase, TimeSpan duration, IntPtr session, bool move, ScenarioResult result, string label = "")
    {
        LiveLabChecks.Enter($"nq: {label}{phase}", duration + TimeSpan.FromSeconds(30));
        log.Phase = phase;
        var from = log.Seconds;
        for (var step = 0; log.Seconds - from < duration.TotalSeconds; step++)
        {
            if (move) SyntheticInput.MoveInside(session, step);
            LiveLabChecks.Pump(TimeSpan.FromMilliseconds(500));
        }
        result.Note($"{label}{phase}", log.Describe(phase, from));
    }

    private static void NetworkStatus(string folder, string host, string user, ScenarioResult result)
    {
        using var lab = Lab.Open(host, user);
        var tab = lab.Connect(result);
        if (tab is null) return;
        using var log = new NetworkLog(Ocx(tab.Session)!, folder, "nq");
        using var observer = new RawObserver(Ocx(tab.Session)!);
        result.Note("settings", DetectionSettings(Ocx(tab.Session)!));
        var login = WaitForLogin(observer, () => lab.LoginCount(tab) > 0);
        result.Note("login", login);
        result.Note("remote window", LabRemoteWindow.Available ? LabRemoteWindow.Start(user) : "not used on a test server");
        ClickSession(lab.Window, tab);
        LabRemoteWindow.Traffic(true);
        try { Measure(log, "with the mouse moving", TimeSpan.FromSeconds(60), tab.Session.Handle, move: true, result); }
        finally { LabRemoteWindow.Traffic(false); }
        Measure(log, "left alone", TimeSpan.FromSeconds(30), tab.Session.Handle, move: false, result);
        Conclude(result, login, tab.Session.Snapshot.State == RdpSessionState.Connected, log);
    }

    private static void Conclude(ScenarioResult result, string login, bool connected, NetworkLog log)
    {
        result.Note("before the sign-in", log.Describe("before the sign-in", 0));
        if (!login.StartsWith("OnLoginComplete") || !connected) result.Fail($"not measured to the end: login {login}, still connected {connected}");
        else result.Pass($"recorded: {log.Events.Count} typed and {log.RawEntries} raw OnNetworkStatusChanged");
    }

    private static void NetworkStatusBareControl(string folder, string host, string user, ScenarioResult result)
    {
        var counts = new List<string>();
        var failed = new List<string>();
        foreach (var (label, detection, type) in new (string, bool?, uint?)[]
                 {
                     ("nothing set", null, null), ("detection on", true, null), ("detection on and type 7 (automatic)", true, 7),
                     ("detection off", false, null), ("detection off and type 6 (LAN)", false, 6)
                 })
        {
            LiveLabChecks.Enter($"nq-bare: {label}, connecting", TimeSpan.FromSeconds(60));
            using var form = new Form { Width = 1024, Height = 720, Text = "Bare control, network status", StartPosition = FormStartPosition.CenterScreen };
            var control = new BareRdpControl { Dock = DockStyle.Fill };
            form.Controls.Add(control);
            form.Show();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
            dynamic client = control.GetOcx()!;
            client.Server = host;
            client.UserName = user;
            client.AdvancedSettings9.EnableCredSspSupport = true;
            client.AdvancedSettings9.AuthenticationLevel = 2;
            var refused = "";
            try
            {
                if (type is { } value) client.AdvancedSettings9.NetworkConnectionType = value;
                if (detection is { } on) client.AdvancedSettings9.BandwidthDetection = on;
            }
            catch (Exception exception) when (exception is COMException or ArgumentException)
            {
                refused = $"; refused 0x{exception.HResult:X8}";
            }
            result.Note($"{label}: settings", DetectionSettings(client) + refused);
            using var log = new NetworkLog(control.GetOcx()!, folder, $"nq-bare {label}");
            using var observer = new RawObserver(control.GetOcx()!);
            client.Connect();
            if (!LiveLabChecks.PumpUntil(() => observer.ConnectedEntries > 0 || observer.DisconnectedEntries > 0, TimeSpan.FromSeconds(60)) ||
                observer.ConnectedEntries == 0)
            {
                result.Note(label, $"didn't connect (disconnect reasons {string.Join("/", observer.DisconnectReasons)})");
                failed.Add(label);
                continue;
            }
            if (!WaitForLogin(observer).StartsWith("OnLoginComplete")) failed.Add(label);
            LabRemoteWindow.Traffic(true);
            try { Measure(log, "connected", TimeSpan.FromSeconds(40), control.Handle, move: true, result, $"{label}: "); }
            finally { LabRemoteWindow.Traffic(false); }
            result.Note($"{label}: before the sign-in", log.Describe("before the sign-in", 0));
            counts.Add($"{label} {log.Events.Count}");
            LiveLabChecks.Enter($"nq-bare: {label}, disconnecting", TimeSpan.FromSeconds(60));
            client.Disconnect();
            LiveLabChecks.PumpUntil(() => observer.DisconnectedEntries > 0, TimeSpan.FromSeconds(30));
            form.Close();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
        }
        if (failed.Count == 0) result.Pass($"recorded: events {string.Join(", ", counts)}");
        else result.Fail($"didn't connect or sign in: {string.Join(", ", failed)}; events {string.Join(", ", counts)}");
    }

    private static void NetworkStatusOnABadLink(string folder, string host, string user, ScenarioResult result)
    {
        if (!LabRemoteWindow.Available)
        {
            result.Fail("hosted lab only: the slowed link stands in front of the runner's own listener");
            return;
        }
        using var link = new LiveSlowLink(host, 3389);
        using var lab = Lab.Open(host, user, port: link.Port);
        var tab = lab.Connect(result);
        if (tab is null) return;
        using var log = new NetworkLog(Ocx(tab.Session)!, folder, "nq-bad");
        using var observer = new RawObserver(Ocx(tab.Session)!);
        result.Note("settings", DetectionSettings(Ocx(tab.Session)!));
        var login = WaitForLogin(observer, () => lab.LoginCount(tab) > 0);
        result.Note("login", login);
        result.Note("remote window", LabRemoteWindow.Start(user));
        ClickSession(lab.Window, tab);
        LabRemoteWindow.Traffic(true);
        try
        {
            foreach (var (phase, seconds, delay, rate, held) in new[]
                     {
                         ("1 ordinary", 40, 0, 0, false), ("2 round trip +300 ms", 50, 150, 0, false), ("3 ordinary again", 40, 0, 0, false),
                         ("4 limited to 400 kbit/s", 50, 0, 400, false), ("5 ordinary again", 40, 0, 0, false),
                         ("6 held for 10 s", 10, 0, 0, true), ("7 ordinary again", 40, 0, 0, false),
                         ("8 round trip +800 ms at 200 kbit/s", 50, 400, 200, false), ("9 ordinary again", 40, 0, 0, false)
                     })
            {
                var bytes = link.BytesToClient;
                link.Set(delay, rate, held);
                Measure(log, phase, TimeSpan.FromSeconds(seconds), tab.Session.Handle, move: true, result);
                result.Note($"{phase}: carried", string.Create(CultureInfo.InvariantCulture,
                    $"{(link.BytesToClient - bytes) * 8 / 1000 / seconds} kbit/s to RDPlex; session {tab.Session.Snapshot.State}"));
            }
            // Without a picture that changes there is little to measure: does a slow link still show?
            LabRemoteWindow.Traffic(false);
            Measure(log, "10 ordinary, still picture", TimeSpan.FromSeconds(30), tab.Session.Handle, move: true, result);
            link.Set(150, 0, false);
            Measure(log, "11 round trip +300 ms, still picture", TimeSpan.FromSeconds(50), tab.Session.Handle, move: true, result);
        }
        finally
        {
            link.Set(0, 0, false);
            LabRemoteWindow.Traffic(false);
        }
        result.Note("relayed connections", link.Connections);
        result.Note("other events", string.Join(", ", observer.Events));
        Conclude(result, login, tab.Session.Snapshot.State == RdpSessionState.Connected, log);
    }
}
