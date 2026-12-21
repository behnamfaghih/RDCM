using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace RDCM;

public readonly record struct QuickConnectEndpoint(string Host, int Port, string Username)
{
    public string Address => ConnectionProfile.FormatAddress(Host, Port);

    public static bool TryParse(string computer, string port, string username, out QuickConnectEndpoint endpoint,
        out ProfileValidationIssue? issue)
    {
        endpoint = default;
        if (computer.Length > 270 || UnsafeText(computer))
        {
            issue = HostError();
            return false;
        }
        var host = computer.Trim();
        var colon = host.IndexOf(':');
        string? inlinePort = null;
        if (host.StartsWith('['))
        {
            var end = host.IndexOf(']');
            if (end < 0 || (end + 1 < host.Length && host[end + 1] != ':') ||
                !IPAddress.TryParse(host[1..end], out var ip) || ip.AddressFamily != AddressFamily.InterNetworkV6)
            {
                issue = HostError();
                return false;
            }
            inlinePort = end + 1 < host.Length ? host[(end + 2)..] : null;
            host = ip.ToString();
        }
        else if (colon >= 0 && colon == host.LastIndexOf(':'))
        {
            inlinePort = host[(colon + 1)..];
            host = host[..colon];
            if (host.ToLowerInvariant() is "rdp" or "file" or "http" or "https" or "powershell" or "cmd" ||
                inlinePort.Contains('/') || inlinePort.Contains('\\'))
            {
                issue = HostError();
                return false;
            }
        }

        if (!ConnectionProfile.IsValidHost(host))
        {
            issue = HostError();
            return false;
        }
        if (IPAddress.TryParse(host, out var address))
        {
            host = address.ToString();
        }

        if (UnsafeText(port) || inlinePort is not null && !string.IsNullOrWhiteSpace(port))
        {
            issue = new("port", "Enter the port in the computer field or the Port field.");
            return false;
        }
        var rawPort = inlinePort ?? port.Trim();
        var number = 3389;
        if ((inlinePort is not null || rawPort.Length > 0) &&
            (rawPort.Length > 5 || !int.TryParse(rawPort, NumberStyles.None, CultureInfo.InvariantCulture, out number) ||
             number is < 1 or > 65535))
        {
            issue = new("port", "Enter a port between 1 and 65535.");
            return false;
        }
        if (username.Length > 256 || UnsafeText(username))
        {
            issue = new("username", "Enter a username of up to 256 characters without control characters.");
            return false;
        }
        endpoint = new(host, number, username.Trim());
        issue = null;
        return true;
    }

    private static ProfileValidationIssue HostError() =>
        new("host", "Enter a computer name or IP address. Use brackets around IPv6 when adding a port.");

    private static bool UnsafeText(string text) =>
        text.Any(character => char.IsControl(character) || char.GetUnicodeCategory(character) == UnicodeCategory.Format);
}
