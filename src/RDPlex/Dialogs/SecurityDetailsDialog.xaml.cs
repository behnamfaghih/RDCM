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
        // As in the session's tab, a Quick Connect session isn't named by its address.
        var connection = snapshot.Identity.IsTransient ? "This Quick Connect session" : $"{snapshot.Identity.Name} ({snapshot.Identity.Address})";
        if (SecurityDetails.IsUnreported(snapshot))
        {
            ScopeText.Text = connection;
            DetailsCard.Visibility = Visibility.Collapsed;
            NothingReported.Visibility = Visibility.Visible;
            SecurityCopyButton.Visibility = Visibility.Collapsed;
            Loaded += (_, _) => CloseButton.Focus();
            return;
        }
        ScopeText.Text = $"{connection}, as read for this connection attempt.";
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
            AutomationProperties.SetName(SecurityCopyButton, "Copied without private information");
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            SecurityCopyButton.Content = "Try copying again";
            AutomationProperties.SetName(SecurityCopyButton, "Try copying again. The clipboard wasn't available.");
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
                ("You're asked when it can't be proved.", "You can still connect then."),
            _ => ("Unknown.", "RDPlex couldn't confirm whether the computer's identity is checked.")
        };
        var policyNote = identity?.PolicyState switch
        {
            PolicyReadState.Unreadable => " Whether a Windows policy is set couldn't be read.",
            PolicyReadState.Invalid => " A Windows policy is set to a value RDPlex doesn't know.",
            PolicyReadState.NotConfigured => " No Windows policy is set.",
            _ => ""
        };
        var decidedBy = identity?.Source switch
        {
            ServerAuthenticationSource.MachinePolicy when identity.Effective is null =>
                $"A Windows policy says to {Describe(identity.PolicySetting)}, but its effect couldn't be confirmed.",
            // The policy's effect is told with its warning.
            ServerAuthenticationSource.MachinePolicy when identity.Effective == ServerAuthenticationMode.Off => "",
            ServerAuthenticationSource.MachinePolicy => "A Windows policy decides this.",
            ServerAuthenticationSource.Application => "RDPlex decides this; no Windows policy is set.",
            _ => $"What decides this isn't known.{policyNote}"
        };
        // Said only when it adds something: it isn't what RDPlex asked for, or the outcome isn't known.
        var setting = identity switch
        {
            null => "",
            { ControlSetting: null } => "Remote Desktop's setting couldn't be read.",
            { ControlSetting: { } control } when control != identity.Requested =>
                $"RDPlex asked Remote Desktop to {Describe(identity.Requested)}, and its setting is to {Describe(control)}.",
            { Effective: null } => $"Remote Desktop's setting is to {Describe(identity.ControlSetting)}.",
            _ => ""
        };
        var proof = settings?.AuthenticationType switch
        {
            RdpAuthenticationType.None => "None reported.",
            RdpAuthenticationType.Certificate => "A certificate.",
            RdpAuthenticationType.Kerberos => "Kerberos.",
            RdpAuthenticationType.CertificateAndKerberos => "A certificate and Kerberos.",
            _ => "Unknown."
        };
        var (savedPolicy, ownPolicy) = (native?.Policy.SavedDelegation, native?.Policy.DefaultDelegation);
        var (saved, own) = (DescribePolicy(savedPolicy), DescribePolicy(ownPolicy));
        var rows = new List<SecurityDetailRow>
        {
            new("Computer's identity", checking, string.Join(' ', new[] { meaning, decidedBy, setting }.Where(text => text.Length > 0))),
            new("Reported identity method", proof, "It doesn't say whether the computer proved its identity."),
            new("Network Level Authentication", $"{Asked(native?.CredSspSetting)}.", "Whether the connection used it, or the computer requires it, isn't reported."),
            savedPolicy == SecurityPolicyState.NotConfigured && ownPolicy == SecurityPolicyState.NotConfigured
                ? new("Passing your sign-in on", "No Windows policy is set.", "Windows' own rules decide it.")
                : new("Passing your sign-in on", saved == own ? $"{saved}." : $"Saved sign-ins: {saved}. This PC's sign-in: {own}.",
                    "Windows' policies decide it. Whether they allow the remote computer isn't known."),
            new("Password saving policy", $"{DescribePolicy(native?.Policy.PasswordSaving)}.", (native is null ? "" :
                EmbeddedRdpControl.CredentialSavingAllowed(native.Policy.PasswordSaving)
                    ? "Windows may offer to remember the sign-in; remove it in Windows Credential Manager. "
                    : "Windows won't offer to remember the sign-in. ") + "RDPlex never stores passwords.")
        };
        if (native is null || native.Resources.Count == 0)
        {
            rows.Add(new("Shared with the session", "Unknown.", "Remote Desktop hasn't confirmed what this attempt shares."));
        }
        else
        {
            var unconfirmed = native.Resources.Where(resource => !resource.RequestAccepted).Select(resource => resource.Name).ToArray();
            rows.Add(new("Shared with the session", string.Join(" · ", native.Resources.Select(resource => $"{resource.Name}: {resource.DescribeControl()}")),
                (unconfirmed.Length == 0 ? "" : $"What RDPlex asked for couldn't be confirmed for {string.Join(", ", unconfirmed)}. ") + "The remote computer may allow less."));
        }
        return rows;
    }

    private static string Describe(ServerAuthenticationMode? level) => level switch
    {
        ServerAuthenticationMode.Off => "connect without proof",
        ServerAuthenticationMode.Required => "connect only with proof",
        ServerAuthenticationMode.WarnIfUnverified => "ask when there's no proof",
        _ => "do something it doesn't name"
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
        SecurityPolicyState.NotConfigured => "No Windows policy is set",
        SecurityPolicyState.Managed => "Managed",
        SecurityPolicyState.Denied => "Denied",
        _ => "Unknown"
    };
}
