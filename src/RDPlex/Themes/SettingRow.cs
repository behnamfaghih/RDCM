using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using CheckBox = System.Windows.Controls.CheckBox;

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

    /// <summary>A click on the row's name or line switches its switch, as a click on a check box's own text does.</summary>
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        // A click on the letters comes from a Run, which isn't a Visual and is never inside the switch.
        if (e.Handled || Content is not CheckBox { IsEnabled: true } box || e.OriginalSource is Visual source && (ReferenceEquals(source, box) || box.IsAncestorOf(source))) return;
        box.Focus();
        box.IsChecked = box.IsChecked != true;
        box.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, box));
        e.Handled = true;
    }

    private static DependencyProperty Register(string name) =>
        DependencyProperty.Register(name, typeof(string), typeof(SettingRow), new PropertyMetadata(null));
}
