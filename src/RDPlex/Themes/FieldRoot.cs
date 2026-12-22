using System.Windows;
using System.Windows.Controls;
using Size = System.Windows.Size;

namespace RDCM;

/// <summary>
/// The root of a field's template. It asks for one unit less than it's offered and is given all of it. A field with a long
/// text would otherwise ask for its whole place, rounded up to a pixel, while a column gets it rounded down: the field then
/// lost its right edge at every second width.
/// </summary>
public sealed class FieldRoot : Grid
{
    protected override Size MeasureOverride(Size available) =>
        base.MeasureOverride(new Size(Math.Max(0, available.Width - 1), available.Height));
}
