using System.Net;
using System.Net.Sockets;

namespace RDCM;

/// <summary>What a user-requested check learned about the computer name (B6).</summary>
public enum NameCheck
{
    Missing,
    Literal,
    Resolved,
    NotFound,
    TimedOut,
    Failed
}

/// <summary>What a user-requested check learned about the Remote Desktop port (B6).</summary>
public enum PortCheck
{
    NotChecked,
    Open,
    Refused,
    TimedOut,
    Unreachable,
    Failed
}

/// <summary>The result of one check. It holds no host name, address or exception text.</summary>
public sealed record ReachabilityResult(NameCheck Name, PortCheck Port)
{
    public bool PortOpen => Port == PortCheck.Open;
}

/// <summary>Resolves a name and opens, then closes, a TCP connection to one port.</summary>
public interface IReachabilityProbe
{
    /// <summary>
    /// Returns a result within <paramref name="timeout"/>. Throws <see cref="OperationCanceledException"/> only when
    /// <paramref name="cancellation"/> is cancelled.
    /// </summary>
    Task<ReachabilityResult> CheckAsync(string host, int port, TimeSpan timeout, CancellationToken cancellation);
}

/// <summary>Monotonic time and delays for <see cref="AvailabilityWait"/>. Checks use a controlled clock.</summary>
public interface IRecoveryClock
{
    TimeSpan Now { get; }
    Task Delay(TimeSpan delay, CancellationToken cancellation);
}

/// <summary>Reconnects a tab through its existing reconnect path. The session implements it; checks use a scripted one.</summary>
public interface ISessionReconnectTarget
{
    void ReconnectWithIdentity(SessionIdentity? identity);
}

public sealed class SystemRecoveryClock : IRecoveryClock
{
    public static readonly SystemRecoveryClock Instance = new();

    public TimeSpan Now => TimeSpan.FromMilliseconds(Environment.TickCount64);

    public Task Delay(TimeSpan delay, CancellationToken cancellation) => Task.Delay(delay, cancellation);
}

