using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Size = System.Windows.Size;

namespace RDCM;

/// <summary>
/// A tab's name. When it doesn't fit, its middle is left out: names that belong together often differ only at the end
/// ("Payments server 9"), and tabs that all say "Payments ser…" can't be told apart.
/// </summary>
public sealed class TabName : Decorator
{
    /// <summary>A last word up to this long is kept whole, with the space before it, when it fits; otherwise a few characters.</summary>
    private const int LongestEnd = 9;
    private const int ShortEnd = 5;

    private readonly TextBlock _text = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private string _fullName = "";

    public TabName() => Child = _text;

    public string FullName
    {
        get => _fullName;
        set
        {
            _fullName = value;
            _text.Text = value;
            AutomationProperties.SetName(_text, value);
            InvalidateMeasure();
        }
    }

    /// <summary>What the tab shows now.</summary>
    public string Text => _text.Text;

    /// <summary>The tab doesn't show the whole name now.</summary>
    public bool IsShortened { get; private set; }

    protected override Size MeasureOverride(Size constraint)
    {
        var shown = Fit(constraint.Width);
        if (Text != shown) _text.Text = shown;
        return base.MeasureOverride(constraint);
    }

    private string Fit(double width)
    {
        IsShortened = !double.IsInfinity(width) && WidthOf(_fullName) > width;
        // With no room for even the first letter, the ordinary ellipsis at the end says more.
        return IsShortened ? Ends().Select(end => With(end, width)).FirstOrDefault(name => name is not null) ?? _fullName : _fullName;
    }

    /// <summary>The last word, or a few characters of it when it's long or doesn't fit.</summary>
    private IEnumerable<string> Ends()
    {
        var space = _fullName.LastIndexOf(' ');
        if (space > 0 && _fullName.Length - space <= LongestEnd) yield return _fullName[space..];
        var end = _fullName[Math.Max(0, _fullName.Length - ShortEnd)..];
        yield return end.Length > 0 && char.IsLowSurrogate(end[0]) ? end[1..] : end;
    }

    /// <summary>As much of the start as fits before this end, or null when nothing does.</summary>
    private string? With(string end, double width)
    {
        string Name(int start) => _fullName[..start].TrimEnd() + "…" + end;
        var (fits, most) = (0, _fullName.Length - end.Length);
        while (fits < most)
        {
            var middle = (fits + most + 1) / 2;
            if (WidthOf(Name(middle)) <= width) fits = middle;
            else most = middle - 1;
        }
        if (fits > 0 && char.IsHighSurrogate(_fullName[fits - 1])) fits--;
        return fits == 0 ? null : Name(fits);
    }

    private double WidthOf(string text) => new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection,
        new Typeface(_text.FontFamily, _text.FontStyle, _text.FontWeight, _text.FontStretch), _text.FontSize, System.Windows.Media.Brushes.Black, null, TextOptions.GetTextFormattingMode(this), VisualTreeHelper.GetDpi(this).PixelsPerDip).WidthIncludingTrailingWhitespace;
}
