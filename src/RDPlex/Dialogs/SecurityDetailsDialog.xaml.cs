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
        MonitorLayout.LimitHeightToMonitorWorkArea(this);
        ScopeText.Text = "Client settings were read for this connection attempt. Policy is read again when RDPlex starts a new attempt.";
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

/// <summary>One observation row. Its text is the heading, so UI Automation never announces record syntax.</summary>
public sealed record SecurityDetailRow(string Name, string Description)
{
    public override string ToString() => Name;
}

public static class SecurityDetails
{
    public static IReadOnlyList<SecurityDetailRow> For(RdpSessionSnapshot snapshot)
    {
        var identity = snapshot.ServerAuthentication;
        var identityText = identity?.Effective switch
        {
            ServerAuthenticationMode.Off when identity.Source == ServerAuthenticationSource.MachinePolicy =>
                "Not enforced. Windows policy sets the level reported by the control. The connection can proceed without proving the remote identity. Ask your administrator about this policy.",
            ServerAuthenticationMode.Off =>
                "Not enforced. The control reports Off, so the connection can proceed without proving the remote identity.",
            ServerAuthenticationMode.Required =>
                "Enforced by the client configuration. The control requires successful server authentication.",
            ServerAuthenticationMode.WarnIfUnverified =>
                "Warning mode. A user can continue if server authentication fails.",
            _ => "Unknown. RDPlex could not confirm server identity enforcement."
        };
        var policy = identity?.PolicyState switch
        {
            PolicyReadState.Configured => $"Managed by Windows, {Level(identity.PolicySetting)}",
            PolicyReadState.NotConfigured => "Not configured",
            PolicyReadState.Invalid => "Unrecognized value",
            _ => "Unknown"
        };
        var source = identity?.Source switch
        {
            ServerAuthenticationSource.MachinePolicy when identity.Effective is null => "Windows policy present; enforcement unconfirmed",
            ServerAuthenticationSource.MachinePolicy => "Windows policy confirmed by native read-back",
            ServerAuthenticationSource.Application => "RDPlex request confirmed by the control",
            _ => "Native read-back or unknown"
        };
        var settings = snapshot.Security;
        var type = settings?.AuthenticationType switch
        {
            RdpAuthenticationType.None => "None reported",
            RdpAuthenticationType.Certificate => "Certificate",
            RdpAuthenticationType.Kerberos => "Kerberos",
            RdpAuthenticationType.CertificateAndKerberos => "Certificate and Kerberos",
            _ => "Unknown"
        };
        var rows = new List<SecurityDetailRow>
        {
            new("Server identity", $"{identityText}\nRequested: {Level(identity?.Requested ?? ServerAuthentication.RequestedMode)}. " +
                $"Control: {Level(identity?.ControlSetting)}. Windows policy: {policy}. Evidence: {source}."),
            new("Authentication", $"CredSSP support requested. Control setting: {OnOff(settings?.Native.CredSspSetting)}. " +
                $"Server authentication type reported after connect: {type}. NLA use and server requirement: Unknown."),
            new("Credential delegation", $"Saved credentials: {DescribePolicy(settings?.Native.Policy.SavedDelegation)}. " +
                $"Default credentials: {DescribePolicy(settings?.Native.Policy.DefaultDelegation)}. " +
                "These are local policy observations. Target-specific permission could not be confirmed."),
            new("Password saving policy", $"{DescribePolicy(settings?.Native.Policy.PasswordSaving)}. " + (settings is null ? "" :
                EmbeddedRdpControl.CredentialSavingAllowed(settings.Native.Policy.PasswordSaving)
                    ? "Windows may offer to remember the sign-in; remove it in Windows Credential Manager. "
                    : "Windows won't offer to remember the sign-in. ") + "RDPlex does not save passwords."),
            new("Future credential handoff", settings?.GetEligibility(snapshot) is { } eligibility
                ? $"{eligibility.Status}. {eligibility.Reason}" : "Unknown. No native attempt has reported security settings.")
        };
        if (settings is null || settings.Native.Resources.Count == 0)
        {
            rows.Add(new("Local resources", "Unknown. The control has not confirmed local resource settings for this attempt."));
        }
        else
        {
            rows.Add(new("Local resources", "The values below are client read-back. Remote-side policy and resource availability are unknown."));
            rows.AddRange(settings.Native.Resources.Select(resource => new SecurityDetailRow(resource.Name,
                $"Requested: {resource.Requested}. Control: {resource.DescribeControl()}." +
                (resource.RequestAccepted ? "" : " The requested change could not be confirmed."))));
        }
        return rows;
    }

    public static string Level(ServerAuthenticationMode? level) => level switch
    {
        ServerAuthenticationMode.Off => "Off",
        ServerAuthenticationMode.Required => "Required",
        ServerAuthenticationMode.WarnIfUnverified => "Warn",
        _ => "Unknown"
    };

    private static string OnOff(bool? value) => value switch { true => "On", false => "Off", _ => "Unknown" };

    private static string DescribePolicy(SecurityPolicyState? value) => value switch
    {
        SecurityPolicyState.NotConfigured => "Not configured",
        SecurityPolicyState.Managed => "Managed",
        SecurityPolicyState.Denied => "Denied",
        _ => "Unknown"
    };
}