/// <summary>
/// The in-box check: <see cref="Dns"/> then a TCP connect that sends nothing. Both steps share one deadline, and
/// <see cref="Task.WaitAsync(CancellationToken)"/> keeps it even if an operation can't be cancelled.
/// </summary>
public sealed class SystemReachabilityProbe(
    Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null,
    Func<IPAddress[], int, CancellationToken, Task>? connect = null) : IReachabilityProbe
{
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve =
        resolve ?? ((host, cancellation) => Dns.GetHostAddressesAsync(host, cancellation));
    private readonly Func<IPAddress[], int, CancellationToken, Task> _connect = connect ?? ConnectAsync;

    public async Task<ReachabilityResult> CheckAsync(string host, int port, TimeSpan timeout, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var name = ConnectionRecovery.NormalizeHost(host);
        if (name.Length == 0)
        {
            return new(NameCheck.Missing, PortCheck.NotChecked);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(timeout);
        IPAddress[] addresses;
        var nameResult = NameCheck.Literal;
        if (IPAddress.TryParse(name, out var literal))
        {
            addresses = [literal];
        }
        else
        {
            try
            {
                addresses = await _resolve(name, limit.Token).WaitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                return new(NameCheck.TimedOut, PortCheck.NotChecked);
            }
            catch (SocketException exception)
            {
                return new(ClassifyName(exception.SocketErrorCode), PortCheck.NotChecked);
            }
            catch (ArgumentException)
            {
                return new(NameCheck.NotFound, PortCheck.NotChecked);
            }
            if (addresses.Length == 0)
            {
                return new(NameCheck.NotFound, PortCheck.NotChecked);
            }
            nameResult = NameCheck.Resolved;
        }

        if (port is < 1 or > IPEndPoint.MaxPort)
        {
            return new(nameResult, PortCheck.Failed);
        }
        try
        {
            await _connect(addresses, port, limit.Token).WaitAsync(limit.Token).ConfigureAwait(false);
            return new(nameResult, PortCheck.Open);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return new(nameResult, PortCheck.TimedOut);
        }
        catch (SocketException exception)
        {
            return new(nameResult, ClassifyPort(exception.SocketErrorCode));
        }
        catch (ArgumentException)
        {
            return new(nameResult, PortCheck.Failed);
        }
    }

    internal static NameCheck ClassifyName(SocketError error) => error switch
    {
        SocketError.HostNotFound or SocketError.NoData or SocketError.NoRecovery => NameCheck.NotFound,
        SocketError.TryAgain or SocketError.TimedOut => NameCheck.TimedOut,
        _ => NameCheck.Failed
    };

    internal static PortCheck ClassifyPort(SocketError error) => error switch
    {
        SocketError.ConnectionRefused => PortCheck.Refused,
        SocketError.TimedOut => PortCheck.TimedOut,
        SocketError.HostUnreachable or SocketError.NetworkUnreachable or SocketError.HostDown or SocketError.NetworkDown => PortCheck.Unreachable,
        _ => PortCheck.Failed
    };

    private static async Task ConnectAsync(IPAddress[] addresses, int port, CancellationToken cancellation)
    {
        // Dual mode where IPv6 is available, so IPv4 and IPv6 addresses both work.
        using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        await socket.ConnectAsync(addresses, port, cancellation).ConfigureAwait(false);
    }
}

public enum WaitOutcome
{
    Available,
    Cancelled,
    GaveUp,
    Failed
}

/// <summary>
/// Reconnect when available (B5): checks one endpoint, waits <see cref="Interval"/> after each closed answer so probes are
/// never closer than that and never overlap, and finishes once: on the first open port, on Cancel (at once), on an
/// unexpected failure, or at <see cref="GiveUpAfter"/>. Every probe's timeout ends by that deadline.
/// </summary>
public sealed class AvailabilityWait(string host, int port, IReachabilityProbe probe, IRecoveryClock clock)
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromMinutes(30);

    private readonly CancellationTokenSource _cancel = new();
    private bool _started;
    private TimeSpan _startedAt;
    private TimeSpan? _endedAt;

    public int Attempts { get; private set; }
    public bool IsRunning { get; private set; }
    public ReachabilityResult? LastResult { get; private set; }
    public TimeSpan Elapsed => _started ? (_endedAt ?? clock.Now) - _startedAt : TimeSpan.Zero;

    /// <summary>Raised with true when an attempt starts and false when it reports a closed port.</summary>
    public event Action<bool>? Progress;

    /// <summary>Raised once, when the wait ends.</summary>
    public event Action<WaitOutcome>? Finished;

    public void Start()
    {
        if (_started)
        {
            return;
        }
        _started = true;
        IsRunning = true;
        _startedAt = clock.Now;
        _ = EnforceDeadlineAsync(_cancel.Token);
        _ = RunAsync(_cancel.Token);
    }

    public void Cancel()
    {
        if (!IsRunning)
        {
            return;
        }
        Finish(WaitOutcome.Cancelled);
    }

    /// <summary>The hard deadline, independent of any probe: at 30 minutes the wait ends and cancels the probe in flight.</summary>
    private async Task EnforceDeadlineAsync(CancellationToken cancellation)
    {
        try
        {
            await clock.Delay(GiveUpAfter, cancellation);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        Finish(WaitOutcome.GaveUp);
    }

    private async Task RunAsync(CancellationToken cancellation)
    {
        try
        {
            while (IsRunning)
            {
                var remaining = GiveUpAfter - Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    Finish(WaitOutcome.GaveUp);
                    return;
                }
                Attempts++;
                Progress?.Invoke(true);
                if (!IsRunning)
                {
                    return;
                }
                var result = await probe.CheckAsync(host, port, Shorter(ConnectionRecovery.CheckTimeout, remaining), cancellation);
                if (!IsRunning)
                {
                    return;
                }
                LastResult = result;
                // An answer at or after the deadline is too late, even if the deadline timer hasn't run yet.
                if (Elapsed >= GiveUpAfter)
                {
                    Finish(WaitOutcome.GaveUp);
                    return;
                }
                if (result.PortOpen)
                {
                    Finish(WaitOutcome.Available);
                    return;
                }
                Progress?.Invoke(false);
                remaining = GiveUpAfter - Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    Finish(WaitOutcome.GaveUp);
                    return;
                }
                await clock.Delay(Shorter(Interval, remaining), cancellation);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception) when (IsRunning)
        {
            // Nothing is logged: exception text can name the computer.
            Finish(WaitOutcome.Failed);
        }
    }

    private void Finish(WaitOutcome outcome)
    {
        if (!IsRunning)
        {
            return;
        }
        IsRunning = false;
        _endedAt = clock.Now;
        // Ends the probe in flight, the pause and the deadline timer; anything they report later is ignored.
        _cancel.Cancel();
        Finished?.Invoke(outcome);
    }

    private static TimeSpan Shorter(TimeSpan first, TimeSpan second) => first < second ? first : second;
}

