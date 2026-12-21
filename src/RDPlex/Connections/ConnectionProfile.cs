using System.Net;
using System.Net.Sockets;
using System.Text.Json.Serialization;

namespace RDCM;

public sealed class ConnectionProfile : IJsonOnDeserialized
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; } = 3389;
    public string Username { get; set; } = "";
    public string Group { get; set; } = "General";

    /// <summary>The notes as written. A14: they may hold several lines.</summary>
    [JsonIgnore]
    public string Notes { get; set; } = "";

    // A14: the saved "Notes" member always holds one line, because 1.5.3 and older skip a profile whose Notes contain a
    // line break and remove it on their next save. Single-line notes are written exactly as before; several lines are
    // written here joined by NotesLineSeparator, and exactly in MultilineNotes (declared after Display, so every older member keeps its relative order).
    [JsonInclude, JsonPropertyName("Notes")]
    internal string StoredNotes
    {
        get => Notes is null ? null! : SingleLineNotes(Notes);
        set => Notes = value;
    }

    private IReadOnlyList<string>? _tags;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Tags
    {
        get => _tags;
        set => HasValidTags = ProfileTags.TryNormalize(value, out _tags);
    }

    [JsonIgnore]
    internal bool HasValidTags { get; private set; } = true;

    // The normalized tags are immutable, so profile copies can share the list.
    internal ConnectionProfile Copy() => (ConnectionProfile)MemberwiseClone();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RdpLocalResources? LocalResources { get; set; }

    private ProfileDisplay? _display;

    /// <summary>B2 display preferences for new tabs (added after 1.6); null, and not saved, when every value is the default.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProfileDisplay? Display
    {
        get => _display;
        set => _display = ProfileDisplay.Normalize(value);
    }

    private string? _readMultilineNotes;

    /// <summary>
    /// A14: the exact notes, with "\n" line breaks, written only when they have more than one line (TD-01 rule 1). It is
    /// used on load only while "Notes" still holds its single-line form, so an edit made by a version that keeps just
    /// "Notes" wins.
    /// </summary>
    [JsonInclude, JsonPropertyName("MultilineNotes"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? StoredMultilineNotes
    {
        get => ContainsLineBreak(Notes) ? NormalizeLineBreaks(Notes) : null;
        set => _readMultilineNotes = value;
    }

    internal bool HasMultilineNotes => ContainsLineBreak(Notes);

    private string? _environment;

    /// <summary>
    /// A8/A15: the environment this connection belongs to (see <see cref="ProfileEnvironment"/>); null, and not saved,
    /// when there is none. Written first by 1.9.0, whose first save with it keeps the before-1.9.0 checkpoint (TD-01
    /// rule 3). Declared after MultilineNotes, so every older member keeps its relative order.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Environment
    {
        get => _environment;
        set => HasValidEnvironment = ProfileEnvironment.TryNormalize(value, out _environment);
    }

    [JsonIgnore]
    internal bool HasValidEnvironment { get; private set; } = true;

    /// <summary>
    /// B7: connect to the administrative session, as mstsc /admin. Written only when on, first by 2.1.0, whose first save
    /// with it keeps the before-2.1.0 checkpoint (TD-01 rule 3). Declared last, so every older member keeps its order.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AdminSession { get; set; }

    /// <summary>
    /// B13: the RD Gateway this connection goes through; absent for a direct connection. Written first by the next release
    /// (2.4.0, as planned), whose first save with it keeps the before-2.4.0 checkpoint (TD-01 rule 3). Declared last.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProfileGateway? Gateway { get; set; }

    /// <summary>
    /// B10: how many times Remote Desktop tries to restore the session when the connection drops, from 0 (never) to 200;
    /// absent to leave Remote Desktop's own setting. Written first by the same release as <see cref="Gateway"/>, under
    /// its before-2.4.0 checkpoint. Declared last.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ReconnectAttempts { get; set; }

    /// <summary>
    /// A13: Wake-on-LAN for this connection's computer; absent when it has none. Written first by the next release (2.5.0,
    /// as planned), whose first save with it keeps the before-2.5.0 checkpoint (TD-01 rule 3). Declared last.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProfileWakeOnLan? WakeOnLan { get; set; }

    /// <summary>B10: the control's documented range for MaxReconnectAttempts.</summary>
    internal const int MaxReconnectAttempts = 200;

    internal const string ReconnectAttemptsLimits = "Maximum reconnect attempts must be a whole number from 0 to 200, or empty.";

    [JsonIgnore]
    internal bool HasValidReconnectAttempts => ReconnectAttempts is null or (>= 0 and <= MaxReconnectAttempts);

    void IJsonOnDeserialized.OnDeserialized()
    {
        if (_readMultilineNotes is { } lines && Notes is { } stored &&
            string.Equals(SingleLineNotes(lines), stored, StringComparison.Ordinal))
        {
            Notes = NormalizeLineBreaks(lines);
        }
        _readMultilineNotes = null;
    }

    internal const string NotesLineSeparator = " / ";

    /// <summary>Line breaks as "\n", whichever of CR LF, CR or LF was typed or saved.</summary>
    internal static string NormalizeLineBreaks(string value) => value.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>The one-line form older versions read: unchanged without a line break; otherwise each non-blank line,
    /// trimmed, joined by <see cref="NotesLineSeparator"/>.</summary>
    internal static string SingleLineNotes(string notes) => !ContainsLineBreak(notes) ? notes :
        string.Join(NotesLineSeparator, NormalizeLineBreaks(notes).Split('\n')
            .Select(line => line.Trim()).Where(line => line.Length > 0));

    public string Address => FormatAddress(Host, Port);

    internal static string FormatAddress(string computer, int port)
    {
        var host = computer.Trim();
        var unwrappedHost = host.StartsWith('[') && host.EndsWith(']') ? host[1..^1] : host;
        if (IPAddress.TryParse(unwrappedHost, out var address) &&
            address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            host = $"[{unwrappedHost}]";
        }

        return port == 3389 ? host : $"{host}:{port}";
    }

    public static bool IsValidHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Length > 253 ||
            host.Any(char.IsWhiteSpace) || ContainsLineBreak(host))
        {
            return false;
        }

        var address = host.StartsWith('[') && host.EndsWith(']') ? host[1..^1] : host;
        if (IPAddress.TryParse(address, out _))
        {
            return true;
        }

        return Uri.CheckHostName(host) == UriHostNameType.Dns &&
               host.Split('.').All(label =>
                   label.Length is > 0 and <= 63 &&
                   label[0] != '-' &&
                   label[^1] != '-' &&
                   label.All(character => char.IsAsciiLetterOrDigit(character) || character == '-'));
    }

    public static bool ContainsLineBreak(string? value) =>
        value?.Contains('\r') == true || value?.Contains('\n') == true;
}
