using System.Globalization;
using System.IO;
using System.Xml;

namespace RDCM;

/// <summary>
/// A12 (TD-13): reads mRemoteNG connection files (confCons.xml, format 2.6 to 2.x: mRemoteNG 1.75 and later) as inert data, through the same
/// review as .rdp and .rdg files. Only Remote Desktop connections become profiles: name, computer, port, user name (with
/// its domain as DOMAIN\user), description as notes, the folder tree as Parent/Child groups, and the RD Gateway host and
/// usage where they map to RDCM's own gateway setting. Passwords and every other credential are never decrypted or kept;
/// only whether one was present is noted. The XML is read without a DTD or external resources, within size, depth,
/// element and attribute limits. Nothing is resolved or contacted, and the selected file is never changed.
/// </summary>
public static class MremotengFileImport
{
    public const int MaxFileBytes = 16 * 1024 * 1024;
    public const int MaxConnections = 1000;
    public const int MaxFolderDepth = 32;
    private const int MaxElementDepth = 64;
    private const int MaxElements = 200_000;
    // An mRemoteNG node writes every property and its inheritance flag, a few hundred attributes.
    private const int MaxAttributes = 1024;
    private const int MaxValueLength = 4096;
    private const int MaxNameLength = 128;
    private const int DefaultPort = 3389;
    private const string Namespace = "http://mremoteng.org";

    public const string TooLargeReason = "This mRemoteNG file is larger than 16 MiB, which RDPlex doesn't read.";
    public const string MalformedReason =
        "This file isn't well-formed mRemoteNG XML, or it declares a document type (DTD), so nothing in it is imported.";
    public const string NotMremotengReason = "This .xml file isn't an mRemoteNG connection file (confCons.xml).";
    public const string EncryptedReason =
        "mRemoteNG encrypted this whole file, and RDPlex never decrypts mRemoteNG data. In mRemoteNG, choose File > Export to File… " +
        "(an export is never encrypted as a whole, and you can untick Password there), then import the exported file.";
    public const string TooDeepReason = "The file nests its folders more than 32 levels deep, which RDPlex doesn't read.";
    public const string ElementsTooDeepReason = "The file nests its elements more than 64 levels deep, which RDPlex doesn't read.";
    public const string TooComplexReason =
        "The file has more elements or attributes than an mRemoteNG file holds, so RDPlex doesn't read it.";
    public const string TooManyReason = "The file has more than 1,000 connections. RDPlex imports up to 1,000 connections at a time.";
    public const string NoConnectionsReason = "The file has no connections.";
    public const string NoHostReason = "The connection has no computer name (Hostname).";
    public const string InvalidHostReason = "The connection's computer name isn't a valid computer name or IP address.";
    public const string InvalidPortReason = "The connection's port isn't a number between 1 and 65535.";
    public const string InheritReason =
        "The connection or one of its folders marks a setting as inherited in a way RDPlex can't read one way only.";
    public const string UnknownKindReason = "mRemoteNG stores this entry as neither a connection nor a folder.";
    public const string GatewayReason =
        "mRemoteNG connects to this computer through an RD Gateway whose settings RDPlex can't read one way only. Connecting directly could bypass the intended route.";
    public const string InvalidGatewayReason = "The RD Gateway server isn't a valid computer name or IP address.";
    public const string LoadBalanceReason =
        "mRemoteNG connects to this computer with load-balancing information, which RDPlex can't honour. Connecting directly could reach a different computer.";
    public const string VmConsoleReason =
        "mRemoteNG connects to this virtual machine's console through its Hyper-V host, which RDPlex can't honour. Connecting directly would reach the host instead.";
    public const string ProgramReason = "mRemoteNG starts a program on the remote computer instead of the desktop, which RDPlex doesn't run.";
    public const string TunnelReason =
        "mRemoteNG connects to this computer through an SSH tunnel, which RDPlex doesn't. Connecting directly could bypass the intended route.";
    public const string AddressProviderReason =
        "mRemoteNG looks up this computer's address through an external provider, such as Amazon Web Services, which RDPlex doesn't. The stored name may not be the computer mRemoteNG connects to.";
    public const string RedirectionReason =
        "mRemoteNG connects to this computer with connection-broker redirection, which RDPlex can't honour. Connecting directly could reach a different computer.";
    public const string ProtectedSignInReason =
        "mRemoteNG connects to this computer with Restricted Admin mode or Remote Credential Guard, which RDPlex doesn't offer. A normal connection would hand your sign-in to the computer.";
    public const string ProtocolNotStoredNote =
        "The file doesn't store the protocol, so RDPlex treats this as a Remote Desktop connection; mRemoteNG used its own default on the PC that saved the file.";
    public const string GatewayNotStoredNote =
        "The file doesn't store RD Gateway settings, so RDPlex connects directly; mRemoteNG used its own default on the PC that saved the file, which may name a gateway.";
    public const string DescriptionCutNote = "The description is cut to 4,096 characters.";
    public const string GatewaySignInNotStoredNote =
        "The file doesn't store which sign-in the RD Gateway uses, so Windows asks for the gateway sign-in separately; mRemoteNG used its own default on the PC that saved the file, usually the connection's own sign-in.";
    public const string GatewaySignInCategory = "RD Gateway sign-in";

