using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;

namespace RDCM;

/// <summary>
/// Attached properties used by the shared control templates in Themes/Controls.xaml so that
/// a single template can serve every button, input, and status variant.
/// </summary>
public static class UiAssist
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached(
        "Icon", typeof(string), typeof(UiAssist), new FrameworkPropertyMetadata(null));

    public static string? GetIcon(DependencyObject element) => (string?)element.GetValue(IconProperty);
    public static void SetIcon(DependencyObject element, string? value) => element.SetValue(IconProperty, value);

    public static readonly DependencyProperty IconSizeProperty = DependencyProperty.RegisterAttached(
        "IconSize", typeof(double), typeof(UiAssist), new FrameworkPropertyMetadata(14d));

    public static double GetIconSize(DependencyObject element) => (double)element.GetValue(IconSizeProperty);
    public static void SetIconSize(DependencyObject element, double value) => element.SetValue(IconSizeProperty, value);

    /// <summary>Hides a button's text label and keeps its icon, tooltip, and accessible name.</summary>
    public static readonly DependencyProperty IconOnlyProperty = DependencyProperty.RegisterAttached(
        "IconOnly", typeof(bool), typeof(UiAssist), new FrameworkPropertyMetadata(false));

    public static bool GetIconOnly(DependencyObject element) => (bool)element.GetValue(IconOnlyProperty);
    public static void SetIconOnly(DependencyObject element, bool value) => element.SetValue(IconOnlyProperty, value);

    /// <summary>A short text at the end of a navigation item, such as how many connections it holds, or below a menu command, such as when it was last used.</summary>
    public static readonly DependencyProperty DetailProperty = DependencyProperty.RegisterAttached(
        "Detail", typeof(string), typeof(UiAssist), new FrameworkPropertyMetadata(null));

    public static string? GetDetail(DependencyObject element) => (string?)element.GetValue(DetailProperty);
    public static void SetDetail(DependencyObject element, string? value) => element.SetValue(DetailProperty, value);

    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.RegisterAttached(
        "Placeholder", typeof(string), typeof(UiAssist), new FrameworkPropertyMetadata(null));

    public static string? GetPlaceholder(DependencyObject element) => (string?)element.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject element, string? value) => element.SetValue(PlaceholderProperty, value);

    public static readonly DependencyProperty HasErrorProperty = DependencyProperty.RegisterAttached(
        "HasError", typeof(bool), typeof(UiAssist), new FrameworkPropertyMetadata(false));

    public static bool GetHasError(DependencyObject element) => (bool)element.GetValue(HasErrorProperty);
    public static void SetHasError(DependencyObject element, bool value) => element.SetValue(HasErrorProperty, value);

    /// <summary>Set by a template on the part that holds what it shows on the selection colour, so that follows in High Contrast.</summary>
    public static readonly DependencyProperty IsOnSelectionProperty = DependencyProperty.RegisterAttached(
        "IsOnSelection", typeof(bool), typeof(UiAssist), new PropertyMetadata(false, (part, e) =>
        {
            var dictionaries = ((FrameworkElement)part).Resources.MergedDictionaries;
            if ((bool)e.NewValue) dictionaries.Add(ThemeManager.SelectionColors);
            else dictionaries.Remove(ThemeManager.SelectionColors);
        }));

    public static bool GetIsOnSelection(DependencyObject element) => (bool)element.GetValue(IsOnSelectionProperty);
    public static void SetIsOnSelection(DependencyObject element, bool value) => element.SetValue(IsOnSelectionProperty, value);

    /// <summary>A17: true while the connections being dragged can be dropped on this group header.</summary>
    public static readonly DependencyProperty IsDropTargetProperty = DependencyProperty.RegisterAttached(
        "IsDropTarget", typeof(bool), typeof(UiAssist), new FrameworkPropertyMetadata(false));

    public static bool GetIsDropTarget(DependencyObject element) => (bool)element.GetValue(IsDropTargetProperty);
    public static void SetIsDropTarget(DependencyObject element, bool value) => element.SetValue(IsDropTargetProperty, value);

    public static readonly DependencyProperty HoverBackgroundProperty = DependencyProperty.RegisterAttached(
        "HoverBackground", typeof(Brush), typeof(UiAssist), new FrameworkPropertyMetadata(null));

    public static Brush? GetHoverBackground(DependencyObject element) => (Brush?)element.GetValue(HoverBackgroundProperty);
    public static void SetHoverBackground(DependencyObject element, Brush? value) => element.SetValue(HoverBackgroundProperty, value);

    public static readonly DependencyProperty PressedBackgroundProperty = DependencyProperty.RegisterAttached(
        "PressedBackground", typeof(Brush), typeof(UiAssist), new FrameworkPropertyMetadata(null));

    public static Brush? GetPressedBackground(DependencyObject element) => (Brush?)element.GetValue(PressedBackgroundProperty);
    public static void SetPressedBackground(DependencyObject element, Brush? value) => element.SetValue(PressedBackgroundProperty, value);

    /// <summary>
    /// A scrolling area's content, which gets the area's <see cref="RenderOptions.ClearTypeHintProperty"/>. The main window's
    /// back buffer is transparent for Windows' title bar, so its text is only sharp where that hint is on, and WPF drops the
    /// hint at a scrolling area's edge: what is inside needs it again.
    /// </summary>
    public static readonly DependencyProperty HintedContentProperty = DependencyProperty.RegisterAttached(
        "HintedContent", typeof(object), typeof(UiAssist), new FrameworkPropertyMetadata(null, OnHintedContentChanged));

    public static object? GetHintedContent(DependencyObject element) => element.GetValue(HintedContentProperty);
    public static void SetHintedContent(DependencyObject element, object? value) => element.SetValue(HintedContentProperty, value);

    private static void OnHintedContentChanged(DependencyObject area, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is FrameworkElement content)
            content.SetBinding(RenderOptions.ClearTypeHintProperty, new System.Windows.Data.Binding { Source = area, Path = new(RenderOptions.ClearTypeHintProperty) });
    }
}
