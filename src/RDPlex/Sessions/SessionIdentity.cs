namespace RDCM;

public sealed record SessionIdentity(
    Guid SessionId,
    Guid? ProfileId,
    string Name,
    string Host,
    int Port,
    string Username,
    string Group,
    RdpLocalResources? LocalResources = null,
    string? Environment = null,
    bool AdminSession = false,
    ProfileGateway? Gateway = null,
    int? ReconnectAttempts = null)
{
    public string Address => ConnectionProfile.FormatAddress(Host, Port);

    public bool IsTransient => ProfileId is null;

    /// <summary>
    /// A15: the saved profile's environment label when the session started; always none for Quick Connect. B7: likewise
    /// whether it connects to the administrative session. B13: likewise the RD Gateway it goes through. B10: likewise
    /// how many times Remote Desktop may try to restore it.
    /// </summary>
    public static SessionIdentity Capture(ConnectionProfile profile) =>
        new(Guid.NewGuid(), profile.Id, profile.Name, profile.Host, profile.Port, profile.Username, profile.Group, profile.LocalResources,
            profile.Environment, profile.AdminSession, profile.Gateway, profile.ReconnectAttempts);

    public static SessionIdentity ForQuickConnect(QuickConnectEndpoint endpoint) =>
        new(Guid.NewGuid(), null, $"Quick Connect · {endpoint.Address}", endpoint.Host, endpoint.Port, endpoint.Username, "");

    public bool MatchesQuickConnect(QuickConnectEndpoint endpoint) =>
        IsTransient && Port == endpoint.Port &&
        string.Equals(Host, endpoint.Host, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Username, endpoint.Username, StringComparison.OrdinalIgnoreCase);

}