    public static string SchemaReason(string version) => version == "unknown"
        ? "This file doesn't say which mRemoteNG format it was saved in, so RDPlex doesn't read it. Open and save it in mRemoteNG 1.75 or later, then import it again."
        : $"This file was saved in mRemoteNG's format {version}, which RDPlex doesn't read. Open and save it in mRemoteNG 1.75 or later, then import it again.";

    public static string ProtocolReason(string protocol) =>
        $"mRemoteNG connects to this computer with {protocol}, which RDPlex doesn't support: RDPlex opens Windows Remote Desktop connections only.";

    // The attributes RDCM reads or lists. Everything else on a node is passed over unread.
    private static readonly HashSet<string> Kept = new(StringComparer.Ordinal)
    {
        "Name", "Type", "Descr", "Hostname", "Protocol", "Port", "Username", "Domain", "ConnectToConsole",
        "RDGatewayUsageMethod", "RDGatewayHostname", "RDGatewayUseConnectionCredentials", "LoadBalanceInfo", "UseVmId",
        "StartProgram", "PreExtApp", "PostExtApp", "MacAddress", "UserField", "SSHTunnelConnectionName", "ExternalAddressProvider",
        "UseRedirectionServerName", "UseRestrictedAdmin", "UseRCG",
        "InheritDescription", "InheritProtocol", "InheritPort", "InheritUsername", "InheritDomain", "InheritPassword",
        "InheritUseConsoleSession", "InheritRDGatewayUsageMethod", "InheritRDGatewayHostname",
        "InheritRDGatewayUseConnectionCredentials", "InheritRDGatewayUsername", "InheritRDGatewayPassword",
        "InheritRDGatewayDomain", "InheritRDGatewayAccessToken", "InheritLoadBalanceInfo", "InheritUseVmId",
        "InheritPreExtApp", "InheritPostExtApp", "InheritMacAddress", "InheritUserField", "InheritSSHTunnelConnectionName",
        "InheritUseRedirectionServerName", "InheritUseRestrictedAdmin", "InheritUseRCG"
    };

    // Credentials: only whether the file holds a value is kept, never the value.
    private static readonly string[] Secrets =
        ["Password", "RDGatewayUsername", "RDGatewayPassword", "RDGatewayDomain", "RDGatewayAccessToken", "VNCProxyPassword"];

    // mRemoteNG's ProtocolType, written as its name (a number is read too), and how the review names it.
    private static readonly (string Name, int Number, string Shown)[] Protocols =
    [
        ("RDP", 0, "Remote Desktop"), ("VNC", 1, "VNC"), ("SSH1", 2, "SSH version 1"), ("SSH2", 3, "SSH version 2"),
        ("Telnet", 4, "Telnet"), ("Rlogin", 5, "Rlogin"), ("RAW", 6, "a raw socket"), ("HTTP", 7, "HTTP"), ("HTTPS", 8, "HTTPS"),
        ("ICA", 9, "Citrix ICA"), ("PowerShell", 10, "PowerShell remoting"), ("ARD", 11, "Apple Remote Desktop"),
        ("Terminal", 12, "a local terminal"), ("WSL", 13, "Windows Subsystem for Linux"), ("AnyDesk", 14, "AnyDesk"),
        ("IntApp", 20, "an external application")
    ];

