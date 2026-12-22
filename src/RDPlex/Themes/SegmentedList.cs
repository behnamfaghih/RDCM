using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ListBox = System.Windows.Controls.ListBox;
using Panel = System.Windows.Controls.Panel;
using Size = System.Windows.Size;

namespace RDCM;

/// <summary>Two to five choices side by side. One is always chosen, and focus goes to it, so the arrow keys work at once.</summary>
public sealed class SegmentedList : ListBox
{
    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        // Ctrl+click would clear the choice.
        if (SelectedIndex < 0 && e.RemovedItems.Count == 1 && Items.Contains(e.RemovedItems[0]))
        {
            SelectedItem = e.RemovedItems[0];
            return;
        }
        base.OnSelectionChanged(e);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        if (ReferenceEquals(e.NewFocus, this)) (ItemContainerGenerator.ContainerFromIndex(Math.Max(0, SelectedIndex)) as ListBoxItem)?.Focus();
    }
}

/// <summary>
/// Segments across the width of a form. Each is as wide as its words and an equal share of the room that is left;
/// when they don't fit side by side, as with Windows' largest text, they take more rows.
/// </summary>
public sealed class SegmentPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement child in InternalChildren) child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        var rows = Rows(availableSize.Width);
        return new Size(rows.Count == 0 ? 0 : rows.Max(row => row.Sum(child => child.DesiredSize.Width)),
            rows.Sum(row => row.Max(child => child.DesiredSize.Height)));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var top = 0d;
        foreach (var row in Rows(finalSize.Width))
        {
            var height = row.Max(child => child.DesiredSize.Height);
            var share = Math.Max(0, (finalSize.Width - row.Sum(child => child.DesiredSize.Width)) / row.Count);
            var left = 0d;
            foreach (var child in row)
            {
                var width = child.DesiredSize.Width + share;
                child.Arrange(new Rect(left, top, width, height));
                left += width;
            }
            top += height;
        }
        return finalSize;
    }

    private List<List<UIElement>> Rows(double width)
    {
        var rows = new List<List<UIElement>>();
        var used = 0d;
        foreach (UIElement child in InternalChildren)
        {
            var needed = child.DesiredSize.Width;
            // Half a DIP absorbs layout rounding between measuring and arranging.
            if (rows.Count == 0 || used + needed > width + 0.5)
            {
                rows.Add([]);
                used = 0;
            }
            rows[^1].Add(child);
            used += needed;
        }
        return rows;
    }
}
