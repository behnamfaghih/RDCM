using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;

namespace RDCM;

/// <summary>Values: [0] profile id, [1] set of ids. Returns whether the id is in the set.</summary>
public sealed class ProfileIdInSetConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        values is [Guid id, IReadOnlySet<Guid> ids, ..] && ids.Contains(id);

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Accessible item status for a connection row.
/// Values: [0] profile id, [1] session indicator map, [2] favourite ids, [3] optional A15 environment label,
/// [4] optional A5 last attempts.
/// </summary>
public sealed class ProfileAutomationStatusConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values is not [Guid id, ..])
        {
            return "";
        }
        var parts = new List<string>(3);
        if (values.Length > 3)
        {
            // A15: screen readers hear the environment first, for example "Production environment".
            parts.Add(ProfileEnvironment.AccessibleName(values[3] as string));
        }
        if (values.Length > 2 && values[2] is IReadOnlySet<Guid> favorites && favorites.Contains(id))
        {
            parts.Add("Favourite");
        }
        if (values.Length > 1 && values[1] is IReadOnlyDictionary<Guid, string> sessions &&
            sessions.TryGetValue(id, out var indicator))
        {
            parts.Add(SessionIndicator.Describe(indicator));
        }
        if (values.Length > 4 && values[4] is IReadOnlyDictionary<Guid, ConnectionAttempt> attempts && attempts.TryGetValue(id, out var attempt))
        {
            // A5: only an attempt that didn't succeed is worth hearing on every row.
            parts.Add(attempt.Outcome switch
            {
                ConnectionAttempt.Failed => "Last attempt failed",
                ConnectionAttempt.ConnectionLost => "Last connection lost",
                _ => ""
            });
        }
        return string.Join(", ", parts.Where(part => part.Length > 0));
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>A5: a window's last attempts by profile id, as a resource its row tooltips can bind to.</summary>
public sealed class LastAttemptSource : System.ComponentModel.INotifyPropertyChanged
{
    private IReadOnlyDictionary<Guid, ConnectionAttempt> _attempts = new Dictionary<Guid, ConnectionAttempt>();

