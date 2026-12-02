using System.IO;
using System.Security;
using Microsoft.Win32;

namespace RDCM;

public enum PolicyReadState { NotConfigured, Configured, Invalid, Unreadable }

public readonly record struct PolicyDword(PolicyReadState State, int? Value = null)
{
    public static PolicyDword From(object? value, int maximum) => value switch
    {
        null => new(PolicyReadState.NotConfigured),
        int number when number >= 0 && number <= maximum => new(PolicyReadState.Configured, number),
        _ => new(PolicyReadState.Invalid)
    };
}

public enum SecurityPolicyState { Unknown, NotConfigured, Managed, Denied }

public sealed record WindowsRdpPolicy(PolicyDword ServerIdentity, SecurityPolicyState PasswordSaving,
    SecurityPolicyState SavedDelegation, SecurityPolicyState DefaultDelegation)
{
    private const string TerminalServices = @"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services";
    private const string Delegation = @"SOFTWARE\Policies\Microsoft\Windows\CredentialsDelegation";

    public static WindowsRdpPolicy Read() => Read(ReadValue, ReadUniversalDeny);

    public static WindowsRdpPolicy Read(Func<RegistryHive, string, string, int, PolicyDword> read,
        Func<string, bool?> readUniversalDeny)
    {
        var identity = read(RegistryHive.LocalMachine, TerminalServices, "AuthenticationLevel", 2);
        var machine = read(RegistryHive.LocalMachine, TerminalServices, "DisablePasswordSaving", 1);
        var user = read(RegistryHive.CurrentUser, TerminalServices, "DisablePasswordSaving", 1);
        return new(identity, AssessPasswordSaving(machine, user),
            ReadDelegation("AllowSavedCredentials", "AllowSavedCredentialsWhenNTLMOnly", "DenySavedCredentials"),
            ReadDelegation("AllowDefaultCredentials", "AllowDefCredentialsWhenNTLMOnly", "DenyDefaultCredentials"));

        SecurityPolicyState ReadDelegation(string allow, string allowNtlm, string deny)
        {
            var denyPolicy = read(RegistryHive.LocalMachine, Delegation, deny, 1);
            var universalDeny = denyPolicy.Value == 1 ? readUniversalDeny(deny) : false;
            return universalDeny is null ? SecurityPolicyState.Unknown : AssessDelegation(
                [read(RegistryHive.LocalMachine, Delegation, allow, 1),
                 read(RegistryHive.LocalMachine, Delegation, allowNtlm, 1), denyPolicy], universalDeny.Value);
        }
    }

    public static SecurityPolicyState AssessPasswordSaving(PolicyDword machine, PolicyDword user)
    {
        // Both scopes are documented. Conflicting or unreadable values do not establish permission.
        if (machine.State is PolicyReadState.Invalid or PolicyReadState.Unreadable ||
            user.State is PolicyReadState.Invalid or PolicyReadState.Unreadable ||
            machine.Value is int left && user.Value is int right && left != right)
        {
            return SecurityPolicyState.Unknown;
        }
        return (machine.Value ?? user.Value) switch
        {
            1 => SecurityPolicyState.Denied,
            0 => SecurityPolicyState.Managed,
            _ => SecurityPolicyState.NotConfigured
        };
    }

    public static SecurityPolicyState AssessDelegation(IReadOnlyList<PolicyDword> observations, bool universalDeny)
    {
        if (universalDeny) return SecurityPolicyState.Denied;
        if (observations.Any(value => value.State is PolicyReadState.Invalid or PolicyReadState.Unreadable))
        {
            return SecurityPolicyState.Unknown;
        }
        return observations.Any(value => value.State == PolicyReadState.Configured)
            ? SecurityPolicyState.Managed : SecurityPolicyState.NotConfigured;
    }

    private static bool? ReadUniversalDeny(string deny)
    {
        try
        {
            using var denyList = Registry.LocalMachine.OpenSubKey($@"{Delegation}\{deny}", writable: false);
            // The universal RDP deny is decisive without inferring a target's canonical SPN or negotiated protocol.
            return denyList is null || denyList.ValueCount > 1024 ? null : denyList.GetValueNames()
                .Any(name => denyList.GetValueKind(name) == RegistryValueKind.String &&
                    string.Equals((string?)denyList.GetValue(name), "TERMSRV/*", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception error) when (error is IOException or SecurityException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static PolicyDword ReadValue(RegistryHive hive, string path, string name, int maximum)
    {
        try
        {
            var root = hive == RegistryHive.LocalMachine ? Registry.LocalMachine : Registry.CurrentUser;
            using var key = root.OpenSubKey(path, writable: false);
            return PolicyDword.From(key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames), maximum);
        }
        catch (Exception error) when (error is IOException or SecurityException or UnauthorizedAccessException)
        {
            return new(PolicyReadState.Unreadable);
        }
    }
}
