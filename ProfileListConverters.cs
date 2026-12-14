using System.Globalization;
using System.Windows.Data;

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
/// Values: [0] profile id, [1] session indicator map, [2] favourite ids, [3] optional A15 environment label.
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
        return string.Join(", ", parts.Where(part => part.Length > 0));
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
