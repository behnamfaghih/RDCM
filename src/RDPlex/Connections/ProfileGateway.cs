using System.Text.Json.Serialization;

namespace RDCM;

/// <summary>
/// B13: the RD Gateway a saved connection goes through, set on the Remote Desktop control's transport settings before
/// each connection. Windows asks for the gateway sign-in, or uses one it already has; RDCM stores none (TD-04).
/// </summary>
public sealed record ProfileGateway
{
    public const int DefaultPort = 443;
    public const string Limits = "Enter the RD Gateway's computer name or IP address, with :port only if it isn't 443.";

    public string Host { get; init; } = "";

    public int Port { get; init; } = DefaultPort;

    /// <summary>As mstsc's "Bypass RD Gateway server for local addresses" (gatewayusagemethod 2 instead of 1).</summary>
    public bool BypassForLocalAddresses { get; init; }

    /// <summary>As mstsc's "Use my RD Gateway credentials for the remote computer" (promptcredentialonce 1).</summary>
    public bool UseGatewaySignInForComputer { get; init; }

    [JsonIgnore]
    public bool IsValid => ConnectionProfile.IsValidHost(Host) && !Host.StartsWith('[') && Port is >= 1 and <= 65535;

    /// <summary>
    /// The gateway as the control and mstsc take it: the host, with the port whenever it isn't 443 (3389 included, which
    /// a computer's address leaves out), and an IPv6 address always in brackets with its port.
    /// </summary>
    [JsonIgnore]
    public string Address => Host.Contains(':') ? $"[{Host}]:{Port}" : Port == DefaultPort ? Host : $"{Host}:{Port}";

    /// <summary>
    /// Reads a gateway typed in the editor or found in an .rdp file: a computer name or IP address, optionally with
    /// :port (443 when it has none). Empty text is no gateway. Addresses are kept in the form RDCM saves for computers.
    /// </summary>
    public static bool TryParse(string? text, bool bypassForLocalAddresses, bool useGatewaySignInForComputer,
        out ProfileGateway? gateway)
    {
        gateway = null;
        var trimmed = text?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            return true;
        }
        if (!QuickConnectEndpoint.TryParse(trimmed, "", "", out var endpoint, out _))
        {
            return false;
        }
        gateway = new ProfileGateway
        {
            Host = endpoint.Host,
            Port = RdpFileImport.HasInlinePort(trimmed) ? endpoint.Port : DefaultPort,
            BypassForLocalAddresses = bypassForLocalAddresses,
            UseGatewaySignInForComputer = useGatewaySignInForComputer
        };
        return true;
    }
}
