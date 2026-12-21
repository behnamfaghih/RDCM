using System.IO;
using System.IO.Pipes;
using System.Text;

namespace RDCM;

public enum StartupRequestKind
{
    /// <summary>No request: RDCM starts, or the running instance is brought forward, as before.</summary>
    None,
    Connect,
    /// <summary>A --connect request without a well-formed profile identifier. Nothing is opened.</summary>
    Invalid
}

/// <summary>A6: what RDCM was started to do. The identifier is the only value read from the command line.</summary>
public sealed record StartupRequest(StartupRequestKind Kind, Guid ProfileId = default)
{
    public static readonly StartupRequest None = new(StartupRequestKind.None);
    public static readonly StartupRequest Invalid = new(StartupRequestKind.Invalid);
}

public enum ConnectOutcome
{
    /// <summary>No saved connection has this identifier.</summary>
    Unknown,
    /// <summary>A dialog is open, so nothing is opened or selected.</summary>
    Busy,
    SelectTab,
    OpenTab
}

/// <summary>
/// A6: <c>RDPlex.exe --connect &lt;id&gt;</c>, used by the taskbar jump list. A second RDCM hands the request to the running
/// instance over a named pipe that only the same Windows user can open, then exits. Only a profile identifier crosses the
/// pipe; names, hosts and usernames never do. Unknown and malformed identifiers are refused without opening anything.
/// </summary>
public static class ConnectHandoff
{
    public const string ConnectSwitch = "--connect";
    private const string MessagePrefix = "connect ";
    /// <summary>"connect " and a 36-character identifier; anything longer is refused unread.</summary>
    internal const int MessageLength = 44;

    public const string MalformedMessage =
        "RDPlex couldn't open the connection: the request didn't include a valid connection identifier. Nothing was opened.";
    public const string UnknownMessage =
        "That saved connection no longer exists, so nothing was opened. It may have been removed or renamed in another way.";
    public const string BusyMessage =
        "RDPlex couldn't open the connection while a dialog is open. Close the dialog, then try again.";

    /// <summary>The jump list's arguments for one saved connection.</summary>
    public static string Arguments(Guid profileId) => $"{ConnectSwitch} {profileId:D}";

    /// <summary>
    /// Reads the command line. Without --connect the arguments are ignored, as in 1.5.3. With it, the only accepted form
    /// is exactly <c>--connect</c> followed by one identifier in the 36-character form the jump list writes.
    /// </summary>
    public static StartupRequest Parse(IReadOnlyList<string>? args)
    {
        if (args is null || !args.Any(arg => string.Equals(arg, ConnectSwitch, StringComparison.OrdinalIgnoreCase)))
            return StartupRequest.None;
        return args.Count == 2 && string.Equals(args[0], ConnectSwitch, StringComparison.OrdinalIgnoreCase) &&
               TryParseId(args[1], out var id)
            ? new StartupRequest(StartupRequestKind.Connect, id)
            : StartupRequest.Invalid;
    }

    private static bool TryParseId(string? value, out Guid id)
    {
        id = Guid.Empty;
        return value is { Length: 36 } && Guid.TryParseExact(value, "D", out id) && id != Guid.Empty;
    }

    internal static byte[] Encode(Guid profileId)
    {
        if (profileId == Guid.Empty) throw new ArgumentException("A connection identifier is required.", nameof(profileId));
        return Encoding.ASCII.GetBytes($"{MessagePrefix}{profileId:D}");
    }

    internal static bool TryDecode(ReadOnlySpan<byte> message, out Guid profileId)
    {
        profileId = Guid.Empty;
        if (message.Length != MessageLength) return false;
        foreach (var value in message)
        {
            if (value is < 0x20 or > 0x7E) return false;
        }
        var text = Encoding.ASCII.GetString(message);
        return text.StartsWith(MessagePrefix, StringComparison.Ordinal) && TryParseId(text[MessagePrefix.Length..], out profileId);
    }

    /// <summary>What the running instance does with a request. A dialog being open wins, so nothing changes under it.</summary>
    public static ConnectOutcome Resolve(Guid profileId, IEnumerable<ConnectionProfile> profiles, IEnumerable<Guid?> openTabProfileIds,
        bool dialogOpen)
    {
        if (dialogOpen) return ConnectOutcome.Busy;
        if (profileId == Guid.Empty || profiles.All(profile => profile.Id != profileId)) return ConnectOutcome.Unknown;
        return openTabProfileIds.Contains(profileId) ? ConnectOutcome.SelectTab : ConnectOutcome.OpenTab;
    }

    /// <summary>Per data folder (as the single-instance mutex) and per Windows session, since pipe names are machine-wide.</summary>
    public static string PipeNameFor(string instanceName, int sessionId)
    {
        var name = instanceName.StartsWith(@"Local\", StringComparison.Ordinal) ? instanceName[6..] : instanceName;
        return $"{name}.{sessionId}.connect";
    }

    /// <summary>Hands a request to the running instance. False when it couldn't be delivered in time.</summary>
    public static bool TrySend(string pipeName, Guid profileId, int timeoutMilliseconds = 2000)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(timeoutMilliseconds);
            client.Write(Encode(profileId));
            client.Flush();
            client.WaitForPipeDrain();
            return true;
        }
        catch (Exception exception) when (exception is TimeoutException or IOException or UnauthorizedAccessException)
        {
            AppLog.Warning("The running RDPlex didn't accept a connection request.", exception);
            return false;
        }
    }

    /// <summary>
    /// Listens for requests until disposed. Each accepted request is passed to <paramref name="onRequest"/> on the
    /// listener's thread; the caller marshals it to the UI. A message that isn't exactly one request is ignored.
    /// </summary>
    public static IDisposable Listen(string pipeName, Action<Guid> onRequest)
    {
        var stop = new Listener();
        _ = Task.Run(() => ListenAsync(pipeName, onRequest, stop.Token));
        return stop;
    }

    private sealed class Listener : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        public CancellationToken Token => _stop.Token;
        public void Dispose() => _stop.Cancel();
    }

    private static async Task ListenAsync(string pipeName, Action<Guid> onRequest, CancellationToken stop)
    {
        var failures = 0;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(stop).ConfigureAwait(false);
                failures = 0;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                var buffer = new byte[MessageLength + 1];
                var length = 0;
                while (length < buffer.Length)
                {
                    var read = await server.ReadAsync(buffer.AsMemory(length), timeout.Token).ConfigureAwait(false);
                    if (read == 0) break;
                    length += read;
                }
                if (TryDecode(buffer.AsSpan(0, length), out var profileId)) onRequest(profileId);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException)
            {
                // A client that connected but didn't finish its request in time; wait for the next one.
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The name may be held by another program; stop after repeated failures rather than spin.
                AppLog.Warning("The connection request channel had a problem.", exception);
                if (++failures >= 3) return;
                try { await Task.Delay(TimeSpan.FromSeconds(1), stop).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
    }
}
