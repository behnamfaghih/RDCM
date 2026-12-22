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
        ScopeText.Text = "As read for this connection attempt. RDPlex reads Windows' policies again for each new attempt.";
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
            PolicyReadState.Configured => $"set by your organization to {Level(identity.PolicySetting)}",
            PolicyReadState.NotConfigured => "not set",
            PolicyReadState.Invalid => "set to a value RDPlex doesn't know",
            _ => "unknown"
        };
        var source = identity?.Source switch
        {
            ServerAuthenticationSource.MachinePolicy when identity.Effective is null => "A Windows policy is set, but its effect couldn't be confirmed.",
            ServerAuthenticationSource.MachinePolicy => "The Windows policy is in effect.",
            ServerAuthenticationSource.Application => "RDPlex's request is in effect.",
            _ => "What is in effect couldn't be confirmed."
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
            new("Server identity", $"{identityText}\n{source} RDPlex asked for {Level(identity?.Requested ?? ServerAuthentication.RequestedMode)}; " +
                $"Remote Desktop reports {Level(identity?.ControlSetting)}. Windows policy: {policy}."),
            new("Authentication", $"The server's identity was checked with: {type}. " +
                $"RDPlex asks for Network Level Authentication (CredSSP); Remote Desktop reports {OnOff(settings?.Native.CredSspSetting)}. " +
                "Whether the server requires it isn't reported."),
            new("Credential delegation", $"Saved credentials: {DescribePolicy(settings?.Native.Policy.SavedDelegation)}. " +
                $"Default credentials: {DescribePolicy(settings?.Native.Policy.DefaultDelegation)}. " +
                "These are the policies of this PC. Whether they allow this computer couldn't be confirmed."),
            new("Password saving policy", $"{DescribePolicy(settings?.Native.Policy.PasswordSaving)}. " + (settings is null ? "" :
                EmbeddedRdpControl.CredentialSavingAllowed(settings.Native.Policy.PasswordSaving)
                    ? "Windows may offer to remember the sign-in; remove it in Windows Credential Manager. "
                    : "Windows won't offer to remember the sign-in. ") + "RDPlex does not save passwords.")
        };
        if (settings is null || settings.Native.Resources.Count == 0)
        {
            rows.Add(new("Local resources", "Unknown. Remote Desktop hasn't confirmed the settings of this attempt."));
        }
        else
        {
            rows.Add(new("Local resources", "What this PC offers to the remote computer. The remote computer may allow less."));
            rows.AddRange(settings.Native.Resources.Select(resource => new SecurityDetailRow(resource.Name,
                $"RDPlex asked for {resource.Requested}; Remote Desktop reports {resource.DescribeControl()}." +
                (resource.RequestAccepted ? "" : " The change couldn't be confirmed."))));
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