    public IReadOnlyDictionary<Guid, ConnectionAttempt> Attempts
    {
        get => _attempts;
        set
        {
            _attempts = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Attempts)));
        }
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// A5: a connection row's last attempt, for its tooltip. Values: [0] profile id, [1] last attempts by profile id.
/// Returns the outcome and the local time, or "" when nothing is known.
/// </summary>
public sealed class LastAttemptConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        values is [Guid id, IReadOnlyDictionary<Guid, ConnectionAttempt> attempts, ..] && attempts.TryGetValue(id, out var attempt)
            ? Describe(attempt)
            : "";

    /// <summary>For example "Couldn't find the remote computer · 17/12/2026 2:05 pm", in the user's own date format.</summary>
    public static string Describe(ConnectionAttempt attempt)
    {
        var lost = attempt.Outcome == ConnectionAttempt.ConnectionLost;
        var outcome = attempt.Outcome switch
        {
            ConnectionAttempt.Connected => "Connected",
            ConnectionAttempt.Cancelled => "Cancelled",
            ConnectionAttempt.Failed or ConnectionAttempt.ConnectionLost => RdpFailureClassifier.Describe(
                Enum.TryParse<RdpFailureCategory>(attempt.Failure, out var category) && Enum.IsDefined(category) ? category : RdpFailureCategory.Unknown,
                lost ? RdpEndReason.ConnectionLost : RdpEndReason.ConnectFailed, 0).Title,
            // Written by a newer version.
            _ => "Ended"
        };
        try
        {
            return $"{outcome} · {attempt.At.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}";
        }
        catch (ArgumentOutOfRangeException)
        {
            // A time the user's calendar can't show (for example from a hand-edited file); a row must never fail.
            return outcome;
        }
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// A9: a list group's header. As a value converter, the last part of its path ("Web" for "Prod/Web"); as a
/// multi-value converter of [path, count], its accessible name ("Web group, 2 connections"), counting child groups.
/// </summary>
public sealed class GroupHeaderNameConverter : IValueConverter, IMultiValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string path ? GroupPath.Leaf(path) : "";

    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        values is [string path, int count, ..]
            ? $"{GroupPath.Leaf(path)} group, {count} connection{(count == 1 ? "" : "s")}"
            : "";

    public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// A connection's last column on Home: "Open now" while it has a live session, otherwise when it was last used, or that the
/// last attempt didn't work. Values: [0] profile id, [1] session indicator map, [2] last attempts.
/// </summary>
public sealed class LastUsedConverter : IMultiValueConverter
{
    internal const string OpenNow = "Open now";

    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values is not [Guid id, IReadOnlyDictionary<Guid, string> sessions, ..]) return "";
        if (sessions.TryGetValue(id, out var indicator) && indicator is SessionIndicator.Connected or SessionIndicator.Busy) return OpenNow;
        return values.Length > 2 && values[2] is IReadOnlyDictionary<Guid, ConnectionAttempt> attempts && attempts.TryGetValue(id, out var attempt)
            ? Describe(attempt, DateTime.Now) : "";
    }

    internal static string Describe(ConnectionAttempt attempt, DateTime now) => attempt.Outcome switch
    {
        ConnectionAttempt.Failed => "Couldn't connect",
        ConnectionAttempt.Cancelled => "Cancelled",
        _ => When(attempt.At, now)
    };

    /// <summary>"Today, 14:05", "Yesterday" or the date, in the user's own formats.</summary>
    internal static string When(DateTimeOffset time, DateTime now)
    {
        try
        {
            var at = time.ToLocalTime().DateTime;
            return at.Date == now.Date ? $"Today, {at.ToString("t", CultureInfo.CurrentCulture)}"
                : at.Date == now.Date.AddDays(-1) ? "Yesterday"
                : at.ToString("d", CultureInfo.CurrentCulture);
        }
        catch (ArgumentOutOfRangeException)
        {
            // A time the user's calendar can't show (for example from a hand-edited file); a row must never fail.
            return "";
        }
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>I3: when this PC last made a workspace backup, in the menu and in the backup window.</summary>
internal static class LastBackupText
{
    internal static string For(DateTimeOffset? at, DateTime now) =>
        at is { } time && LastUsedConverter.When(time, now) is { Length: > 0 } when ? $"Last backup: {when}" : "No backup recorded on this PC";
}

/// <summary>A group's whole path with room around each "/", for the table's group column.</summary>
public sealed class GroupPathConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string group ? GroupPath.Shown(group) : "";

    public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>The room a session leaves for the narrow list at its left, from that column's width.</summary>
public sealed class PaneInsetConverter : IValueConverter
{
    // The line between the list and the session.
    private const double Line = 1;

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is GridLength { IsAbsolute: true, Value: > 0 and var width } ? new Thickness(width + Line, Line, 0, 0) : new Thickness(0, Line, 0, 0);

    public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// A9: groups the connection list by one level of a "Parent/Child" path. A group with fewer parts has no name at this
/// level, so its connections are listed in their own group above its child groups.
/// </summary>
public sealed class GroupLevelConverter(int depth) : IValueConverter
{
    public int Depth { get; } = depth;

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        GroupPath.Prefix(value as string, Depth);

    public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Initial expanded state for a list group, looked up by group name in <see cref="CollapsedGroups"/>.</summary>
public sealed class GroupExpansionConverter : IValueConverter
{
    public ISet<string>? CollapsedGroups { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not string name || CollapsedGroups?.Contains(name) != true;

    public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// A19: shows a connection row's text with each search match in bold on the match colours (High Contrast: the system
/// Highlight colours), so it isn't colour alone. Set per realised row, so a virtualised list does the work only for the
/// rows it shows. The text, and with it the accessible name, doesn't change.
/// </summary>
public static class SearchHighlight
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(SearchHighlight), new PropertyMetadata("", Update));

    public static readonly DependencyProperty TermsProperty = DependencyProperty.RegisterAttached(
        "Terms", typeof(IReadOnlyList<string>), typeof(SearchHighlight), new PropertyMetadata(null, Update));

    public static string GetText(DependencyObject target) => (string)target.GetValue(TextProperty);

    public static void SetText(DependencyObject target, string value) => target.SetValue(TextProperty, value);

    public static IReadOnlyList<string>? GetTerms(DependencyObject target) => (IReadOnlyList<string>?)target.GetValue(TermsProperty);

    public static void SetTerms(DependencyObject target, IReadOnlyList<string>? value) => target.SetValue(TermsProperty, value);

    /// <summary>Every case-insensitive occurrence of each term, as the search matches them, in order; overlapping and
    /// adjacent occurrences are one range.</summary>
    internal static IReadOnlyList<(int Start, int Length)> Ranges(string? text, IReadOnlyList<string>? terms)
    {
        if (string.IsNullOrEmpty(text) || terms is not { Count: > 0 })
        {
            return [];
        }
        var matched = new bool[text.Length];
        foreach (var term in terms)
        {
            if (string.IsNullOrEmpty(term))
            {
                continue;
            }
            for (var index = text.IndexOf(term, StringComparison.OrdinalIgnoreCase); index >= 0;
                 index = text.IndexOf(term, index + 1, StringComparison.OrdinalIgnoreCase))
            {
                Array.Fill(matched, true, index, term.Length);
            }
        }
        var ranges = new List<(int Start, int Length)>();
        for (var start = Array.IndexOf(matched, true); start >= 0; start = Array.IndexOf(matched, true, start))
        {
            var end = Array.IndexOf(matched, false, start);
            if (end < 0)
            {
                end = text.Length;
            }
            ranges.Add((start, end - start));
            if (end == text.Length)
            {
                break;
            }
            start = end;
        }
        return ranges;
    }

    private static void Update(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        if (target is not TextBlock block)
        {
            return;
        }
        var text = GetText(block) ?? "";
        var ranges = Ranges(text, GetTerms(block));
        // Always the runs, never Text: setting Text to the string the runs already spell might not replace them.
        block.Inlines.Clear();
        var position = 0;
        foreach (var (start, length) in ranges)
        {
            if (start > position)
            {
                block.Inlines.Add(new Run(text[position..start]));
            }
            var match = new Run(text.Substring(start, length)) { FontWeight = FontWeights.Bold };
            match.SetResourceReference(TextElement.BackgroundProperty, "SearchMatchBackground");
            match.SetResourceReference(TextElement.ForegroundProperty, "SearchMatchText");
            block.Inlines.Add(match);
            position = start + length;
        }
        if (position < text.Length)
        {
            block.Inlines.Add(new Run(text[position..]));
        }
    }
}
