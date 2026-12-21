using System.Globalization;
using System.IO;
using System.Text;

namespace RDCM;

/// <summary>One selected file after parsing: a proposed profile, or the reason it is skipped.</summary>
public sealed record RdpFileResult(string FileName, ConnectionProfile? Profile, string? SkipReason)
{
    /// <summary>Setting categories present in the file that RDCM deliberately does not apply.</summary>
    public IReadOnlyList<string> NotApplied { get; init; } = [];
    public bool PasswordDiscarded { get; init; }
    public bool Signed { get; init; }
    public int IgnoredCount { get; init; }
    public string? RenamedFrom { get; init; }
    /// <summary>The review's label for a skipped row; an .rdg file has one row per server.</summary>
    public string? RowLabel { get; init; }
    /// <summary>A sentence the review adds to the row, such as a port the .rdg file doesn't store.</summary>
    public string? Note { get; init; }
    public bool FromRdg { get; init; }
    /// <summary>A12: a row from an mRemoteNG connection file (confCons.xml), one per connection.</summary>
    public bool FromMremoteng { get; init; }
    /// <summary>A row that only says what a file holds that isn't imported; it isn't counted as a skipped connection.</summary>
    public bool IsInformation { get; init; }
}

/// <summary>
/// Reads Microsoft Remote Desktop (.rdp) files as inert data (TD-02). Only an allowlist (address, port, username,
/// domain, and a name from the file name) becomes a profile. Nothing is executed, resolved or logged, and a saved
/// password line is discarded by name before its value is touched.
/// </summary>
public static class RdpFileImport
{
    public const int MaxFiles = 1000;
    public const int MaxFileBytes = 1024 * 1024;
    private const int MaxNameLength = 128;

