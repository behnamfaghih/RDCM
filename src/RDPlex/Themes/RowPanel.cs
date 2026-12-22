using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Orientation = System.Windows.Controls.Orientation;
using Size = System.Windows.Size;

namespace RDCM;

/// <summary>
/// The rows of a list, never wider than the list. WPF's own panel doesn't measure the rows just outside the view again
/// when the list gets narrower, and gives every row their old width, which would cut the text of the rows in view.
/// </summary>
public sealed class RowPanel : VirtualizingStackPanel
{
    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var size = base.ArrangeOverride(arrangeSize);
        if (Orientation != Orientation.Vertical || CanHorizontallyScroll) return size;
        foreach (UIElement row in InternalChildren)
        {
            if (row is not FrameworkElement element || LayoutInformation.GetLayoutSlot(element) is not { IsEmpty: false } slot) continue;
            if (slot.Width > arrangeSize.Width) row.Arrange(new Rect(slot.X, slot.Y, arrangeSize.Width, slot.Height));
        }
        return size;
    }
}
