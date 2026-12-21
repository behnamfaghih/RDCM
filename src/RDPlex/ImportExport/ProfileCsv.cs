using System.Globalization;
using System.Text;

namespace RDCM;

/// <summary>
/// D3: a spreadsheet inventory of connections. It never contains notes, and a cell a spreadsheet would run as a formula
/// starts with an apostrophe, so opening the file can't run anything. RDCM doesn't read it back: JSON is the importable
/// export.
/// </summary>
public static class ProfileCsv
{
    public const string Header = "Name,Group,Computer,Port,User name,Environment,Tags";

    // = + - @ (also full width), a tab or a carriage return start a formula in Excel, LibreOffice Calc or Google Sheets.
    // A leading quote is included because, after a ; split, Excel reads "" as an empty string and then the text after it.
    private const string FormulaStarts = "=+-@\t\r\uFF1D\uFF0B\uFF0D\uFF20\"";

    public static string Serialize(IEnumerable<ConnectionProfile> profiles)
    {
        var text = new StringBuilder(Header).Append("\r\n");
        foreach (var profile in profiles)
        {
            text.AppendJoin(',', Cell(profile.Name), Cell(profile.Group), Cell(profile.Host),
                    profile.Port.ToString(CultureInfo.InvariantCulture), Cell(profile.Username), Cell(profile.Environment ?? ""),
                    Cell(string.Join("; ", profile.Tags ?? [])))
                .Append("\r\n");
        }
        return text.ToString();
    }

    internal static string Cell(string value)
    {
        // Excel set to ; as its list separator splits a cell at each ; and ignores the quotes, so each piece is a cell.
        var safe = string.Join(';', value.Split(';').Select(Neutralise));
        return safe.AsSpan().IndexOfAny(",\"\r\n\t") >= 0 ? $"\"{safe.Replace("\"", "\"\"")}\"" : safe;
    }

    private static string Neutralise(string piece)
    {
        var start = piece.TrimStart(' ');
        return start.Length > 0 && FormulaStarts.Contains(start[0]) ? $"'{piece}" : piece;
    }
}
