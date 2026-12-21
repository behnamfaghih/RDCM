using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using Size = System.Windows.Size;

namespace RDCM;

/// <summary>
/// The workspace command bar. When its commands do not all fit with their labels, the labelled
/// buttons docked on the left show only their icons, so no command is clipped or overlapped.
/// The fit is always measured with labels shown, so the choice is stable at any width.
/// </summary>
public sealed class CommandBarPanel : DockPanel
{
    protected override Size MeasureOverride(Size constraint)
    {
        var labelled = InternalChildren.OfType<Button>()
            .Where(button => button.Content is string && UiAssist.GetIcon(button) is not null && GetDock(button) == Dock.Left)
            .ToList();
        labelled.ForEach(button => UiAssist.SetIconOnly(button, false));

        var unconstrained = new Size(double.PositiveInfinity, constraint.Height);
        var needed = 0.0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(unconstrained);
            needed += child.DesiredSize.Width;
        }

        var iconOnly = needed > constraint.Width;
        labelled.ForEach(button => UiAssist.SetIconOnly(button, iconOnly));
        return base.MeasureOverride(constraint);
    }
}
