using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Serialization;

namespace RDCM;

/// <summary>
/// A13: Wake-on-LAN for a saved connection's computer: its network card's MAC address, and where the magic packet goes (an
/// IPv4 broadcast address and a UDP port). RDPlex only sends the packet when asked; the computer's network card and firmware
/// decide whether it wakes.
/// </summary>
public sealed record ProfileWakeOnLan
{
    public const string DefaultBroadcastAddress = "255.255.255.255";
    public const int DefaultPort = 9;
    public const string MacLimits =
        "Enter the network card's MAC address: 12 hexadecimal digits, such as 00-00-5E-00-53-01 or 00:00:5E:00:53:01.";
    public const string MacNeeded = "Enter the network card's MAC address, or clear the broadcast address.";
    public const string BroadcastLimits = "Enter an IPv4 broadcast address, such as 192.0.2.255, with :port only if it isn't 9.";
    public const string Limits =
        "Wake-on-LAN needs the network card's MAC address (12 hexadecimal digits), an IPv4 broadcast address and a port from 1 to 65535.";

    private readonly string _macAddress = "";

    /// <summary>The MAC address as Windows shows it (AA-BB-CC-DD-EE-FF); any form <see cref="TryParseMac"/> accepts is kept so.</summary>
    public string MacAddress
    {
        get => _macAddress;
        init => _macAddress = TryParseMac(value, out var normalised) ? normalised : value ?? "";
    }

    public string BroadcastAddress { get; init; } = DefaultBroadcastAddress;

    public int Port { get; init; } = DefaultPort;

    [JsonIgnore]
    public bool IsValid => TryParseMac(MacAddress, out var normalised) && normalised == MacAddress &&
        IsBroadcastAddress(BroadcastAddress) && Port is >= 1 and <= 65535;

    /// <summary>The editor's broadcast field: empty for 255.255.255.255 on port 9, otherwise the address, with :port only if it isn't 9.</summary>
    [JsonIgnore]
    public string Destination => BroadcastAddress == DefaultBroadcastAddress && Port == DefaultPort ? ""
        : Port == DefaultPort ? BroadcastAddress : $"{BroadcastAddress}:{Port.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>One line for reviews and duplicate details: "none", or the MAC address and where the packet goes.</summary>
    internal static string Describe(ProfileWakeOnLan? wake) => wake is null ? "none"
        : $"{wake.MacAddress} via {wake.BroadcastAddress}:{wake.Port.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>
    /// Reads a MAC address as people copy it: AA-BB-CC-DD-EE-FF (Windows), AA:BB:CC:DD:EE:FF, AABB.CCDD.EEFF (Cisco) or 12
    /// hexadecimal digits, in either case. A group or broadcast address, or all zeros, is no network card's.
    /// </summary>
    public static bool TryParseMac(string? text, out string normalised)
    {
        normalised = "";
        var trimmed = text?.Trim() ?? "";
        var digits = trimmed.Length switch
        {
            12 => trimmed,
            17 when trimmed[2] is ':' or '-' && SeparatedEvery(trimmed, trimmed[2], 2) => trimmed.Replace(trimmed[2].ToString(), ""),
            14 when SeparatedEvery(trimmed, '.', 4) => trimmed.Replace(".", ""),
            _ => ""
        };
        if (digits.Length != 12 || !digits.All(char.IsAsciiHexDigit)) return false;
        var bytes = Convert.FromHexString(digits);
        // The group bit is set in every multicast and broadcast address, and in no network card's own.
        if ((bytes[0] & 1) != 0 || bytes.All(value => value == 0)) return false;
        normalised = string.Join('-', bytes.Select(value => value.ToString("X2", CultureInfo.InvariantCulture)));
        return true;
    }

    // Groups of width hexadecimal digits, each but the last followed by the same separator.
    private static bool SeparatedEvery(string text, char separator, int width)
    {
        for (var index = width; index < text.Length; index += width + 1)
        {
            if (text[index] != separator) return false;
        }
        return true;
    }

