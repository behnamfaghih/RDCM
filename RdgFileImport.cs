using System.Globalization;
using System.IO;
using System.Xml;

namespace RDCM;

/// <summary>
/// A1b (TD-03, reopened for 2.3): reads Remote Desktop Connection Manager (.rdg) files as inert data. Only server names,
/// display names, the ports the file stores and the group tree become profiles, reviewed exactly like .rdp files.
/// Credential elements are passed over by name and their values are never read; smart groups and every other RDCMan
/// setting are listed in the review, not applied. The XML is read without a DTD, entities or external resources, and
/// within size, depth and server limits. Nothing is resolved or contacted.
/// </summary>
public static class RdgFileImport
{
    public const int MaxFileBytes = 16 * 1024 * 1024;
    public const int MaxServers = 1000;
    public const int MaxGroupDepth = 16;
    private const int MaxElementDepth = 64;
    private const int MaxTextLength = 1024;
    private const int MaxNameLength = 128;
    private const int DefaultPort = 3389;

    public const string TooLargeReason = "This .rdg file is larger than 16 MiB, which RDCM doesn't read.";
    public const string MalformedReason =
        "This file isn't well-formed RDCMan XML, or it declares a document type (DTD), so nothing in it is imported.";
    public const string NotRdcmanReason = "This file isn't a Remote Desktop Connection Manager (.rdg) file.";
    public const string TooDeepReason = "The file nests its groups more than 16 levels deep, which RDCM doesn't read.";
    public const string TooManyReason = "The file has more than 1,000 servers. RDCM imports up to 1,000 connections at a time.";
    public const string TooManyForImportReason =
        "Importing this file would bring this import above 1,000 connections. Import it on its own.";
    public const string NoServersReason = "The file has no servers.";
    public const string NoNameReason = "The server has no computer name.";
    public const string InvalidNameReason = "The server name isn't a valid computer name or IP address.";
    public const string InvalidPortReason = "The server's port isn't a number between 1 and 65535.";
    public const string ConflictReason =
        "The server or one of its groups has more than one value for the same setting, so it could be read more than one way.";
    public const string GatewayReason =
        "RDCMan connects to this server through a Remote Desktop gateway, which RDCM can't honour. Connecting directly could bypass the intended route.";
    public const string LoadBalanceReason =
        "RDCMan connects to this server with load-balancing information, which RDCM can't honour. Connecting directly could reach a different server.";
    public const string ProgramReason = "RDCMan starts a program on this server instead of the desktop, which RDCM doesn't run.";
    public const string PortNotStoredNote =
        "The file doesn't store a port, so RDCM uses 3389; RDCMan used its own default on the PC that saved the file.";
    public const string GroupRenamedNote = "A group name with “/” is shown with “-”, because RDCM uses “/” between group levels.";

    public static string SchemaReason(string version) =>
        $"This file was saved in RDCMan's format {version}, which RDCM doesn't read. Open and save it in RDCMan 2.7 or later, then import it again.";

    // The categories a row can list, in the order they're listed, and the settings elements that put them there.
    private static readonly (string Category, string[] Elements)[] Categories =
    [
        ("sign-in and credentials", ["logonCredentials", "securitySettings"]),
        ("gateway settings", ["gatewaySettings"]),
        ("connection options", []),
        ("display", ["remoteDesktop", "displaySettings"]),
        ("local resources", ["localResources"]),
        ("comment", [])
    ];

    // Children of connectionSettings that RDCM reads; any other child is a connection option it doesn't apply.
    private static readonly HashSet<string> ReadConnectionSettings = new(StringComparer.Ordinal) { "port", "loadBalanceInfo", "startProgram" };

    private sealed class Node(string name, string? inherit, Node? parent)
    {
        public string Name { get; } = name;
        public string? Inherit { get; } = inherit;
        public Node? Parent { get; } = parent;
        public List<Node> Children { get; } = [];
        public System.Text.StringBuilder? Text { get; set; }
        public bool TextTooLong { get; set; }

        public IEnumerable<Node> Named(string name) => Children.Where(child => child.Name == name);

