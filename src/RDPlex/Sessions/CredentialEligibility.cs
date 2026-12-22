namespace RDCM;

public enum Evidence { Unknown, No, Yes }
public enum CredentialEligibilityStatus { Unknown, Blocked, Eligible }

/// <summary>Ephemeral authorization context for a hypothetical handoff to exactly one native attempt.</summary>
public sealed record CredentialAttemptBinding(Guid? ProfileId, Guid AttemptId, int Generation, string Host,
    int Port, string Username, bool IsCurrent = true)
{
    // This object contains an address and user name. Keep them out of exception or diagnostic formatting.
    public override string ToString() => nameof(CredentialAttemptBinding);
}

public sealed record CredentialHandoffEvidence(Evidence IdentityVerified, Evidence CredSspInUse,
    Evidence DelegationPermitted, Evidence SavingPermitted, Evidence NativeHandoffSupported);

public sealed record CredentialEligibilityResult(CredentialEligibilityStatus Status, string Reason);

public static class CredentialEligibility
{
    public static CredentialEligibilityResult Evaluate(CredentialAttemptBinding approved, CredentialAttemptBinding current,
        CredentialHandoffEvidence proof)
    {
        if (approved.ProfileId is null || current.ProfileId is null)
        {
            return new(CredentialEligibilityStatus.Blocked, "Quick Connect has no saved connection binding.");
        }
        if (!current.IsCurrent || !approved.IsCurrent || current.AttemptId == Guid.Empty ||
            current.Generation <= 0 || current.AttemptId != approved.AttemptId || current.Generation != approved.Generation)
        {
            return new(CredentialEligibilityStatus.Blocked, "The connection attempt or native control is no longer current.");
        }
        if (approved.ProfileId == Guid.Empty || current.ProfileId != approved.ProfileId ||
            !ConnectionProfile.IsValidHost(current.Host) || current.Port is < 1 or > 65535 ||
            string.IsNullOrWhiteSpace(current.Username) || ConnectionProfile.ContainsLineBreak(current.Username) ||
            !string.Equals(current.Host, approved.Host, StringComparison.OrdinalIgnoreCase) || current.Port != approved.Port ||
            !string.Equals(current.Username, approved.Username, StringComparison.Ordinal))
        {
            return new(CredentialEligibilityStatus.Blocked, "The endpoint, port, username or connection binding is invalid or changed.");
        }
        (Evidence Observed, string Setting)[] required =
        [
            (proof.IdentityVerified, "server identity verification"),
            (proof.CredSspInUse, "CredSSP negotiation"),
            (proof.DelegationPermitted, "credential delegation policy"),
            (proof.SavingPermitted, "password-saving policy"),
            (proof.NativeHandoffSupported, "supported native credential handoff")
        ];
        var denied = required.FirstOrDefault(item => item.Observed == Evidence.No);
        if (denied.Setting is not null)
        {
            return new(CredentialEligibilityStatus.Blocked, $"Requirement not met: {denied.Setting}.");
        }
        var uncertain = required.FirstOrDefault(item => item.Observed != Evidence.Yes);
        return uncertain.Setting is not null
            ? new(CredentialEligibilityStatus.Unknown, $"Could not verify {uncertain.Setting}.")
            : new(CredentialEligibilityStatus.Eligible, "All required evidence matches this attempt.");
    }
}
