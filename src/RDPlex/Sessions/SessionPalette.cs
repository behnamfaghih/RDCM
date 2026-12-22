using System.ComponentModel;

namespace RDCM;

internal enum SessionPaletteFilter
{
    All,
    Connected,
    Connecting,
    Reconnecting,
    Waiting,
    Failed,
    Disconnected
}

/// <summary>Presentation fields only. The palette never receives a session's endpoint or native details.</summary>
internal sealed record PaletteSession(
    Guid Id,
    string Name,
    RdpSessionState State,
    RdpFailureCategory? Failure,
    RdpEndReason EndReason,
    int TabNumber,
    bool IsCurrent,
    bool IsTemporary,
    bool IsClosing,
    bool CanActivate,
    bool IsWaiting = false,
    string? Environment = null)
{
    internal SessionPaletteFilter Group => IsClosing ? SessionPaletteFilter.All : State switch
    {
        RdpSessionState.Connected => SessionPaletteFilter.Connected,
        RdpSessionState.Created or RdpSessionState.Connecting => SessionPaletteFilter.Connecting,
        RdpSessionState.AutoReconnecting or RdpSessionState.Reconnecting => SessionPaletteFilter.Reconnecting,
        // It connects by itself as soon as its computer answers.
        RdpSessionState.Failed when IsWaiting => SessionPaletteFilter.Waiting,
        RdpSessionState.Failed => SessionPaletteFilter.Failed,
        RdpSessionState.Disconnected => SessionPaletteFilter.Disconnected,
        _ => SessionPaletteFilter.All
    };

    internal string StateLabel => IsClosing ? "Closing" : State switch
    {
        RdpSessionState.AutoReconnecting => "Auto-reconnecting",
        RdpSessionState.Reconnecting => "Reconnecting",
        RdpSessionState.Disconnecting => "Disconnecting",
        RdpSessionState.Disconnected when EndReason == RdpEndReason.RemoteEnded => "Remote session ended",
        RdpSessionState.Failed when !IsWaiting && Failure is { } failure => $"Failed · {FailureLabel(failure)}",
        _ => Group.ToString()
    };

    internal bool Matches(SessionPaletteFilter filter, string query) =>
        (filter == SessionPaletteFilter.All || Group == filter) &&
        (Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
         StateLabel.Contains(query, StringComparison.CurrentCultureIgnoreCase));

    private static string FailureLabel(RdpFailureCategory category) => category switch
    {
        RdpFailureCategory.SignInFailed => "Sign-in",
        RdpFailureCategory.SecurityCheckFailed => "Security check",
        RdpFailureCategory.AccessDenied => "Access denied",
        RdpFailureCategory.Licensing => "Licensing",
        RdpFailureCategory.ClientError => "Remote Desktop",
        _ => "Connection"
    };
}

/// <summary>Keeps the same list item and automation peer when an accepted snapshot changes its presentation.</summary>
internal sealed class SessionPaletteRow(PaletteSession session) : INotifyPropertyChanged
{
    internal PaletteSession Session { get; private set; } = session;
    public string Title => Session.Name;
    public string Subtitle => Session.StateLabel + (Session.IsCurrent ? " · Current" : "") +
        (Session.IsTemporary ? " · Temporary" : "");
    public string Tip => $"{Title}\n{Subtitle}";
    public string Icon => "\uE8A7";
    public string Label => $"Tab {Session.TabNumber}";
    public string? Shortcut => null;
    public IReadOnlyList<string> ShortcutKeys => [];
    public bool CanActivate => Session.CanActivate;
    public PaletteItemKind Kind => PaletteItemKind.Session;
    public IReadOnlyList<string> Details => [];
    public string? Environment => Session.Environment;
    public string AutomationName => $"{Title}, {(Environment is { Length: > 0 } ? $"{Environment} environment, " : "")}{Session.StateLabel.Replace(" · ", ", ")}" +
        (Session.IsCurrent ? ", current session" : "") + (Session.IsTemporary ? ", temporary session" : "") +
        $", tab {Session.TabNumber}";

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Update(PaletteSession next)
    {
        if (Session != next)
        {
            Session = next;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }
}