        // RDCMan writes inherit="FromParent" for settings taken from the parent; such an element holds nothing.
        public bool IsExplicit => !string.Equals(Inherit, "FromParent", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reads one selected .rdg file without changing it.</summary>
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

    /// <summary>One result per server in document order, then one row for what the file holds that isn't imported.</summary>
    public static IReadOnlyList<RdpFileResult> Parse(string fileName, byte[] data)
    {
        if (data.Length > MaxFileBytes) return [Refused(fileName, TooLargeReason)];
        Node root;
        try
        {
            if (Load(data) is not { } loaded) return [Refused(fileName, TooDeepReason)];
            root = loaded;
        }
        catch (XmlException)
        {
            return [Refused(fileName, MalformedReason)];
        }

        if (root.Name != "RDCMan") return [Refused(fileName, NotRdcmanReason)];
        var files = root.Named("file").ToList();
        if (files.Count != 1) return [Refused(fileName, NotRdcmanReason)];
        var file = files[0];
        if (!IsSupportedSchema(root, out var version)) return [Refused(fileName, SchemaReason(version))];

        var servers = new List<Node>();
        var smartGroups = 0;
        var emptyGroups = 0;
        if (!Collect(file, 0, servers, ref smartGroups, ref emptyGroups)) return [Refused(fileName, TooDeepReason)];
        if (servers.Count == 0) return [Refused(fileName, NoServersReason)];
        if (servers.Count > MaxServers) return [Refused(fileName, TooManyReason)];

        var rootGroup = GroupName(OnlyChild(Properties(file), "name"), out var rootRenamed) ?? FileStem(fileName);
        var results = servers.Select((server, index) => Server(server, index, fileName, rootGroup, rootRenamed)).ToList();
        if (FileRow(root, file, smartGroups, emptyGroups) is { } notImported) results.Add(Refused(fileName, notImported));
        return results;
    }

    // Streams the XML into a tree of element names, keeping text only for the values RDCM reads. Returns null when the
    // file nests too deeply. A DTD, an entity reference or malformed XML throws XmlException.
    private static Node? Load(byte[] data)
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
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    if (reader.Depth > MaxElementDepth) return null;
                    var node = new Node(reader.LocalName, reader.GetAttribute("inherit"), current);
                    if (current is null)
                    {
                        root = node;
                        if (reader.GetAttribute("schemaVersion") is { } schema) node.Text = new(schema.Length > 16 ? schema[..16] : schema);
                    }
                    else
                    {
                        current.Children.Add(node);
                        if (KeepsText(node)) node.Text = new();
                    }
                    if (!reader.IsEmptyElement) current = node;
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace:
                    // Only allowlisted values are ever read; a credential's text is passed over unread.
                    if (current is { Parent: not null, Text: { } text })
                    {
                        var value = reader.Value;
                        if (text.Length + value.Length > MaxTextLength) current.TextTooLong = true;
                        else text.Append(value);
                    }
                    break;
                case XmlNodeType.EndElement:
                    current = current?.Parent;
                    break;
            }
        }
        return root ?? throw new XmlException("No root element.");
    }

    private static bool KeepsText(Node node) => (node.Parent?.Name, node.Name) switch
    {
        ("properties", "name" or "displayName") => true,
        ("connectionSettings", "port" or "loadBalanceInfo" or "startProgram") => true,
        ("gatewaySettings", "enabled") => true,
        _ => false
    };

    private static bool IsSupportedSchema(Node root, out string version)
    {
        var text = root.Text?.ToString().Trim();
        version = string.IsNullOrEmpty(text) ? "unknown" : RdpFileImport.SafeText(text);
        if (version.Length == 0) version = "unknown";
        return text == "3";
    }

    // Lists the servers of the file and its groups (never those of a smart group) and counts what isn't imported.
    private static bool Collect(Node container, int depth, List<Node> servers, ref int smartGroups, ref int emptyGroups)
    {
        foreach (var child in container.Children)
        {
            switch (child.Name)
            {
                case "server":
                    servers.Add(child);
                    break;
                case "group":
                    if (depth + 1 > MaxGroupDepth) return false;
                    var before = servers.Count;
                    if (!Collect(child, depth + 1, servers, ref smartGroups, ref emptyGroups)) return false;
                    if (servers.Count == before && !child.Named("group").Any()) emptyGroups++;
                    break;
                case "smartGroup":
                    smartGroups++;
                    break;
            }
        }
        return true;
    }

    private static RdpFileResult Server(Node server, int index, string fileName, string rootGroup, bool rootRenamed)
    {
        var properties = server.Named("properties").ToList();
        var names = properties.Count == 1 ? properties[0].Named("name").ToList() : [];
        var displays = properties.Count == 1 ? properties[0].Named("displayName").ToList() : [];
        var shownName = Clean(displays is [var display] ? Value(display) : null) is { Length: > 0 } shown ? Truncate(shown)
            : Clean(names is [var named] ? Value(named) : null) is { Length: > 0 } host ? Truncate(host)
            : $"Server {index + 1}";
        var label = $"{shownName} ({fileName})";
        RdpFileResult Skip(string reason) => Refused(fileName, reason) with { RowLabel = label };

        if (properties.Count > 1 || names.Count > 1 || displays.Count > 1) return Skip(ConflictReason);
        var hostText = names is [var nameNode] ? Value(nameNode)?.Trim() : null;
        if (string.IsNullOrEmpty(hostText)) return Skip(NoNameReason);
        if (!ConnectionProfile.IsValidHost(hostText)) return Skip(InvalidNameReason);

        var chain = Chain(server).ToList();
        if (Groups(chain, rootGroup, out var renamed) is not { } groupPath) return Skip(ConflictReason);
        if (!Effective(chain, "gatewaySettings", out var gateway) || !Effective(chain, "connectionSettings", out var connection))
            return Skip(ConflictReason);
        if (gateway is not null && UsesGateway(gateway)) return Skip(GatewayReason);

        var port = DefaultPort;
        var portStored = false;
        if (connection is not null)
        {
            if (ReadConnectionSettings.Any(setting => connection.Named(setting).Count() > 1)) return Skip(ConflictReason);
            if (connection.Named("loadBalanceInfo").Any(node => !string.IsNullOrWhiteSpace(Value(node)))) return Skip(LoadBalanceReason);
            if (connection.Named("startProgram").Any(node => !string.IsNullOrWhiteSpace(Value(node)))) return Skip(ProgramReason);
            if (connection.Named("port").SingleOrDefault() is { } portNode)
            {
                if (!TryPort(Value(portNode), out port)) return Skip(InvalidPortReason);
                portStored = true;
            }
        }

        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (category, elements) in Categories)
        {
            if (chain.Any(node => node.Children.Any(child => elements.Contains(child.Name) && child.IsExplicit && child.Children.Count > 0)))
                listed.Add(category);
        }
        if (connection is not null && connection.Children.Any(child => !ReadConnectionSettings.Contains(child.Name))) listed.Add("connection options");
        if (properties[0].Named("comment").Any()) listed.Add("comment");

        var notes = new List<string>();
        if (!portStored) notes.Add(PortNotStoredNote);
        if (renamed || rootRenamed) notes.Add(GroupRenamedNote);
        var profile = new ConnectionProfile { Name = shownName, Host = hostText, Port = port, Group = groupPath };
        return new RdpFileResult(fileName, profile, null)
        {
            RowLabel = label,
            FromRdg = true,
            NotApplied = Categories.Select(category => category.Category).Where(listed.Contains).ToArray(),
            PasswordDiscarded = HasPassword(chain),
            Note = notes.Count == 0 ? null : string.Join(" ", notes)
        };
    }

    // The server, then each group above it, then the file.
    private static IEnumerable<Node> Chain(Node server)
    {
        for (var node = server; node is not null && node.Name != "RDCMan"; node = node.Parent) yield return node;
    }

    // The nearest explicit settings element of this kind, or null when the file stores none. False when one level holds two.
    private static bool Effective(List<Node> chain, string kind, out Node? effective)
    {
        effective = null;
        foreach (var node in chain)
        {
            var explicitOnes = node.Named(kind).Where(child => child.IsExplicit).ToList();
            if (explicitOnes.Count > 1) return false;
            if (explicitOnes.Count == 1)
            {
                effective = explicitOnes[0];
                return true;
            }
        }
        return true;
    }

    // Only one stored "False" turns the gateway off; any other stored value, or more than one, counts as using it.
    private static bool UsesGateway(Node gateway)
    {
        var enabled = gateway.Named("enabled").ToList();
        return enabled.Count switch
        {
            0 => false,
            1 => !string.Equals(Value(enabled[0])?.Trim(), "False", StringComparison.OrdinalIgnoreCase),
            _ => true
        };
    }

    // Matched by element name only; the password's value is never read.
    private static bool HasPassword(List<Node> chain) =>
        chain.Any(node => node.Children.Any(child => child.Name is "logonCredentials" or "gatewaySettings" && child.Named("password").Any())) ||
        chain[^1].Named("credentialsProfiles").Any(profiles => profiles.Children.Any(profile => profile.Named("password").Any()));

    // "File/Group/Subgroup" from the file down to the server's group, or null when a group has conflicting names.
    private static string? Groups(List<Node> chain, string rootGroup, out bool renamed)
    {
        renamed = false;
        var parts = new List<string> { rootGroup };
        foreach (var group in chain.Where(node => node.Name == "group").Reverse())
        {
            var properties = group.Named("properties").ToList();
            var names = properties.Count == 1 ? properties[0].Named("name").ToList() : [];
            if (properties.Count > 1 || names.Count > 1) return null;
            parts.Add(GroupName(names.SingleOrDefault(), out var changed) ?? "Unnamed group");
            renamed |= changed;
        }
        return string.Join(GroupPath.Separator, parts);
    }

    private static string? GroupName(Node? name, out bool renamed)
    {
        var text = Clean(name is null ? null : Value(name));
        renamed = text?.Contains(GroupPath.Separator) == true;
        if (string.IsNullOrEmpty(text)) return null;
        var joined = string.Join('-', text.Split(GroupPath.Separator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        return joined.Length == 0 ? null : Truncate(joined);
    }

    private static string? FileRow(Node root, Node file, int smartGroups, int emptyGroups)
    {
        var parts = new List<string>();
        if (smartGroups > 0) parts.Add(smartGroups == 1 ? "1 smart group" : $"{smartGroups} smart groups");
        if (emptyGroups > 0) parts.Add(emptyGroups == 1 ? "1 empty group" : $"{emptyGroups} empty groups");
        if (file.Named("credentialsProfiles").Any(profiles => profiles.Children.Count > 0)) parts.Add("saved credential profiles");
        if (file.Named("encryptionSettings").Any(settings => settings.Children.Count > 0)) parts.Add("password encryption settings");
        var lists = new[] { ("connected", "connected"), ("favorites", "favourites"), ("recentlyUsed", "recently used") }
            .Where(list => root.Named(list.Item1).Any(element => element.Children.Count > 0)).Select(list => list.Item2).ToList();
        if (lists.Count > 0) parts.Add($"RDCMan's {Join(lists, serial: false)} list{(lists.Count == 1 ? "" : "s")}");
        return parts.Count == 0 ? null : $"Not imported from this file: {Join(parts, serial: true)}.";
    }

    private static string Join(List<string> parts, bool serial) => parts.Count switch
    {
        1 => parts[0],
        2 => $"{parts[0]} and {parts[1]}",
        _ => $"{string.Join(", ", parts.Take(parts.Count - 1))}{(serial ? "," : "")} and {parts[^1]}"
    };

    private static bool TryPort(string? text, out int port)
    {
        port = 0;
        var trimmed = text?.Trim() ?? "";
        return trimmed.Length is > 0 and <= 5 && trimmed.All(char.IsAsciiDigit) &&
               int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535;
    }

    private static Node? Properties(Node node) => node.Named("properties").FirstOrDefault();

    private static Node? OnlyChild(Node? properties, string name) => properties?.Named(name).ToList() is [var only] ? only : null;

    // A value with child elements or over the length limit is never trusted: it can't be a name or a port.
    private static string? Value(Node node) => node.TextTooLong || node.Children.Count > 0 ? "\0" : node.Text?.ToString();

    private static string? Clean(string? value) => value is null ? null : RdpFileImport.SafeText(value);

    private static string Truncate(string value) => value.Length > MaxNameLength ? value[..MaxNameLength].TrimEnd() : value;

    private static string FileStem(string fileName)
    {
        var stem = fileName.EndsWith(".rdg", StringComparison.OrdinalIgnoreCase) ? fileName[..^4] : fileName;
        stem = Truncate(string.Join('-', stem.Split(GroupPath.Separator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)));
        return stem.Length == 0 ? "Imported from RDCMan" : stem;
    }

    private static RdpFileResult Refused(string fileName, string reason) =>
        new(fileName, null, reason) { RowLabel = fileName, FromRdg = true };
}