    /// <summary>A dotted IPv4 address with four decimal parts and no leading zeros (so none reads as octal), other than 0.0.0.0.</summary>
    public static bool IsBroadcastAddress(string? text)
    {
        var parts = text?.Split('.');
        return parts is { Length: 4 } && text != "0.0.0.0" && parts.All(part =>
            part.Length is >= 1 and <= 3 && part.All(char.IsAsciiDigit) && (part.Length == 1 || part[0] != '0') &&
            int.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture) <= 255);
    }

    /// <summary>The magic packet for a MAC address: six 0xFF bytes, then the address 16 times (102 bytes).</summary>
    public static byte[] MagicPacket(string macAddress)
    {
        if (!TryParseMac(macAddress, out var normalised)) throw new ArgumentException(MacLimits, nameof(macAddress));
        var mac = Convert.FromHexString(normalised.Replace("-", ""));
        var packet = new byte[6 + 16 * mac.Length];
        packet.AsSpan(0, 6).Fill(0xFF);
        for (var copy = 0; copy < 16; copy++) mac.CopyTo(packet, 6 + copy * mac.Length);
        return packet;
    }

    /// <summary>
    /// Reads the editor's two fields. Both empty is no Wake-on-LAN. An empty broadcast field is 255.255.255.255 on port 9;
    /// otherwise an IPv4 address with :port only if it isn't 9. A field that doesn't read gets its message.
    /// </summary>
    internal static ProfileWakeOnLan? Read(string? mac, string? destination, out string? macError, out string? destinationError)
    {
        macError = null;
        destinationError = null;
        var macText = mac?.Trim() ?? "";
        var destinationText = destination?.Trim() ?? "";
        if (macText.Length == 0)
        {
            if (destinationText.Length > 0) macError = MacNeeded;
            return null;
        }
        if (!TryParseMac(macText, out var normalised))
        {
            macError = MacLimits;
            return null;
        }
        if (destinationText.Length == 0) return new ProfileWakeOnLan { MacAddress = normalised };
        var colon = destinationText.IndexOf(':');
        var address = colon < 0 ? destinationText : destinationText[..colon];
        var portText = colon < 0 ? "" : destinationText[(colon + 1)..];
        var port = DefaultPort;
        if (!IsBroadcastAddress(address) || colon >= 0 && (portText.Length is < 1 or > 5 || !portText.All(char.IsAsciiDigit) ||
                !int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535))
        {
            destinationError = BroadcastLimits;
            return null;
        }
        return new ProfileWakeOnLan { MacAddress = normalised, BroadcastAddress = address, Port = port };
    }
}

/// <summary>A13: sends a connection's magic packet. The window uses <see cref="SystemWakeOnLanSender"/>; checks record instead.</summary>
public interface IWakeOnLanSender
{
    /// <summary>Sends the packet; returns null once it's sent, or a plain message when it couldn't be. Never throws.</summary>
    string? Send(ProfileWakeOnLan wake);
}

/// <summary>
/// A13: the magic packet over UDP with in-box sockets, <see cref="Repeats"/> times from one socket allowed to broadcast.
/// Ordinary user rights do; Windows allows outbound UDP, so no firewall change is needed. Nothing is logged: exception text
/// can name an address.
/// </summary>
public sealed class SystemWakeOnLanSender(Action<byte[], IPEndPoint, int>? send = null) : IWakeOnLanSender
{
    /// <summary>A few copies, as Wake-on-LAN tools send, in case one is lost; a computer that's awake ignores them.</summary>
    public const int Repeats = 3;

    public const string NoRoute =
        "The wake-up packet couldn't be sent: there's no network route to the broadcast address. Check your network connection and the broadcast address.";

    public const string NotSent = "The wake-up packet couldn't be sent. Check your network connection and the broadcast address.";

    private readonly Action<byte[], IPEndPoint, int> _send = send ?? SendTo;

    public string? Send(ProfileWakeOnLan wake)
    {
        if (!wake.IsValid) return ProfileWakeOnLan.Limits;
        try
        {
            _send(ProfileWakeOnLan.MagicPacket(wake.MacAddress), new IPEndPoint(IPAddress.Parse(wake.BroadcastAddress), wake.Port), Repeats);
            return null;
        }
        catch (SocketException exception)
        {
            return exception.SocketErrorCode is SocketError.NetworkUnreachable or SocketError.HostUnreachable or
                SocketError.NetworkDown or SocketError.AddressNotAvailable ? NoRoute : NotSent;
        }
        catch (Exception)
        {
            return NotSent;
        }
    }

    private static void SendTo(byte[] packet, IPEndPoint destination, int times)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { EnableBroadcast = true };
        for (var i = 0; i < times; i++) socket.SendTo(packet, destination);
    }
}
