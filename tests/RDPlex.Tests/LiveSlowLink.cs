using System.Diagnostics;
using System.Net.Sockets;
using System.Threading.Channels;

/// <summary>
/// Phase 11 O4, hosted lab only: a TCP relay in this process in front of the runner's own Remote Desktop listener, which can
/// add a delay, limit the bandwidth or hold everything back. RDPlex connects to the relay's port, so Remote Desktop's UDP
/// transport finds nothing there and all of the session goes through it. Bytes pass unchanged and are never read or kept.
/// </summary>
internal sealed class LiveSlowLink : IDisposable
{
    private const int ChunkBytes = 4096;
    private const int QueuedChunks = 32;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly string _host;
    private readonly int _port;
    private volatile int _delayMilliseconds;
    private volatile int _bytesPerSecond;
    private volatile bool _held;
    private long _toClient;
    private int _connections;

    public LiveSlowLink(string host, int port)
    {
        (_host, _port) = (host, port);
        _listener = TcpListener.Create(0);
        _listener.Start();
        _ = AcceptAsync();
    }

    public int Port => ((System.Net.IPEndPoint)_listener.LocalEndpoint).Port;
    public int Connections => _connections;
    public long BytesToClient => Interlocked.Read(ref _toClient);

    /// <param name="delayMilliseconds">Added each way, so the round trip grows by twice this.</param>
    /// <param name="kilobitsPerSecond">The limit each way; 0 for none.</param>
    /// <param name="held">Nothing passes while true; it all follows afterwards.</param>
    public void Set(int delayMilliseconds, int kilobitsPerSecond, bool held) =>
        (_delayMilliseconds, _bytesPerSecond, _held) = (delayMilliseconds, kilobitsPerSecond * 1000 / 8, held);

    /// <summary>
    /// The time from sending Remote Desktop's opening request (X.224, 19 bytes) through this relay to the first bytes of the
    /// answer: one round trip of the link plus the listener's own time.
    /// </summary>
    public async Task<TimeSpan> TimeOneExchangeAsync()
    {
        using var client = new TcpClient();
        await client.ConnectAsync("localhost", Port, _stop.Token).ConfigureAwait(false);
        await Task.Delay(500, _stop.Token).ConfigureAwait(false);
        var started = Stopwatch.GetTimestamp();
        await client.GetStream().WriteAsync(
            new byte[] { 3, 0, 0, 19, 14, 0xE0, 0, 0, 0, 0, 0, 1, 0, 8, 0, 3, 0, 0, 0 }, _stop.Token).ConfigureAwait(false);
        await client.GetStream().ReadAtLeastAsync(new byte[1], 1, cancellationToken: _stop.Token).ConfigureAwait(false);
        return Stopwatch.GetElapsedTime(started);
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                Interlocked.Increment(ref _connections);
                _ = RelayAsync(client);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private async Task RelayAsync(TcpClient client)
    {
        using (client)
        using (var server = new TcpClient())
        {
            try
            {
                await server.ConnectAsync(_host, _port, _stop.Token).ConfigureAwait(false);
                (client.NoDelay, server.NoDelay) = (true, true);
                await Task.WhenAny(CopyAsync(client.GetStream(), server.GetStream(), countBytes: false),
                    CopyAsync(server.GetStream(), client.GetStream(), countBytes: true)).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or System.IO.IOException) { }
        }
    }

    private async Task CopyAsync(NetworkStream from, NetworkStream to, bool countBytes)
    {
        var queue = Channel.CreateBounded<(byte[] Data, long Arrived)>(QueuedChunks);
        var writer = Task.Run(async () =>
        {
            await foreach (var (data, arrived) in queue.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            {
                while (_held || Stopwatch.GetElapsedTime(arrived).TotalMilliseconds < _delayMilliseconds)
                    await Task.Delay(5, _stop.Token).ConfigureAwait(false);
                await to.WriteAsync(data, _stop.Token).ConfigureAwait(false);
                if (countBytes) Interlocked.Add(ref _toClient, data.Length);
                if (_bytesPerSecond is > 0 and var rate)
                    await Task.Delay(TimeSpan.FromSeconds((double)data.Length / rate), _stop.Token).ConfigureAwait(false);
            }
        });
        try
        {
            var buffer = new byte[ChunkBytes];
            while (await from.ReadAsync(buffer, _stop.Token).ConfigureAwait(false) is > 0 and var read)
                await queue.Writer.WriteAsync((buffer[..read], Stopwatch.GetTimestamp()), _stop.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OperationCanceledException or System.IO.IOException) { }
        queue.Writer.TryComplete();
        try { await writer.ConfigureAwait(false); }
        catch (Exception exception) when (exception is OperationCanceledException or System.IO.IOException) { }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
    }
}
