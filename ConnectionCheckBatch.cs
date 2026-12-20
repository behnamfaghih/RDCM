using System.ComponentModel;

namespace RDCM;

/// <summary>Where one row of Check connection stands (B6 on request).</summary>
public enum RowCheckState
{
    Waiting,
    Checking,
    Done,
    NotChecked
}

/// <summary>
/// One selected connection in Check connection. It holds its result only while the dialog is open: nothing is saved or
/// logged. Status and details name the port, never the host; the accessible name adds the row's name and address, as the
/// connection list shows them.
/// </summary>
public sealed class ConnectionCheckRow : INotifyPropertyChanged
{
    internal ConnectionCheckRow(ConnectionProfile profile)
    {
        Name = profile.Name;
        Address = profile.Address;
        Host = profile.Host;
        Port = profile.Port;
    }

    public string Name { get; }
    public string Address { get; }
    internal string Host { get; }
    internal int Port { get; }
    public RowCheckState State { get; private set; }
    public ReachabilityResult? Result { get; private set; }

    public string Status => State switch
    {
        RowCheckState.Waiting => "Waiting",
        RowCheckState.Checking => "Checking…",
        RowCheckState.Done when Result is { } result => ConnectionRecovery.Summarize(result, Port),
        _ => "Not checked"
    };

    public string Details => State == RowCheckState.Done && Result is { } result
        ? ConnectionRecovery.Describe(result, Port, onFailedTab: false)
        : Status;

    public string AutomationName => $"{Name}, {Address}: {Status}";

    public bool Answered => State == RowCheckState.Done && Result?.PortOpen == true;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Set(RowCheckState state, ReachabilityResult? result = null)
    {
        State = state;
        Result = result;
        foreach (var name in new[] { nameof(State), nameof(Result), nameof(Status), nameof(Details), nameof(AutomationName) })
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}

/// <summary>
/// B6 on request: checks each selected connection once, as the failure panel's Check connection does (name lookup, then
/// one TCP connect to the saved port that sends nothing), at most <see cref="MaxParallel"/> at a time. It runs only when
/// the user asks, never in the background, and keeps no result after the dialog closes. Used on the UI thread only.
/// </summary>
public sealed class ConnectionCheckBatch(IReadOnlyList<ConnectionProfile> profiles, IReachabilityProbe probe)
{
    /// <summary>More selected connections than this are refused with <see cref="TooMany"/>.</summary>
    public const int MaxConnections = 100;

    /// <summary>Checks in flight at once, so a large selection doesn't open many sockets together.</summary>
    public const int MaxParallel = 4;

    private CancellationTokenSource? _run;

    public IReadOnlyList<ConnectionCheckRow> Rows { get; } = profiles.Select(profile => new ConnectionCheckRow(profile)).ToArray();

    public bool IsRunning => _run is not null;

    /// <summary>Raised after each answer, and once when a round finishes or is cancelled.</summary>
    public event Action? Changed;

    public static string TooMany(int count) => $"{count} connections are selected. Select {MaxConnections} or fewer to check them.";

    public string Summary
    {
        get
        {
            var done = Rows.Count(row => row.State == RowCheckState.Done);
            var answered = Rows.Count(row => row.Answered);
            if (IsRunning) return $"Checking… {done} of {Rows.Count} done, {answered} answered.";
            if (Rows.Any(row => row.State != RowCheckState.Done)) return $"Check cancelled. {done} of {Rows.Count} checked, {answered} answered.";
            if (Rows.Count == 1) return answered == 1 ? "The connection answered." : "The connection didn't answer.";
            return $"Checked {Rows.Count} connections: {answered} answered, {Rows.Count - answered} didn't.";
        }
    }

    /// <summary>Starts a round that checks every row once. Does nothing while a round runs.</summary>
    public void Start()
    {
        if (_run is not null || Rows.Count == 0) return;
        var run = new CancellationTokenSource();
        _run = run;
        foreach (var row in Rows) row.Set(RowCheckState.Waiting);
        _ = RunAsync(run);
    }

    /// <summary>Stops the round at once: unanswered rows become Not checked and any later answer is ignored.</summary>
    public void Cancel()
    {
        if (_run is not { } run) return;
        _run = null;
        run.Cancel();
        foreach (var row in Rows.Where(row => row.State != RowCheckState.Done)) row.Set(RowCheckState.NotChecked);
        Changed?.Invoke();
    }

    private async Task RunAsync(CancellationTokenSource run)
    {
        var next = 0;
        async Task Worker()
        {
            while (ReferenceEquals(_run, run) && next < Rows.Count)
            {
                var row = Rows[next++];
                row.Set(RowCheckState.Checking);
                ReachabilityResult result;
                try
                {
                    result = await probe.CheckAsync(row.Host, row.Port, ConnectionRecovery.CheckTimeout, run.Token);
                }
                catch (OperationCanceledException) when (run.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception)
                {
                    // Not logged: exception text can name the computer.
                    result = new(NameCheck.Failed, PortCheck.Failed);
                }
                if (!ReferenceEquals(_run, run)) return;
                row.Set(RowCheckState.Done, result);
                Changed?.Invoke();
            }
        }
        try
        {
            await Task.WhenAll(Enumerable.Range(0, Math.Min(MaxParallel, Rows.Count)).Select(_ => Worker()));
        }
        finally
        {
            // Also after an unexpected error, so the round never stays "Checking…".
            if (ReferenceEquals(_run, run))
            {
                _run = null;
                foreach (var row in Rows.Where(row => row.State != RowCheckState.Done)) row.Set(RowCheckState.NotChecked);
                Changed?.Invoke();
            }
        }
    }
}
