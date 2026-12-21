using System.Globalization;
using System.IO;
using System.Text;

namespace RDCM;

/// <summary>A10: what happened to one connection in an .rdp export: the file written, or why there is none.</summary>
public sealed record RdpExportResult(ConnectionProfile Profile, string? Path, string? Error);

/// <summary>
/// A10: writes saved connections as Microsoft Remote Desktop (.rdp) files, one per connection, that Remote Desktop
/// Connection and RDCM can open: the computer and port, the user name, the administrative session, the maximum reconnect
/// attempts and the route (its RD Gateway, or direct). Never a password, which RDCM doesn't keep. Files are always created new: an existing file is
/// never replaced, and a name already taken gets " (2)", " (3)" and so on.
/// </summary>
public static class RdpFileExport
{
    private const int MaxNameLength = 100;
    private const int MaxCopies = 999;
    private const int FileExistsHResult = unchecked((int)0x80070050);
    private const int AlreadyExistsHResult = unchecked((int)0x800700B7);

    // Remote Desktop Connection writes its files as UTF-16 LE with a byte order mark.
    private static readonly UnicodeEncoding Utf16LeWithBom = new(bigEndian: false, byteOrderMark: true);

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "COM\u00B9", "COM\u00B2", "COM\u00B3", "LPT\u00B9", "LPT\u00B2", "LPT\u00B3"
    };

    /// <summary>
    /// The file's settings, one per CRLF-ended line, in the form Remote Desktop Connection saves them. A value with a line
    /// break, tab or other character RDCM's own import refuses throws <see cref="InvalidDataException"/>.
    /// </summary>
    public static string Content(ConnectionProfile profile)
    {
        var lines = new List<string> { $"full address:s:{profile.Address}" };
        if (profile.Username.Trim() is { Length: > 0 } user) lines.Add($"username:s:{user}");
        if (profile.AdminSession) lines.Add("administrative session:i:1");
        // B10: "autoreconnection enabled" as Remote Desktop Connection saves it, and "autoreconnect max retries", a documented
        // .rdp setting it has no field for; without a number its own setting applies.
        if (profile.ReconnectAttempts is { } attempts)
        {
            lines.Add($"autoreconnection enabled:i:{(attempts > 0 ? 1 : 0)}");
            if (attempts > 0) lines.Add("autoreconnect max retries:i:" + attempts.ToString(CultureInfo.InvariantCulture));
        }
        // The route RDCM itself takes, stated so Remote Desktop's own default gateway settings don't apply instead.
        if (profile.Gateway is { } gateway)
        {
            lines.Add($"gatewayhostname:s:{gateway.Address}");
            lines.Add($"gatewayusagemethod:i:{(gateway.BypassForLocalAddresses ? 2 : 1)}");
            lines.Add("gatewayprofileusagemethod:i:1");
            // Windows asks which sign-in to use for the gateway, as RDCM lets it (mstsc's "Allow me to select later").
            lines.Add("gatewaycredentialssource:i:4");
            lines.Add($"promptcredentialonce:i:{(gateway.UseGatewaySignInForComputer ? 1 : 0)}");
        }
        else
        {
            lines.Add("gatewayusagemethod:i:0");
            lines.Add("gatewayprofileusagemethod:i:1");
        }
        if (lines.Any(line => line.Any(Unwritable)))
            throw new InvalidDataException("The connection has a line break, tab or invisible character an .rdp file can't hold.");
        return string.Concat(lines.Select(line => line + "\r\n"));
    }

    // As RDCM's import and Quick Connect refuse: control, format, line separator and paragraph separator characters.
    private static bool Unwritable(char character) =>
        char.IsControl(character) || char.GetUnicodeCategory(character) is UnicodeCategory.Format or
            UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    /// <summary>
    /// The file name for a connection's name, without the folder or " (2)": characters Windows doesn't allow in a file
    /// name become "_", trailing dots and spaces go, a device name such as CON gets "_" after it, and long names are cut.
    /// </summary>
    public static string BaseName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var text = new string(RdpFileImport.SafeText(name).Select(character => invalid.Contains(character) ? '_' : character).ToArray());
        if (text.Length > MaxNameLength) text = text[..(char.IsHighSurrogate(text[MaxNameLength - 1]) ? MaxNameLength - 1 : MaxNameLength)];
        text = text.Trim().TrimEnd('.', ' ');
        if (text.Length == 0) return "Connection";
        // Windows reads CON.backup and "CON .x" as the device CON too, so the "_" goes right after the name's first part.
        var stem = text.Split('.')[0].TrimEnd();
        return ReservedNames.Contains(stem) ? text.Insert(stem.Length, "_") : text;
    }

    /// <summary>
    /// Writes one file per connection into <paramref name="folder"/>, in order. A file that can't be written is reported
    /// and the rest are still written; a half-written file is removed.
    /// </summary>
    public static IReadOnlyList<RdpExportResult> Export(string folder, IReadOnlyList<ConnectionProfile> profiles)
    {
        var results = new List<RdpExportResult>(profiles.Count);
        foreach (var profile in profiles)
        {
            try
            {
                results.Add(new(profile, WriteNew(folder, BaseName(profile.Name), Utf16LeWithBom.GetPreamble()
                    .Concat(Utf16LeWithBom.GetBytes(Content(profile))).ToArray()), null));
            }
            catch (InvalidDataException exception)
            {
                results.Add(new(profile, null, exception.Message));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                results.Add(new(profile, null, exception is UnauthorizedAccessException
                    ? "Access to the folder was denied."
                    : "The file couldn't be written."));
            }
        }
        return results;
    }

    private static string WriteNew(string folder, string baseName, byte[] bytes)
    {
        for (var copy = 1; copy <= MaxCopies; copy++)
        {
            var path = Path.Combine(folder, copy == 1 ? $"{baseName}.rdp" : $"{baseName} ({copy}).rdp");
            FileStream stream;
            try
            {
                stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            catch (IOException exception) when (exception.HResult is FileExistsHResult or AlreadyExistsHResult)
            {
                continue;
            }
            try
            {
                using (stream) stream.Write(bytes);
                return path;
            }
            catch
            {
                try { File.Delete(path); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
                throw;
            }
        }
        throw new IOException($"Every name from {baseName}.rdp to {baseName} ({MaxCopies}).rdp is taken.");
    }
}
