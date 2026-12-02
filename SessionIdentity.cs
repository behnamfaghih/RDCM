namespace RDCM;

public sealed record SessionIdentity(
    Guid SessionId,
    Guid? ProfileId,
    string Name,
    string Host,
    int Port,
    string Username,
    string Group,
    RdpLocalResources? LocalResources = null)
{
    public string Address => ConnectionProfile.FormatAddress(Host, Port);

    public bool IsTransient => ProfileId is null;

    public static SessionIdentity Capture(ConnectionProfile profile) =>
        new(Guid.NewGuid(), profile.Id, profile.Name, profile.Host, profile.Port, profile.Username, profile.Group, profile.LocalResources);

    public static SessionIdentity ForQuickConnect(QuickConnectEndpoint endpoint) =>
        new(Guid.NewGuid(), null, $"Quick Connect · {endpoint.Address}", endpoint.Host, endpoint.Port, endpoint.Username, "");

    public bool MatchesQuickConnect(QuickConnectEndpoint endpoint) =>
        IsTransient && Port == endpoint.Port &&
        string.Equals(Host, endpoint.Host, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Username, endpoint.Username, StringComparison.OrdinalIgnoreCase);

}