    public const string TooManyReason = "RDPlex imports up to 1,000 files at a time. Import the rest separately.";
    public const string NotRdpReason = "Not an .rdp, .rdg or mRemoteNG .xml file. Import an RDPlex .json export on its own.";
    public const string LineBreakReason =
        "The file has a stray line break or control character, so its settings could be read more than one way.";
    public const string FolderReason = "Folders aren't imported. Choose or drop the .rdp files themselves.";
    public const string UnreadableReason = "This file could not be read. Check file access and try again.";
    public const string TooLargeReason = "This file is larger than 1 MiB, which no Remote Desktop connection file needs.";
    public const string NotTextReason = "Not a text file RDPlex can read.";
    public const string NoAddressReason = "The file has no computer address (full address).";
    public const string InvalidAddressReason = "The computer address (full address) isn't a valid computer name or IP address.";
    public const string InvalidPortReason = "The server port isn't a number between 1 and 65535.";
    public const string PortConflictReason = "The port in full address differs from server port.";
    public const string InvalidUserReason = "The username or domain isn't valid.";
    public const string RoutingReason =
        "The file routes the connection in a way RDPlex can't honour: through a Remote Desktop gateway with settings RDPlex doesn't apply, a load balancer or a KDC proxy. Connecting directly could bypass the intended route or reach a different server.";
    public const string ExecutionReason = "The file starts a RemoteApp program or a custom shell, which RDPlex doesn't run.";
    public const string InvalidGatewayReason = "The RD Gateway server (gatewayhostname) isn't a valid computer name or IP address.";
    public const string GatewaySignInCategory = "RD Gateway sign-in method";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding StrictUtf16Le = new(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding StrictUtf16Be = new(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);

    private static readonly string[] Allowlist = ["full address", "server port", "username", "domain"];

    private static readonly HashSet<string> Routing = new(StringComparer.OrdinalIgnoreCase)
    {
        "gatewayhostname", "gatewayusagemethod", "gatewayprofileusagemethod", "gatewaycredentialssource",
        "gatewaybrokeringtype", "loadbalanceinfo", "kdcproxyname", "rdgiskdcproxy", "use redirection server name",
        "alternate full address", "gatewayaccesstoken"
    };

    // Every remoteapplication* setting counts, including ones not listed here.
    private static readonly HashSet<string> Execution = new(StringComparer.OrdinalIgnoreCase)
    {
        "disableremoteappcapscheck", "alternate shell", "shell working directory"
    };

    private static bool IsExecution(string name) =>
        Execution.Contains(name) || name.StartsWith("remoteapplication", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Only a single selected .json file takes the RDCM JSON export route (as in 1.5.3, whose exports are .json).
    /// Anything else, including .rdg files, goes to the .rdp review, which reads .rdg files and names why others are skipped.
    /// </summary>
    public static bool IsJsonExportSelection(IReadOnlyList<string> paths) =>
        paths.Count == 1 && !Directory.Exists(paths[0]) &&
        string.Equals(Path.GetExtension(paths[0]), ".json", StringComparison.OrdinalIgnoreCase);

    private static readonly (string Category, HashSet<string> Names)[] NotAppliedCategories =
    [
        ("sign-in and authentication", new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "authentication level", "enablecredsspsupport", "enablerdsaadauth", "restrictedadminmode",
            "redirectedauthentication", "prompt for credentials", "promptcredentialonce", "negotiate security layer",
            "prompt for credentials on client", "targetisaadjoined"
        }),
        ("local resources", new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "redirectclipboard", "redirectprinters", "drivestoredirect", "redirectdrives", "audiocapturemode",
            "audiomode", "redirectcomports", "redirectsmartcards", "redirectposdevices", "devicestoredirect",
            "usbdevicestoredirect", "camerastoredirect", "redirectwebauthn", "redirectlocation", "keyboardhook",
            "encode redirected video capture", "redirected video capture encoding quality"
        }),
        ("display", new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "screen mode id", "desktopwidth", "desktopheight", "session bpp", "use multimon", "dynamic resolution",
            "smart sizing", "desktopscalefactor", "selectedmonitors", "winposstr", "maximizetocurrentdisplays",
            "singlemoninwindowedmode", "desktop size id", "displayconnectionbar", "pinconnectionbar"
        })
    ];

    /// <summary>The review's sentence for an imported RD Gateway, shared by every kind of file that can bring one.</summary>
    internal static string GatewayRouteNote(ProfileGateway gateway) =>
        $"Connects through RD Gateway {gateway.Address}" +
        (gateway.BypassForLocalAddresses ? ", directly when it can reach the computer" : "") +
        (gateway.UseGatewaySignInForComputer ? ", with the gateway sign-in used for the computer too." : ".");

    /// <summary>
    /// Reads the selected files in order; an .rdg file adds one result per server (A1b) and an mRemoteNG .xml file one per
    /// connection (A12). Existing names are used only
    /// to propose unique names. At most 1,000 connections are read in one import.
    /// </summary>
    public static IReadOnlyList<RdpFileResult> ReadAll(IReadOnlyList<string> paths, IEnumerable<string> existingNames)
    {
        var taken = existingNames.Select(name => name?.Trim()).OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var results = new List<RdpFileResult>(paths.Count);
        var connections = 0;
        for (var index = 0; index < paths.Count; index++)
        {
            var path = paths[index];
            var fileName = SafeText(Path.GetFileName(path.TrimEnd('\\', '/')));
            if (fileName.Length == 0) fileName = $"File {index + 1}";
            IReadOnlyList<RdpFileResult> read = index >= MaxFiles ? [new RdpFileResult(fileName, null, TooManyReason)]
                : IsRdg(path) ? RdgFileImport.Read(path, fileName)
                : IsMremoteng(path) ? MremotengFileImport.Read(path, fileName)
                : [Read(path, fileName)];
            var found = read.Count(result => result.Profile is not null);
            if (found > 0 && connections + found > MaxFiles)
                read = [new RdpFileResult(fileName, null, RdgFileImport.TooManyForImportReason)
                    { RowLabel = fileName, FromRdg = IsRdg(path), FromMremoteng = IsMremoteng(path) }];
            foreach (var item in read)
            {
                var result = item;
                if (result.Profile is { } profile)
                {
                    var proposed = profile.Name;
                    if (taken.Contains(proposed))
                    {
                        profile.Name = ProfileValidation.CopyName(proposed, taken);
                        result = result with { RenamedFrom = proposed };
                    }
                    taken.Add(profile.Name);
                    connections++;
                }
                results.Add(result);
            }
        }
        return results;
    }

    private static bool IsRdg(string path) =>
        !Directory.Exists(path) && string.Equals(Path.GetExtension(path), ".rdg", StringComparison.OrdinalIgnoreCase);

    // mRemoteNG saves its connections as confCons.xml; any .xml file is read as one and refused if it isn't.
    private static bool IsMremoteng(string path) =>
        !Directory.Exists(path) && string.Equals(Path.GetExtension(path), ".xml", StringComparison.OrdinalIgnoreCase);

    private static RdpFileResult Read(string path, string fileName)
    {
        if (Directory.Exists(path)) return new(fileName, null, FolderReason);
        if (!string.Equals(Path.GetExtension(path), ".rdp", StringComparison.OrdinalIgnoreCase))
            return new(fileName, null, NotRdpReason);
        byte[] data;
        try
        {
            // Read-only, and other programs may keep reading or writing: the selected file is never changed.
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > MaxFileBytes) return new(fileName, null, TooLargeReason);
            data = new byte[file.Length];
            file.ReadExactly(data);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException
                                              or ArgumentException or System.Security.SecurityException)
        {
            return new(fileName, null, UnreadableReason);
        }
        return Parse(fileName, data);
    }

    /// <summary>Parses the bytes of one .rdp file. The name comes from the file name without its extension.</summary>
    public static RdpFileResult Parse(string fileName, byte[] data)
    {
        if (data.Length > MaxFileBytes) return new(fileName, null, TooLargeReason);
        if (Decode(data) is not { } text) return new(fileName, null, NotTextReason);
        // mstsc writes CRLF. A lone CR, or another line or control character, could split a line one way here and
        // another way in Remote Desktop, hiding a gateway or program setting, so the file is skipped.
        if (HasAmbiguousLineBreak(text)) return new(fileName, null, LineBreakReason);

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var routing = new List<(string Name, string Value)>();
        var execution = new List<(string Name, string Value)>();
        var categories = new HashSet<string>(StringComparer.Ordinal);
        var passwordDiscarded = false;
        string? promptCredentialOnce = null;
        var promptCredentialOnceConflicts = false;
        var signed = false;
        var ignored = 0;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            // Credentials are matched by name alone and discarded before the rest of the line is looked at,
            // even when the line is malformed.
            if (line.AsSpan().TrimStart().StartsWith("password", StringComparison.OrdinalIgnoreCase))
            {
                passwordDiscarded = true;
                continue;
            }
            var first = line.IndexOf(':');
            if (first < 0)
            {
                if (line.Trim().Length > 0) ignored++;
                continue;
            }
            var name = line[..first].Trim();
            var second = line.IndexOf(':', first + 1);
            if (second < 0)
            {
                // A routing or execution line without a type is still treated as set, never as safely ignored.
                var rest = line[(first + 1)..].Trim();
                if (Routing.Contains(name)) routing.Add((name, GatewayTypeMatches(name, "") ? rest : WrongType));
                else if (IsExecution(name)) execution.Add((name, rest));
                else ignored++;
                continue;
            }
            var type = line[(first + 1)..second].Trim();
            var value = line[(second + 1)..].Trim();
            if (Allowlist.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                var expected = name.Equals("server port", StringComparison.OrdinalIgnoreCase) ? "i" : "s";
                if (!type.Equals(expected, StringComparison.OrdinalIgnoreCase))
                {
                    ignored++;
                    continue;
                }
                var key = name.ToLowerInvariant();
                if (values.TryGetValue(key, out var earlier) && !string.Equals(earlier, value, StringComparison.Ordinal))
                    return new(fileName, null, $"The file has conflicting values for {key}.");
                values[key] = value;
            }
            // B13: a gateway line RDCM applies, of an unexpected type, is still set, but not to anything RDCM can honour.
            else if (Routing.Contains(name)) routing.Add((name, GatewayTypeMatches(name, type) ? value : WrongType));
            else if (IsExecution(name)) execution.Add((name, value));
            else if (name.Equals("signature", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("signscope", StringComparison.OrdinalIgnoreCase)) signed = true;
            else if (name.Equals("promptcredentialonce", StringComparison.OrdinalIgnoreCase))
            {
                // B13: with a gateway, mstsc's "Use my RD Gateway credentials for the remote computer"; otherwise unused.
                // Two different values can't say which one Remote Desktop would use.
                var typed = type.Equals("i", StringComparison.OrdinalIgnoreCase) ? value : WrongType;
                promptCredentialOnceConflicts |= typed == WrongType || promptCredentialOnce is not null && promptCredentialOnce != typed;
                promptCredentialOnce = typed;
                categories.Add("sign-in and authentication");
            }
            else if (NotAppliedCategories.FirstOrDefault(item => item.Names.Contains(name)) is { Category: { } category })
                categories.Add(category);
            else ignored++;
        }

        if (ReadGateway(routing, promptCredentialOnce, out var gateway, out var gatewaySignInNotApplied) is { } routingReason)
            return new(fileName, null, routingReason);
        if (gateway is not null && promptCredentialOnceConflicts) return new(fileName, null, RoutingReason);
        if (UsesExecution(execution)) return new(fileName, null, ExecutionReason);
        if (!values.TryGetValue("full address", out var address) || address.Length == 0)
            return new(fileName, null, NoAddressReason);

        if (!QuickConnectEndpoint.TryParse(address, "", "", out var endpoint, out _))
            return new(fileName, null, InvalidAddressReason);
        var port = endpoint.Port;
        if (values.TryGetValue("server port", out var serverPortText) && serverPortText.Length > 0)
        {
            if (serverPortText.Length > 5 ||
                !int.TryParse(serverPortText, NumberStyles.None, CultureInfo.InvariantCulture, out var serverPort) ||
                serverPort is < 1 or > 65535)
                return new(fileName, null, InvalidPortReason);
            if (HasInlinePort(address))
            {
                if (serverPort != endpoint.Port) return new(fileName, null, PortConflictReason);
            }
            else
            {
                port = serverPort;
            }
        }

        values.TryGetValue("username", out var username);
        values.TryGetValue("domain", out var domain);
        username ??= "";
        domain ??= "";
        if (username.Length > 0 && domain.Length > 0 && !username.Contains('\\') && !username.Contains('@'))
            username = $"{domain}\\{username}";
        if (!QuickConnectEndpoint.TryParse(address, "", username, out var withUser, out _))
            return new(fileName, null, InvalidUserReason);

        var profile = new ConnectionProfile
        {
            Name = ProfileName(fileName),
            Host = endpoint.Host,
            Port = port,
            Username = withUser.Username,
            Gateway = gateway
        };
        return new(fileName, profile, null)
        {
            NotApplied = NotAppliedCategories.Select(item => item.Category).Where(categories.Contains)
                .Concat(gatewaySignInNotApplied ? [GatewaySignInCategory] : []).ToArray(),
            Note = gateway is null ? null : GatewayRouteNote(gateway),
            PasswordDiscarded = passwordDiscarded,
            Signed = signed,
            IgnoredCount = ignored
        };
    }

    // Conservative by design, each setting judged on its own. Any alternate address, load-balancing, KDC proxy or gateway
    // access token value skips the file, as does a non-zero gateway brokering, RD Gateway KDC proxy or redirection-server-name
    // flag. B13: an explicit gateway, as mstsc's "Use these RD Gateway server settings" writes it (a server name, usage
    // method 1, or 2 to bypass it for local addresses, and profile usage method 1), is imported. Every other gateway
    // combination skips the file: a server name that isn't used, a usage method that leaves the choice to defaults or
    // detection, conflicting values, or cookie-based sign-in (credential source 5 and above), which needs RD Web.
    // Stands for the value of a gateway line whose type isn't the documented one: never empty, "0" or a valid value.
    private const string WrongType = "\u0000wrong type";

    private static bool GatewayTypeMatches(string name, string type) => name.ToLowerInvariant() switch
    {
        "gatewayhostname" => type.Equals("s", StringComparison.OrdinalIgnoreCase),
        "gatewayusagemethod" or "gatewayprofileusagemethod" or "gatewaycredentialssource" => type.Equals("i", StringComparison.OrdinalIgnoreCase),
        _ => true
    };

    private static string? ReadGateway(List<(string Name, string Value)> settings, string? promptCredentialOnce,
        out ProfileGateway? gateway, out bool signInNotApplied)
    {
        gateway = null;
        signInNotApplied = false;
        if (settings.Any(setting => setting.Name.ToLowerInvariant() switch
            {
                "loadbalanceinfo" or "kdcproxyname" or "alternate full address" or "gatewayaccesstoken" => setting.Value.Length > 0,
                "gatewaybrokeringtype" or "rdgiskdcproxy" or "use redirection server name" => setting.Value is not ("" or "0"),
                _ => false
            }))
            return RoutingReason;
        string? Single(string name)
        {
            var found = settings.Where(setting => setting.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                .Select(setting => setting.Value).Distinct(StringComparer.Ordinal).ToArray();
            return found.Length switch { 0 => "", 1 => found[0], _ => null };
        }
        var host = Single("gatewayhostname");
        var usage = Single("gatewayusagemethod");
        var profileUsage = Single("gatewayprofileusagemethod");
        var signIn = Single("gatewaycredentialssource");
        if (host is null || usage is null || profileUsage is null || signIn is null) return RoutingReason;
        if (usage is "" or "0" or "4") return host.Length == 0 ? null : RoutingReason;
        if (usage is not ("1" or "2") || profileUsage != "1" || host.Length == 0 || signIn is not ("" or "0" or "1" or "2" or "3" or "4"))
            return RoutingReason;
        if (!ProfileGateway.TryParse(host, usage == "2", promptCredentialOnce == "1", out gateway) || gateway is null)
            return InvalidGatewayReason;
        // RDCM always lets Windows ask which sign-in to use for the gateway (mstsc's "Allow me to select later").
        signInNotApplied = signIn is not ("" or "4");
        return null;
    }

    // Each RemoteApp or shell setting counts on its own, with or without remoteapplicationmode: a flag other than
    // 0, or any non-empty program, name, command line, file, icon, shell or working directory.
    private static bool UsesExecution(List<(string Name, string Value)> settings) => settings.Any(setting =>
        setting.Name.ToLowerInvariant() switch
        {
            "remoteapplicationmode" or "remoteapplicationexpandcmdline" or "remoteapplicationexpandworkingdir"
                or "disableremoteappcapscheck" => setting.Value is not ("" or "0"),
            _ => setting.Value.Length > 0
        });

    // Only CRLF and LF end a line, and tab is the only other control character allowed. Unicode line and paragraph
    // separators are matched by category, so this source file never contains them as literals.
    private static bool HasAmbiguousLineBreak(string text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (character == '\r')
            {
                if (index + 1 < text.Length && text[index + 1] == '\n')
                {
                    index++;
                    continue;
                }
                return true;
            }
            if (character is '\n' or '\t') continue;
            if (char.IsControl(character) ||
                char.GetUnicodeCategory(character) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                return true;
        }
        return false;
    }

    internal static bool HasInlinePort(string address)
    {
        var trimmed = address.Trim();
        if (trimmed.StartsWith('[')) return trimmed.Contains("]:", StringComparison.Ordinal);
        var colon = trimmed.IndexOf(':');
        return colon >= 0 && colon == trimmed.LastIndexOf(':');
    }

    private static string? Decode(byte[] data)
    {
        try
        {
            var span = data.AsSpan();
            var text = span switch
            {
                [0xFF, 0xFE, ..] => StrictUtf16Le.GetString(span[2..]),
                [0xFE, 0xFF, ..] => StrictUtf16Be.GetString(span[2..]),
                [0xEF, 0xBB, 0xBF, ..] => StrictUtf8.GetString(span[3..]),
                _ => StrictUtf8.GetString(span)
            };
            // A UTF-16 file without its byte-order mark decodes as UTF-8 full of NUL characters.
            return text.Contains('\0') ? null : text;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string ProfileName(string fileName)
    {
        var name = fileName.EndsWith(".rdp", StringComparison.OrdinalIgnoreCase) ? fileName[..^4] : fileName;
        name = name.Trim();
        if (name.Length > MaxNameLength) name = name[..MaxNameLength].TrimEnd();
        return name.Length == 0 ? "Imported connection" : name;
    }

    // File names can carry bidirectional overrides, line or paragraph separators (U+2028, U+2029) and other invisible
    // characters; they never reach a profile or the review.
    internal static string SafeText(string value) => new string(value.Where(character =>
        !char.IsControl(character) && char.GetUnicodeCategory(character) is not
            (UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)).ToArray()).Trim();
}
