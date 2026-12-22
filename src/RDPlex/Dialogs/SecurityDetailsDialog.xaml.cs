using System.Windows;
using System.Windows.Automation;

namespace RDCM;

public partial class SecurityDetailsDialog : Window
{
    private readonly RdpSessionSnapshot _snapshot;

    public SecurityDetailsDialog(RdpSessionSnapshot snapshot)
    {
        _snapshot = snapshot;
        InitializeComponent();
        ThemeManager.TrackWindow(this);
        WindowPlacer.TrackDialog(this);
        ScopeText.Text = SecurityDetails.IsUnreported(snapshot)
            ? "Remote Desktop hasn't reported anything for this attempt yet. Open this again when the session is connected."
            : "As read for this connection attempt. RDPlex reads Windows' policies again for each new attempt.";
        DetailsRows.ItemsSource = SecurityDetails.For(snapshot);
        Loaded += (_, _) => DetailsScroll.Focus();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(RdpDiagnosticReport.Build(_snapshot, DateTimeOffset.UtcNow,
                typeof(SecurityDetailsDialog).Assembly.GetName().Version?.ToString() ?? "Unknown", Environment.OSVersion.VersionString));
            SecurityCopyButton.Content = "Copied";
            AutomationProperties.SetName(SecurityCopyButton, "Sanitized diagnostics copied");
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            SecurityCopyButton.Content = "Try copying again";
            AutomationProperties.SetName(SecurityCopyButton, "Clipboard unavailable. Try copying sanitized diagnostics again.");
        }
    }
}

/// <summary>One observation row: its value, and one line that explains it. Its text is the name, so UI Automation never announces record syntax.</summary>
public sealed record SecurityDetailRow(string Name, string Value, string Explanation = "")
{
    public string Description => Explanation.Length == 0 ? Value : $"{Value} {Explanation}";
    public override string ToString() => Name;
}

public static class SecurityDetails
{
    /// <summary>Whether nothing about the session itself has been read yet; this PC's policies can still be known.</summary>
    internal static bool IsUnreported(RdpSessionSnapshot snapshot) =>
        snapshot.Security is null && snapshot.ServerAuthentication?.Effective is null;

    public static IReadOnlyList<SecurityDetailRow> For(RdpSessionSnapshot snapshot)
    {
        var identity = snapshot.ServerAuthentication;
        var settings = snapshot.Security;
        var native = settings?.Native;
        var (checking, meaning) = identity?.Effective switch
        {
            ServerAuthenticationMode.Off when identity.Source == ServerAuthenticationSource.MachinePolicy =>
                ("Not enforced.", "A Windows policy turns this check off, so you can be connected without proof that this is the right computer. Ask your administrator about it."),
            ServerAuthenticationMode.Off =>
                ("Not enforced.", "You can be connected without proof that this is the right computer."),
            ServerAuthenticationMode.Required =>
                ("Required.", "Remote Desktop connects only when the computer proves its identity."),
            ServerAuthenticationMode.WarnIfUnverified =>
                ("Not required.", "When the computer can't prove its identity, you're asked, and you can still connect."),
            _ => ("Unknown.", "RDPlex couldn't confirm whether the computer's identity is checked.")
        };
        var policy = identity?.PolicyState switch
        {
            PolicyReadState.Configured => $"{Describe(identity.PolicySetting)}, set by your organization",
            PolicyReadState.NotConfigured => "not set",
            PolicyReadState.Invalid => "set to a value RDPlex doesn't know",
            _ => "unknown"
        };
        var source = identity?.Source switch
        {
            ServerAuthenticationSource.MachinePolicy when identity.Effective is null => "A Windows policy, but its effect couldn't be confirmed.",
            ServerAuthenticationSource.MachinePolicy => "A Windows policy.",
            ServerAuthenticationSource.Application => "RDPlex.",
            _ => "Unknown."
        };
        var proof = settings?.AuthenticationType switch
        {
            RdpAuthenticationType.None => "None reported.",
            RdpAuthenticationType.Certificate => "A certificate.",
            RdpAuthenticationType.Kerberos => "Kerberos.",
            RdpAuthenticationType.CertificateAndKerberos => "A certificate and Kerberos.",
            _ => "Unknown."
        };
        var rows = new List<SecurityDetailRow>
        {
            new("Computer's identity", checking, meaning),
            new("Decided by", source, $"RDPlex's request: {Describe(identity?.Requested ?? ServerAuthentication.RequestedMode)}. " +
                $"Remote Desktop's setting: {Describe(identity?.ControlSetting)}. Windows policy: {policy}."),
            new("Reported identity method", proof, "What Remote Desktop reports about this attempt. It doesn't say whether the computer proved its identity."),
            new("Network Level Authentication", $"{Asked(native?.CredSspSetting)}.", "RDPlex always asks for it. Whether the connection used it, or the computer requires it, isn't reported."),
            new("Credential delegation", $"Saved sign-ins: {DescribePolicy(native?.Policy.SavedDelegation)}. " +
                $"This PC's sign-in: {DescribePolicy(native?.Policy.DefaultDelegation)}.",
                "What this PC's policies say about passing on a sign-in. Whether they allow this computer couldn't be confirmed."),
            new("Password saving policy", $"{DescribePolicy(native?.Policy.PasswordSaving)}.", (native is null ? "" :
                EmbeddedRdpControl.CredentialSavingAllowed(native.Policy.PasswordSaving)
                    ? "Windows may offer to remember the sign-in; remove it in Windows Credential Manager. "
                    : "Windows won't offer to remember the sign-in. ") + "RDPlex does not save passwords.")
        };
        if (native is null || native.Resources.Count == 0)
        {
            rows.Add(new("Local resources", "Unknown.", "Remote Desktop hasn't confirmed what this attempt shares."));
        }
        else
        {
            rows.AddRange(native.Resources.Select(resource => new SecurityDetailRow(resource.Name, $"{resource.DescribeControl()}.",
                $"RDPlex asked for {resource.Requested}." + (resource.RequestAccepted ? "" : " The change couldn't be confirmed."))));
            rows.Add(new("Remote computer", "It may allow less than this PC offers."));
        }
        return rows;
    }

    private static string Describe(ServerAuthenticationMode? level) => level switch
    {
        ServerAuthenticationMode.Off => "connect without proof",
        ServerAuthenticationMode.Required => "connect only with proof",
        ServerAuthenticationMode.WarnIfUnverified => "ask when there's no proof",
        _ => "unknown"
    };

    /// <summary>As the diagnostic report writes it.</summary>
    public static string Level(ServerAuthenticationMode? level) => level switch
    {
        ServerAuthenticationMode.Off => "Off",
        ServerAuthenticationMode.Required => "Required",
        ServerAuthenticationMode.WarnIfUnverified => "Warn",
        _ => "Unknown"
    };

    // The setting that was read back says what is asked for, not what the connection used.
    private static string Asked(bool? value) => value switch { true => "Requested", false => "Reported as off", _ => "Unknown" };

    private static string DescribePolicy(SecurityPolicyState? value) => value switch
    {
        SecurityPolicyState.NotConfigured => "Not configured",
        SecurityPolicyState.Managed => "Managed",
        SecurityPolicyState.Denied => "Denied",
        _ => "Unknown"
    };
}
