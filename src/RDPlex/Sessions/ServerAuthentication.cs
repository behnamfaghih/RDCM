namespace RDCM;

/// <summary>
/// Remote Desktop server authentication (IMsRdpClientAdvancedSettings4.AuthenticationLevel; the same values are
/// used by the "Configure server authentication for client" policy).
/// </summary>
public enum ServerAuthenticationMode
{
    /// <summary>0: connect without verifying the server's identity ("Always connect, even if authentication fails").</summary>
    Off = 0,

    /// <summary>1: connect only if the server's identity is verified ("Do not connect if authentication fails").</summary>
    Required = 1,

    /// <summary>2: verify the server; if that fails, ask the user ("Warn me if authentication fails").</summary>
    WarnIfUnverified = 2
}

public enum ServerAuthenticationSource
{
    /// <summary>The level RDCM requested is in effect.</summary>
    Application,

    /// <summary>The machine policy "Configure server authentication for client" decides the level.</summary>
    MachinePolicy,

    /// <summary>Remote Desktop didn't apply the requested level and no policy explains why.</summary>
    Unexplained
}

/// <summary>What RDCM asked for, and what Remote Desktop will actually do, for one connection attempt.</summary>
public sealed record ServerAuthenticationStatus(
    ServerAuthenticationMode Requested,
    ServerAuthenticationMode? Effective,
    ServerAuthenticationSource Source,
    ServerAuthenticationMode? ControlSetting = null,
    ServerAuthenticationMode? PolicySetting = null,
    PolicyReadState PolicyState = PolicyReadState.NotConfigured)
{
    /// <summary>Server identity checks are weaker than requested (or couldn't be confirmed).</summary>
    public bool IsWeakened => Effective is not { } effective || Strength(effective) < Strength(Requested);

    public string Describe() => Effective switch
    {
        null => "Unknown: whether the computer's identity is checked could not be confirmed",
        ServerAuthenticationMode.Off when Source == ServerAuthenticationSource.MachinePolicy =>
            "Off: a policy on this PC connects even if the computer's identity can't be verified",
        ServerAuthenticationMode.Off => "Off: checking the computer's identity is not enforced",
        ServerAuthenticationMode.Required => "Required: connects only when the computer's identity is verified",
        _ => "Warn: asks before connecting to a computer whose identity can't be verified"
    };

    private static int Strength(ServerAuthenticationMode mode) => mode switch
    {
        ServerAuthenticationMode.Required => 2,
        ServerAuthenticationMode.WarnIfUnverified => 1,
        _ => 0
    };
}

public static class ServerAuthentication
{
    /// <summary>RDCM asks Remote Desktop to verify the server and to warn the user when it can't.</summary>
    public const ServerAuthenticationMode RequestedMode = ServerAuthenticationMode.WarnIfUnverified;

    public static ServerAuthenticationStatus Evaluate(ServerAuthenticationMode requested, int? controlReadBack, int? machinePolicy) =>
        Evaluate(requested, controlReadBack, PolicyDword.From(machinePolicy, 2));

    /// <summary>Reports configuration evidence. A disagreement does not establish the enforced level.</summary>
    public static ServerAuthenticationStatus Evaluate(ServerAuthenticationMode requested, int? controlReadBack, PolicyDword machinePolicy)
    {
        var control = ToMode(controlReadBack);
        var policy = ToMode(machinePolicy.Value);
        if (machinePolicy.State == PolicyReadState.Configured && policy.HasValue)
        {
            return new(requested, control == policy ? policy : null, ServerAuthenticationSource.MachinePolicy,
                control, policy, machinePolicy.State);
        }
        // A weak setting is actionable even if policy cannot be read. Uncertainty cannot imply enforcement.
        var effective = machinePolicy.State == PolicyReadState.NotConfigured || control == ServerAuthenticationMode.Off
            ? control : null;
        var source = machinePolicy.State == PolicyReadState.NotConfigured && effective == requested
            ? ServerAuthenticationSource.Application : ServerAuthenticationSource.Unexplained;
        return new(requested, effective, source, control, null, machinePolicy.State);
    }

    private static ServerAuthenticationMode? ToMode(int? value) => value is 0 or 1 or 2 ? (ServerAuthenticationMode)value : null;
}
