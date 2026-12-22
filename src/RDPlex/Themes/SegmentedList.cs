using System.Windows.Controls;
using System.Windows.Input;
using ListBox = System.Windows.Controls.ListBox;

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
