using System.Windows;
using System.Windows.Controls;

namespace RDCM;

/// <summary>
/// One setting on a card: an icon, its name, one short line, and the control at the right. The name is the control's label,
/// so an underscore in it gives the control its access key.
/// </summary>
public sealed class SettingRow : ContentControl
{
    public static readonly DependencyProperty IconProperty = Register(nameof(Icon));
    public static readonly DependencyProperty TitleProperty = Register(nameof(Title));
    public static readonly DependencyProperty DescriptionProperty = Register(nameof(Description));

    public string? Icon { get => (string?)GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public string? Title { get => (string?)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Description { get => (string?)GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }

    private static DependencyProperty Register(string name) =>
        DependencyProperty.Register(name, typeof(string), typeof(SettingRow), new PropertyMetadata(null));
}
