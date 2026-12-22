using System.Windows;
using System.Windows.Controls;
using Panel = System.Windows.Controls.Panel;
using Size = System.Windows.Size;

namespace RDCM;

/// <summary>
/// What can be done next: buttons side by side, or, when they don't fit, all of them one below the other at one width.
/// They never break into a full row and a rest.
/// </summary>
public sealed class ActionsPanel : Panel
{
    private const double Gap = 8;

    protected override Size MeasureOverride(Size available)
    {
        foreach (UIElement child in InternalChildren) child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var (row, widest, tallest, count) = Extent();
        if (row <= available.Width) return new Size(row, tallest);
        var width = Math.Min(widest, available.Width);
        foreach (UIElement child in InternalChildren) child.Measure(new Size(width, double.PositiveInfinity));
        return new Size(width, count * tallest + Math.Max(0, count - 1) * Gap);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (row, widest, tallest, _) = Extent();
        var offset = 0d;
        // The row as it was measured; a rounding difference of less than a pixel isn't a lack of room.
        var stacked = row > final.Width + 1;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            child.Arrange(stacked ? new Rect(0, offset, Math.Min(widest, final.Width), tallest) : new Rect(offset, 0, child.DesiredSize.Width, tallest));
            offset += (stacked ? tallest : child.DesiredSize.Width) + Gap;
        }
        return final;
    }

    private (double Row, double Widest, double Tallest, int Count) Extent()
    {
        var sizes = InternalChildren.Cast<UIElement>().Where(child => child.Visibility != Visibility.Collapsed).Select(child => child.DesiredSize).ToArray();
        return sizes.Length == 0 ? (0, 0, 0, 0)
            : (sizes.Sum(size => size.Width) + (sizes.Length - 1) * Gap, sizes.Max(size => size.Width), sizes.Max(size => size.Height), sizes.Length);
    }
}