/// <summary>A tab's recovery state. Never saved.</summary>
internal sealed class TabRecovery
{
    public CancellationTokenSource? Check { get; set; }
    public AvailabilityWait? Wait { get; set; }
    public string? Results { get; set; }
    public ReachabilityResult? Checked { get; set; }
    /// <summary>The address and port of the last check or wait, which <see cref="Checked"/> and <see cref="Results"/> are about.</summary>
    public (string Host, int Port)? Endpoint { get; set; }
}

/// <summary>One line of the failure panel's list: what was looked at and what is known about it. It names the port, never the computer.</summary>
public sealed record RecoveryCheckRow(string Icon, string Label, string Value, bool IsProblem = false)
{
    private const string Good = "\uE73E";
    private const string Problem = "\uE7BA";
    private const string Unknown = "\uE9CE";
    private const string Clock = "\uE823";
    private const string NotChecked = "Not checked";
    private const string CouldNotCheck = "Couldn't be checked";

    /// <summary>
    /// The computer's name, its port and when it last connected. Until a check runs, the first two come from the failure
    /// itself, and are left out when the failure came after the computer had answered. The name shows only where something is
    /// known about it: never for an IP address, and before a check only when it wasn't found.
    /// </summary>
    public static IReadOnlyList<RecoveryCheckRow> For(RdpFailureCategory failure, ReachabilityResult? result, bool checking, string host, int port, DateTimeOffset? lastConnected)
    {
        var rows = new List<RecoveryCheckRow>(3);
        if (checking || result is not null || failure is not (RdpFailureCategory.SignInFailed or RdpFailureCategory.SecurityCheckFailed
                or RdpFailureCategory.Licensing or RdpFailureCategory.AccessDenied))
        {
            var name = result?.Name ?? (failure == RdpFailureCategory.AddressNotFound ? NameCheck.NotFound : null);
            var answer = result?.Port ?? (failure == RdpFailureCategory.Unreachable ? PortCheck.TimedOut : PortCheck.NotChecked);
            var showsName = result is not null && !checking ? result.Name != NameCheck.Literal
                : !ConnectionRecovery.IsAddress(host) && (checking || name is not null);
            if (showsName) rows.Add(checking ? new(Unknown, "Computer name", "Checking…") : name switch
            {
                NameCheck.Resolved => new(Good, "Computer name", "Found"),
                NameCheck.NotFound => new(Problem, "Computer name", "Not found", true),
                NameCheck.TimedOut => new(Problem, "Computer name", "Lookup took too long", true),
                NameCheck.Missing => new(Problem, "Computer name", "Missing", true),
                NameCheck.Failed => new(Unknown, "Computer name", CouldNotCheck),
                _ => new(Unknown, "Computer name", NotChecked)
            });
            rows.Add(checking ? new(Unknown, $"Port {port}", "Checking…") : answer switch
            {
                PortCheck.Open => new(Good, $"Port {port}", "Answered"),
                PortCheck.Refused => new(Problem, $"Port {port}", "Refused", true),
                PortCheck.TimedOut => new(Problem, $"Port {port}", "No answer", true),
                PortCheck.Unreachable => new(Problem, $"Port {port}", "No network route", true),
                PortCheck.Failed => new(Unknown, $"Port {port}", CouldNotCheck),
                _ => new(Unknown, $"Port {port}", NotChecked)
            });
        }
        if (lastConnected is { } connected && Moment(connected) is { } moment) rows.Add(new(Clock, "Last connected", moment));
        return rows;
    }