    // Settings a connection can hold that RDCM lists in the review rather than applies: a non-empty value or "true".
    private static readonly (string Attribute, string Category)[] Listed =
    [
        ("ConnectToConsole", "connect to console"),
        ("PreExtApp", "external program before connecting"),
        ("PostExtApp", "external program after disconnecting"),
        ("MacAddress", "Wake-on-LAN MAC address"),
        ("UserField", "user field")
    ];

    // Settings RDCM leaves to its own sign-in, local resource and display settings, by the category the review names,
    // with mRemoteNG's defaults (1.76 and 1.78 differ for some): a value other than a default is listed for the row.
    private static readonly (string Attribute, string Category, string[] Defaults)[] Compared =
    [
        ("UseCredSsp", "sign-in and authentication", ["True"]),
        ("RDPAuthenticationLevel", "sign-in and authentication", ["NoAuth", "WarnOnFailedAuth"]),
        // mRemoteNG 1.77 and later can take the sign-in from a password vault.
        ("ExternalCredentialProvider", "sign-in and authentication", ["None"]),
        ("UserViaAPI", "sign-in and authentication", []),
        ("RedirectDiskDrives", "local resources", ["False", "None"]),
        ("RedirectPorts", "local resources", ["False"]),
        ("RedirectPrinters", "local resources", ["False"]),
        ("RedirectClipboard", "local resources", ["False"]),
        ("RedirectSmartCards", "local resources", ["False"]),
        ("RedirectSound", "local resources", ["DoNotPlay"]),
        ("SoundQuality", "local resources", ["Dynamic"]),
        ("RedirectAudioCapture", "local resources", ["False"]),
        ("RedirectKeys", "local resources", ["False"]),
        ("Colors", "display", ["Colors16Bit", "Colors32Bit"]),
        ("Resolution", "display", ["FitToWindow", "SmartSize"]),
        ("AutomaticResize", "display", ["True"]),
        ("DisplayWallpaper", "display", ["False"]),
        ("DisplayThemes", "display", ["False"]),
        ("EnableDesktopComposition", "display", ["False"]),
        ("DisableFullWindowDrag", "display", ["False"]),
        ("DisableMenuAnimations", "display", ["False"]),
        ("DisableCursorShadow", "display", ["False"]),
        ("DisableCursorBlinking", "display", ["False"]),
        ("CacheBitmaps", "display", ["False"]),
        ("RDPMinutesToIdleTimeout", "idle timeout", ["0"]),
        ("RDPAlertIdleTimeout", "idle timeout", ["False"]),
        ("RdpVersion", "Remote Desktop version", ["Highest"])
    ];

    private static readonly HashSet<string> ComparedNames =
        new(Compared.SelectMany(item => new[] { item.Attribute, "Inherit" + item.Attribute }), StringComparer.Ordinal);

    private enum Kind { Root, Container, Connection, Unknown }

    private sealed class Node(Kind kind, Node? parent)
    {
        public Kind Kind { get; } = kind;
        public Node? Parent { get; } = parent;
        public List<Node> Children { get; } = [];
        public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);
        public HashSet<string> SecretsPresent { get; } = new(StringComparer.Ordinal);
        public bool DescriptionCut { get; set; }
        public int Depth { get; init; }

