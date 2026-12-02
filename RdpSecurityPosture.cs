namespace RDCM;

public enum RdpAuthenticationType { None, Certificate, Kerberos, CertificateAndKerberos }

public sealed record NativeSecurityObservation(int Generation, bool? CredSspSetting,
    WindowsRdpPolicy Policy, IReadOnlyList<RdpResourceObservation> Resources,
    ServerAuthenticationStatus? IdentitySetting = null);

/// <summary>A value snapshot for one attempt. It carries no endpoint, user or device names.</summary>
public sealed record RdpSecurityPosture(Guid AttemptId, NativeSecurityObservation Native, RdpAuthenticationType? AuthenticationType)
{
    public CredentialEligibilityResult GetEligibility(RdpSessionSnapshot snapshot)
    {
        if (snapshot.Security is not { } current || current.AttemptId != AttemptId ||
            current.Native.Generation != Native.Generation)
        {
            return new(CredentialEligibilityStatus.Blocked, "The connection attempt or native control is no longer current.");
        }
        var identity = snapshot.Identity;
        var binding = new CredentialAttemptBinding(identity.ProfileId, AttemptId, Native.Generation,
            identity.Host, identity.Port, identity.Username,
            snapshot.State is RdpSessionState.Connecting or RdpSessionState.Connected);
        var identityEvidence = snapshot.ServerAuthentication is
            { Effective: ServerAuthenticationMode.Off } or { PolicySetting: ServerAuthenticationMode.Off }
            ? Evidence.No : Evidence.Unknown;
        return CredentialEligibility.Evaluate(binding, binding, new CredentialHandoffEvidence(identityEvidence,
            Native.CredSspSetting == false ? Evidence.No : Evidence.Unknown,
            Native.Policy.SavedDelegation == SecurityPolicyState.Denied ? Evidence.No : Evidence.Unknown,
            Native.Policy.PasswordSaving == SecurityPolicyState.Denied ? Evidence.No : Evidence.Unknown,
            Evidence.No)); // No verified pre-authentication handoff is available in this package.
    }
}