    /// <summary>In the user's own formats; null for a time their calendar can't show (for example from a hand-edited file).</summary>
    private static string? Moment(DateTimeOffset at)
    {
        try
        {
            return at.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}

/// <summary>Limits and plain-language text for B5 and B6. Text names the port, never the host, address or user.</summary>
public static class ConnectionRecovery
{
    /// <summary>One check's name lookup and connect together, so the first results arrive within 5 seconds.</summary>
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(4.5);

    public const string EndpointChanged =
        "The computer answered, but this connection's details changed, so RDPlex didn't connect. Select Try again to use the new details.";

    public const string CheckCancelled = "Check cancelled.";

    /// <summary>A13: shown while Wake and reconnect waits, until the first check's result replaces it.</summary>
    public const string WakeSent = "Wake-up packet sent. Waiting for the computer to start; this can take a minute or two.";

    public const string WaitFailed = "Stopped waiting because the check couldn't run. Select Try again, or check the connection details.";

    public static string NormalizeHost(string? host) => (host ?? "").Trim().Trim('[', ']').Trim();

    /// <summary>True for an IP address, which has no name to look up.</summary>
    public static bool IsAddress(string? host) => IPAddress.TryParse(NormalizeHost(host), out _);

    /// <summary>B13: why a connection through an RD Gateway isn't checked or waited for: that would contact the computer directly.</summary>
    public const string ThroughGateway =
        "This connection goes through an RD Gateway, so RDPlex doesn't contact the computer directly to check it or wait for it. Select Try again to connect through the gateway.";

    public static string Checking(int port) => $"Checking the computer and port {port}…";

    /// <summary>
    /// Two sentences: the name, then the port. <paramref name="onFailedTab"/> adds the panel's Try again advice, and leaves
    /// out what to do about a name that wasn't found, because the panel's own text then says it, and what isn't about a name.
    /// </summary>
    public static string Describe(ReachabilityResult result, int port, bool onFailedTab = true)
    {
        if (onFailedTab && result is { Name: NameCheck.NotFound, Port: PortCheck.NotChecked }) return $"The computer name wasn't found, so port {port} wasn't checked.";
        var name = result.Name switch
        {
            NameCheck.Missing => "No computer name is set for this connection.",
            NameCheck.Literal => onFailedTab ? null : "The computer is set by IP address, so no name lookup was needed.",
            // The failed tab has a row for this.
            NameCheck.Resolved => onFailedTab ? null : "The computer name was found.",
            NameCheck.NotFound => "The computer name wasn't found. Check it for typing errors, or connect to the computer's network or VPN.",
            NameCheck.TimedOut => "Looking up the computer name took too long. Check your network or VPN connection.",
            _ => "The computer name couldn't be checked."
        };
        var portText = result.Port switch
        {
            PortCheck.NotChecked when result.Name == NameCheck.Missing => null,
            PortCheck.NotChecked => $"Port {port} wasn't checked.",
            PortCheck.Open => onFailedTab ? $"Port {port} answered. Select Try again to connect." : $"Port {port} answered.",
            PortCheck.Refused => $"Port {port} refused the connection. Remote Desktop may be off, or the computer may still be starting.",
            PortCheck.TimedOut => $"Port {port} didn't answer in time. The computer may be off or restarting, or a firewall may be blocking it.",
            PortCheck.Unreachable => $"Port {port} couldn't be reached: there's no network route to the computer. Check your network or VPN connection.",
            _ => $"Port {port} couldn't be checked."
        };
        return string.Join('\n', new[] { name, portText }.Where(text => text is not null));
    }

    /// <summary>A few words for one row of Check connection (B6 on request); <see cref="Describe"/> has the details.</summary>
    public static string Summarize(ReachabilityResult result, int port) => result switch
    {
        { Port: PortCheck.Open } => $"Port {port} answered",
        { Name: NameCheck.Missing } => "No computer name",
        { Name: NameCheck.NotFound } => "Name not found",
        { Name: NameCheck.TimedOut } => "Name lookup took too long",
        { Name: NameCheck.Failed } => "Couldn't be checked",
        { Port: PortCheck.Refused } => $"Port {port} refused",
        { Port: PortCheck.TimedOut } => $"Port {port} didn't answer in time",
        { Port: PortCheck.Unreachable } => "No network route",
        _ => $"Port {port} couldn't be checked"
    };

    /// <summary>How long a wait has lasted and when it ends. The page's title says what it waits for.</summary>
    public static string Waiting(int attempts, TimeSpan elapsed) =>
        $"Checked {(attempts == 1 ? "once so far" : $"{attempts} times in {Lasting(elapsed)}")}. Stops after 30 minutes.";

    private static string Lasting(TimeSpan time) => (int)time.TotalMinutes switch
    {
        0 => time.Seconds == 1 ? "1 second" : $"{time.Seconds} seconds",
        1 => "1 minute",
        var minutes => $"{minutes} minutes"
    };

    public static string Cancelled(int attempts) => $"Stopped waiting after {attempts} {(attempts == 1 ? "check" : "checks")}.";

    public static string GaveUp(int port) =>
        $"Stopped waiting after 30 minutes. Port {port} never answered. Try again later, or check the connection details.";
}