        public string? this[string name] => Values.GetValueOrDefault(name);
    }

    /// <summary>Reads one selected mRemoteNG file without changing it.</summary>
    public static IReadOnlyList<RdpFileResult> Read(string path, string fileName)
    {
        byte[] data;
        try
        {
            // Read-only, and other programs may keep reading or writing: the selected file is never changed.
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > MaxFileBytes) return [Refused(fileName, TooLargeReason)];
            data = new byte[file.Length];
            file.ReadExactly(data);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException
                                              or ArgumentException or System.Security.SecurityException)
        {
            return [Refused(fileName, RdpFileImport.UnreadableReason)];
        }
        return Parse(fileName, data);
    }

    /// <summary>One result per connection in document order, then one row for what the file holds that isn't imported.</summary>
    public static IReadOnlyList<RdpFileResult> Parse(string fileName, byte[] data)
    {
        if (data.Length > MaxFileBytes) return [Refused(fileName, TooLargeReason)];
        Node root;
        try
        {
            var (loaded, refusal) = Load(data);
            if (refusal is not null) return [Refused(fileName, refusal)];
            root = loaded!;
        }
        catch (Exception exception) when (exception is XmlException or ArgumentException or InvalidOperationException)
        {
            return [Refused(fileName, MalformedReason)];
        }

        var connections = new List<Node>();
        var emptyFolders = 0;
        Collect(root, connections, ref emptyFolders);
        if (connections.Count == 0) return [Refused(fileName, NoConnectionsReason)];
        if (connections.Count > MaxConnections) return [Refused(fileName, TooManyReason)];

        var rootGroup = FileStem(fileName);
        var results = connections.Select((connection, index) => Connection(connection, index, fileName, rootGroup)).ToList();
        if (emptyFolders > 0)
            results.Add(Information(fileName, $"Not imported from this file: {(emptyFolders == 1 ? "1 empty folder" : $"{emptyFolders} empty folders")}."));
        return results;
    }

    // Streams the XML into a tree of nodes, keeping only allowlisted attributes. Returns a refusal for a file that isn't
    // mRemoteNG's, is encrypted whole, is in an unsupported format, nests too deeply or holds too much. A DTD, an entity
    // reference or malformed XML throws XmlException.
    private static (Node? Root, string? Refusal) Load(byte[] data)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = true,
            MaxCharactersInDocument = MaxFileBytes,
            CloseInput = true
        };
        using var reader = XmlReader.Create(new MemoryStream(data, writable: false), settings);
        Node? root = null;
        Node? current = null;
        var skipDepth = -1;
        var elements = 0;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.EndElement)
            {
                if (skipDepth < 0) current = current?.Parent;
                else if (reader.Depth == skipDepth) skipDepth = -1;
                continue;
            }
            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
            {
                // A fully encrypted file keeps its connections as text inside the root.
                if (current?.Kind == Kind.Root && skipDepth < 0) return (null, EncryptedReason);
                continue;
            }
            if (reader.NodeType != XmlNodeType.Element) continue;
            if (reader.Depth > MaxElementDepth) return (null, ElementsTooDeepReason);
            if (++elements > MaxElements || reader.AttributeCount > MaxAttributes) return (null, TooComplexReason);
            var empty = reader.IsEmptyElement;
            if (root is null)
            {
                if (reader.LocalName != "Connections" || reader.NamespaceURI is not ("" or Namespace)) return (null, NotMremotengReason);
                if (Bool(reader.GetAttribute("FullFileEncryption")) == true) return (null, EncryptedReason);
                if (!IsSupportedVersion(reader.GetAttribute("ConfVersion"), out var version)) return (null, SchemaReason(version));
                root = new Node(Kind.Root, null);
                if (empty) break;
                current = root;
                continue;
            }
            // Only Node elements make up the tree; anything else, and everything inside it, is passed over.
            if (skipDepth >= 0 || current is null || reader.LocalName != "Node" || reader.NamespaceURI is not ("" or Namespace))
            {
                if (skipDepth < 0 && !empty) skipDepth = reader.Depth;
                continue;
            }
            var type = reader.GetAttribute("Type");
            // mRemoteNG reads a node without a type as a connection.
            var kind = string.Equals(type, "Container", StringComparison.OrdinalIgnoreCase) ? Kind.Container
                : type is null || string.Equals(type, "Connection", StringComparison.OrdinalIgnoreCase) ? Kind.Connection
                : Kind.Unknown;
            var node = new Node(kind, current) { Depth = current.Depth + (kind == Kind.Container ? 1 : 0) };
            if (node.Depth > MaxFolderDepth) return (null, TooDeepReason);
            ReadAttributes(reader, node);
            current.Children.Add(node);
            if (empty) continue;
            // Only folders hold connections; anything inside a connection or an unknown entry is passed over.
            if (kind == Kind.Container) current = node;
            else skipDepth = reader.Depth;
        }
        return (root ?? throw new XmlException("No root element."), null);
    }

    private static void ReadAttributes(XmlReader reader, Node node)
    {
        if (!reader.MoveToFirstAttribute()) return;
        do
        {
            if (reader.NamespaceURI.Length != 0) continue;
            var name = reader.LocalName;
            if (Array.IndexOf(Secrets, name) >= 0)
            {
                // The value is only tested for emptiness here and never kept.
                if (reader.Value.Length > 0) node.SecretsPresent.Add(name);
            }
            else if (Kept.Contains(name) || ComparedNames.Contains(name))
            {
                // A value over the limit is never trusted as a name, host or port. A description is cut here, at a whole
                // character, so a long one shared by many connections is cleaned once per connection at most this long.
                var value = reader.Value;
                if (value.Length <= MaxValueLength) node.Values[name] = value;
                else if (name != "Descr") node.Values[name] = "\0";
                else
                {
                    node.Values[name] = value[..(char.IsHighSurrogate(value[MaxValueLength - 1]) ? MaxValueLength - 1 : MaxValueLength)];
                    node.DescriptionCut = true;
                }
            }
        } while (reader.MoveToNextAttribute());
        reader.MoveToElement();
    }

    private static bool IsSupportedVersion(string? text, out string version)
    {
        var trimmed = text?.Trim() ?? "";
        // Only a plain version number is repeated in the review; any other text is reported as unknown.
        version = trimmed.Length is > 0 and <= 8 && trimmed.All(character => character is (>= '0' and <= '9') or '.' or ',') ? trimmed : "unknown";
        // 2.6 is written by mRemoteNG 1.75 and 1.76, 2.7 to 2.9 by later versions with the same node layout. mRemoteNG
        // itself reads a comma as the decimal point.
        return decimal.TryParse(trimmed.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) &&
               number >= 2.6m && number < 3m;
    }

    private static void Collect(Node folder, List<Node> connections, ref int emptyFolders)
    {
        foreach (var child in folder.Children)
        {
            if (child.Kind != Kind.Container)
            {
                connections.Add(child);
                continue;
            }
            var before = connections.Count;
            Collect(child, connections, ref emptyFolders);
            if (connections.Count == before && !child.Children.Any(grandchild => grandchild.Kind == Kind.Container)) emptyFolders++;
        }
    }

    private static RdpFileResult Connection(Node connection, int index, string fileName, string rootGroup)
    {
        var shownName = Clean(connection["Name"]) is { Length: > 0 } name ? Truncate(name)
            : Clean(connection["Hostname"]) is { Length: > 0 } host ? Truncate(host)
            : $"Connection {index + 1}";
        var label = $"{shownName} ({fileName})";
        RdpFileResult Skip(string reason) => Refused(fileName, reason) with { RowLabel = label };

        if (connection.Kind == Kind.Unknown) return Skip(UnknownKindReason);
        var rowNotes = new List<string>();
        if (Resolve(connection, "Protocol", out var protocol) is not { } protocolStored) return Skip(InheritReason);
        if (!protocolStored) rowNotes.Add(ProtocolNotStoredNote);
        else if (Protocol(protocol) is var known && known?.Number != 0) return Skip(ProtocolReason(known?.Shown ?? "a protocol RDPlex doesn't know"));

        var hostText = connection["Hostname"]?.Trim();
        if (string.IsNullOrEmpty(hostText)) return Skip(NoHostReason);
        // As for an .rdp file: the same parser, so the saved host is the normalized one; a port belongs in the settings.
        if (!QuickConnectEndpoint.TryParse(hostText, "", "", out var endpoint, out _) || RdpFileImport.HasInlinePort(hostText) ||
            !ConnectionProfile.IsValidHost(endpoint.Host))
            return Skip(InvalidHostReason);

        if (Resolve(connection, "UseVmId", out var vm) is not { }) return Skip(InheritReason);
        if (Bool(vm) == true) return Skip(VmConsoleReason);
        if (Resolve(connection, "LoadBalanceInfo", out var balance) is not { }) return Skip(InheritReason);
        if (!string.IsNullOrWhiteSpace(balance)) return Skip(LoadBalanceReason);
        // mRemoteNG writes the start program as StartProgram, without an inheritance flag.
        if (!string.IsNullOrWhiteSpace(connection["StartProgram"])) return Skip(ProgramReason);
        if (Resolve(connection, "SSHTunnelConnectionName", out var tunnel) is not { }) return Skip(InheritReason);
        if (!string.IsNullOrWhiteSpace(tunnel)) return Skip(TunnelReason);
        if (connection["ExternalAddressProvider"]?.Trim() is { Length: > 0 } provider && provider != "0" &&
            !string.Equals(provider, "None", StringComparison.OrdinalIgnoreCase))
            return Skip(AddressProviderReason);
        if (Resolve(connection, "UseRedirectionServerName", out var redirection) is not { }) return Skip(InheritReason);
        if (Bool(redirection) == true) return Skip(RedirectionReason);
        if (Resolve(connection, "UseRestrictedAdmin", out var restricted) is not { } ||
            Resolve(connection, "UseRCG", out var guard) is not { })
            return Skip(InheritReason);
        if (Bool(restricted) == true || Bool(guard) == true) return Skip(ProtectedSignInReason);

        // mRemoteNG reads a missing port as 0 and connects to the protocol's own port, 3389 for Remote Desktop.
        if (Resolve(connection, "Port", out var portText) is not { } portStored) return Skip(InheritReason);
        var port = DefaultPort;
        if (portStored && portText?.Trim() != "0" && !TryPort(portText, out port)) return Skip(InvalidPortReason);

        var notApplied = new List<string>();
        if (Gateway(connection, rowNotes, notApplied, out var gateway) is { } gatewayProblem) return Skip(gatewayProblem);
        if (UserName(connection, hostText, out var username) is { } userProblem) return Skip(userProblem);
        if (Resolve(connection, "Descr", out var description, out var describedBy) is not { }) return Skip(InheritReason);
        // Line breaks are kept (notes hold several lines); each line is cleaned as a name is.
        var profileNotes = description is null ? ""
            : string.Join("\r\n", description.ReplaceLineEndings("\n").Split('\n').Select(RdpFileImport.SafeText)).Trim();
        if (describedBy?.DescriptionCut == true)
        {
            profileNotes = profileNotes.TrimEnd();
            rowNotes.Add(DescriptionCutNote);
        }

        var groupPath = Groups(connection, rootGroup, out var renamed, out var shortened);
        if (renamed) rowNotes.Add(RdgFileImport.GroupRenamedNote);
        if (shortened) rowNotes.Add(GroupPath.ShortenedNote);
        foreach (var (attribute, category) in Listed)
        {
            if (Resolve(connection, attribute, out var value) is not { }) return Skip(InheritReason);
            if (!string.IsNullOrWhiteSpace(value) && Bool(value) != false) notApplied.Add(category);
        }
        foreach (var (attribute, category, defaults) in Compared)
        {
            if (Resolve(connection, attribute, out var value) is not { } stored) return Skip(InheritReason);
            var setting = value?.Trim() ?? "";
            if (stored && setting.Length > 0 && !notApplied.Contains(category) &&
                !defaults.Any(standard => string.Equals(standard, setting, StringComparison.OrdinalIgnoreCase)))
                notApplied.Add(category);
        }
        if (gateway is not null) rowNotes.Insert(0, RdpFileImport.GatewayRouteNote(gateway));

        var profile = new ConnectionProfile
        {
            Name = Clean(connection["Name"]) is { Length: > 0 } named ? Truncate(named) : Truncate(endpoint.Host),
            Host = endpoint.Host, Port = port, Username = username, Notes = profileNotes, Group = groupPath, Gateway = gateway
        };
        return new RdpFileResult(fileName, profile, null)
        {
            RowLabel = label,
            FromMremoteng = true,
            NotApplied = notApplied,
            PasswordDiscarded = HasSecret(connection, "Password") || HasSecret(connection, "RDGatewayPassword"),
            Note = rowNotes.Count == 0 ? null : string.Join(" ", rowNotes)
        };
    }

    // B13: "Never" connects directly; "Always" and "Detect" (bypass for local addresses) name a gateway, which the review
    // adds only when chosen. Gateway credentials are never imported; a sign-in method other than the connection's own
    // ("Yes") or a separate one ("No") is listed.
    private static string? Gateway(Node connection, List<string> rowNotes, List<string> notApplied, out ProfileGateway? gateway)
    {
        gateway = null;
        if (Resolve(connection, "RDGatewayUsageMethod", out var usage) is not { } usageStored) return InheritReason;
        if (!usageStored)
        {
            rowNotes.Add(GatewayNotStoredNote);
            return null;
        }
        // RDGatewayUsageMethod: Never (0), Always (1), Detect (2, bypass for local addresses); a number is read too.
        var method = Enum(usage, ["Never", "Always", "Detect"]);
        if (method == 0) return null;
        if (method is null) return GatewayReason;
        var bypass = method == 2;
        if (Resolve(connection, "RDGatewayHostname", out var host) is not { } hostStored || !hostStored) return GatewayReason;
        if (Resolve(connection, "RDGatewayUseConnectionCredentials", out var credentials) is not { } credentialsStored) return InheritReason;
        if (!credentialsStored) rowNotes.Add(GatewaySignInNotStoredNote);
        // No (0): a separate gateway sign-in; Yes (1): the connection's own; smart card, an external credential provider or
        // an access token (2 to 4) are listed, and Windows asks which sign-in to use.
        var sign = Enum(credentials, ["No", "Yes", "SmartCard", "ExternalCredentialProvider", "AccessToken"]);
        var share = sign == 1;
        if (sign is not (0 or 1) && credentials is not null) notApplied.Add(GatewaySignInCategory);
        // Validated as written, as the computer name is: a hidden or control character refuses it rather than being removed.
        if (!ProfileGateway.TryParse(host?.Trim(), bypass, share, out var parsed) || parsed is null) return InvalidGatewayReason;
        if (HasSecret(connection, "RDGatewayUsername") || HasSecret(connection, "RDGatewayPassword") ||
            HasSecret(connection, "RDGatewayDomain") || HasSecret(connection, "RDGatewayAccessToken"))
            if (!notApplied.Contains(GatewaySignInCategory)) notApplied.Add(GatewaySignInCategory);
        gateway = parsed;
        return null;
    }

    // The user name as RDCM saves it: "DOMAIN\user" when mRemoteNG keeps the domain apart, as an .rdp import does.
    private static string? UserName(Node connection, string host, out string username)
    {
        username = "";
        if (Resolve(connection, "Username", out var user) is not { } || Resolve(connection, "Domain", out var domain) is not { })
            return InheritReason;
        var name = user?.Trim() ?? "";
        var realm = domain?.Trim() ?? "";
        if (name.Any(Unsafe) || realm.Any(Unsafe) || realm.Contains('\\') || realm.Contains('@')) return RdpFileImport.InvalidUserReason;
        username = name.Length == 0 ? "" : realm.Length == 0 || name.Contains('\\') || name.Contains('@') ? name : $"{realm}\\{name}";
        // The same limits as a user name in an .rdp file or Quick Connect.
        if (!QuickConnectEndpoint.TryParse(host, "", username, out var withUser, out _)) return RdpFileImport.InvalidUserReason;
        username = withUser.Username;
        return null;
    }

    private static bool Unsafe(char character) =>
        char.IsControl(character) || char.GetUnicodeCategory(character) is UnicodeCategory.Format or
            UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    /// <summary>
    /// The value a connection uses for an inheritable setting: its own unless its "Inherit…" flag is true, then its
    /// folder's, and so on. mRemoteNG ignores the flags of a node at the top of the file, so the chain ends there with
    /// that node's own value. True with the value when one is stored; false when the node the chain ends at doesn't store
    /// it (mRemoteNG then uses its own defaults); null when an "Inherit…" flag is neither true nor false.
    /// </summary>
    private static bool? Resolve(Node connection, string name, out string? value) => Resolve(connection, name, out value, out _);

    // The same, with the node the value comes from.
    private static bool? Resolve(Node connection, string name, out string? value, out Node? source)
    {
        value = null;
        source = null;
        for (var node = connection; node is { Kind: not Kind.Root }; node = node.Parent)
        {
            var top = node.Parent is not { Kind: not Kind.Root };
            if (!top)
            {
                var flag = node[InheritName(name)];
                var inherit = Bool(flag);
                if (flag is not null && inherit is null) return null;
                if (inherit == true) continue;
            }
            source = node;
            value = node[name];
            return value is not null;
        }
        return false;
    }

    // A secret counts where the connection takes it from, following its "Inherit…" flags.
    private static bool HasSecret(Node connection, string name)
    {
        for (var node = connection; node is { Kind: not Kind.Root }; node = node.Parent)
        {
            if (node.Parent is not { Kind: not Kind.Root } || Bool(node[InheritName(name)]) != true) return node.SecretsPresent.Contains(name);
        }
        return false;
    }

    // mRemoteNG names most flags "Inherit" + the setting; these two differ.
    private static string InheritName(string name) => name switch
    {
        "Descr" => "InheritDescription",
        "ConnectToConsole" => "InheritUseConsoleSession",
        _ => $"Inherit{name}"
    };

    private static (string Name, int Number, string Shown)? Protocol(string? text)
    {
        var trimmed = text?.Trim() ?? "";
        foreach (var protocol in Protocols)
        {
            if (string.Equals(trimmed, protocol.Name, StringComparison.OrdinalIgnoreCase) ||
                trimmed == protocol.Number.ToString(CultureInfo.InvariantCulture))
                return protocol;
        }
        return null;
    }

    // An mRemoteNG enum value written as its name or its number, as mRemoteNG reads it; null when it's neither.
    private static int? Enum(string? text, string[] names)
    {
        var trimmed = text?.Trim() ?? "";
        for (var index = 0; index < names.Length; index++)
        {
            if (string.Equals(trimmed, names[index], StringComparison.OrdinalIgnoreCase) ||
                trimmed == index.ToString(CultureInfo.InvariantCulture))
                return index;
        }
        return null;
    }

    private static bool? Bool(string? text) =>
        string.Equals(text?.Trim(), "true", StringComparison.OrdinalIgnoreCase) ? true
        : string.Equals(text?.Trim(), "false", StringComparison.OrdinalIgnoreCase) ? false
        : null;

    // "File/Folder/Subfolder" from the file down to the connection's folder.
    private static string Groups(Node connection, string rootGroup, out bool renamed, out bool shortened)
    {
        renamed = false;
        var folders = new List<Node>();
        for (var node = connection.Parent; node is { Kind: Kind.Container }; node = node.Parent) folders.Add(node);
        var parts = new List<string> { rootGroup };
        foreach (var folder in Enumerable.Reverse(folders))
        {
            var text = Clean(folder["Name"]);
            renamed |= text?.Contains(GroupPath.Separator) == true;
            var joined = string.Join('-', (text ?? "").Split(GroupPath.Separator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
            parts.Add(joined.Length == 0 ? "Unnamed folder" : Truncate(joined));
        }
        return GroupPath.FitImported(parts, out shortened);
    }

    private static bool TryPort(string? text, out int port)
    {
        port = 0;
        var trimmed = text?.Trim() ?? "";
        return trimmed.Length is > 0 and <= 5 && trimmed.All(char.IsAsciiDigit) &&
               int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535;
    }

    private static string? Clean(string? value) => value is null ? null : RdpFileImport.SafeText(value);

    // Never splits a surrogate pair.
    private static string Truncate(string value) => value.Length <= MaxNameLength ? value
        : value[..(char.IsHighSurrogate(value[MaxNameLength - 1]) ? MaxNameLength - 1 : MaxNameLength)].TrimEnd();

    private static string FileStem(string fileName)
    {
        var stem = fileName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ? fileName[..^4] : fileName;
        stem = Truncate(string.Join('-', stem.Split(GroupPath.Separator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)));
        return stem.Length == 0 ? "Imported from mRemoteNG" : stem;
    }

    private static RdpFileResult Refused(string fileName, string reason) =>
        new(fileName, null, reason) { RowLabel = fileName, FromMremoteng = true };

    private static RdpFileResult Information(string fileName, string text) => Refused(fileName, text) with { IsInformation = true };
}
