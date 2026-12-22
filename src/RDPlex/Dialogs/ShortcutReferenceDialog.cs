using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace RDCM;

/// <summary>Keyboard shortcut reference generated from the command registry, grouped by category.</summary>
public sealed class ShortcutReferenceDialog : Window
{
    public ShortcutReferenceDialog(IEnumerable<AppCommand> commands)
    {
        Title = "Keyboard shortcuts";
        Style = (Style)Application.Current.FindResource("AppWindowStyle");
        Width = 860;
        Height = 640;
        MinWidth = 420;
        MinHeight = 320;
        ShowInTaskbar = false;
        ThemeManager.TrackWindow(this);
        WindowPlacer.TrackDialog(this);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new StackPanel { Margin = new Thickness(24, 20, 24, 0) };
        var heading = new TextBlock
        {
            Text = "Keyboard shortcuts",
            Style = (Style)Application.Current.FindResource("TitleText")
        };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        header.Children.Add(heading);
        header.Children.Add(new TextBlock
        {
            Text = "They work when RDPlex has the keyboard, not the remote desktop.",
            Style = (Style)Application.Current.FindResource("CaptionText"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0)
        });
        root.Children.Add(header);

        var list = new CategoryPanel { Margin = new Thickness(24, 0, 24, 16) };
        foreach (var category in commands
                     .Where(command => command.ShowInReference && command.DisplayShortcut is not null)
                     .GroupBy(command => command.Category))
        {
            list.Children.Add(CreateCategory(category.Key, [.. category]));
        }

        var scroll = new ScrollViewer
        {
            Content = list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = true
        };
        scroll.SetResourceReference(FocusVisualStyleProperty, "FocusRingInset");
        AutomationProperties.SetName(scroll, "Keyboard shortcut list");
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        var footer = new Border { Style = (Style)Application.Current.FindResource("DialogFooter") };
        Grid.SetRow(footer, 2);
        var close = new Button
        {
            Content = "Close",
            IsDefault = true,
            IsCancel = true,
            HorizontalAlignment = HorizontalAlignment.Right,
            Style = (Style)Application.Current.FindResource("DialogButton")
        };
        AutomationProperties.SetName(close, "Close keyboard shortcuts");
        close.Click += (_, _) => Close();
        footer.Child = close;
        root.Children.Add(footer);
        Content = root;
        Loaded += (_, _) => scroll.Focus();
    }

    private static StackPanel CreateCategory(string name, IReadOnlyList<AppCommand> commands)
    {
        var category = new StackPanel();
        var header = new TextBlock
        {
            Text = name,
            Style = (Style)Application.Current.FindResource("BodyStrongText"),
            Margin = new Thickness(0, 16, 0, 8)
        };
        AutomationProperties.SetHeadingLevel(header, AutomationHeadingLevel.Level2);
        category.Children.Add(header);
        var rows = new StackPanel();
        foreach (var command in commands) rows.Children.Add(CreateRow(command.Title.TrimEnd('…'), command.DisplayShortcut!));
        category.Children.Add(new Border
        {
            Style = (Style)Application.Current.FindResource("Card"), Padding = new Thickness(20, 8, 16, 8), Child = rows
        });
        // Said where the two keys are listed, because it's only about them.
        if (commands.Any(command => command.ShortcutText is SessionFocusRelease.LeftKeys or SessionFocusRelease.RightKeys))
        {
            category.Children.Add(new TextBlock
            {
                Text = $"{SessionFocusRelease.LeftKeys} and {SessionFocusRelease.RightKeys} work inside a windowed remote desktop. " +
                       "If the keyboard stays there, select Release keyboard in the session's toolbar.",
                Style = (Style)Application.Current.FindResource("FieldHintText")
            });
        }
        return category;
    }

    private static Grid CreateRow(string title, string shortcut)
    {
        var row = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(label);
        var keys = new DecorativePanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 0, 0, 0) };
        Grid.SetColumn(keys, 1);
        // Alternatives such as "Enter or Ctrl+Enter" are separated by "or"; each key gets its own keycap.
        foreach (var part in shortcut.Split(" or "))
        {
            if (keys.Children.Count > 0)
            {
                keys.Children.Add(new TextBlock
                {
                    Text = "or",
                    Style = (Style)Application.Current.FindResource("CaptionText"),
                    Margin = new Thickness(2, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            foreach (var key in part.Split('+'))
            {
                keys.Children.Add(new Border
                {
                    Style = (Style)Application.Current.FindResource("Keycap"),
                    Child = new TextBlock { Text = key }
                });
            }
        }
        // Screen readers announce each row as one phrase, for example "Command palette: Ctrl+Shift+P".
        AutomationProperties.SetName(label, $"{title}: {shortcut}");
        row.Children.Add(keys);
        return row;
    }

    /// <summary>The categories in one column, or in two where both are wide enough to read; the second starts at about half the height.</summary>
    private sealed class CategoryPanel : System.Windows.Controls.Panel
    {
        private const double Gap = 24;
        private const double NarrowestColumn = 360;
        private int _firstOfSecond;

        private double ColumnWidth(double width)
        {
            var half = (width - Gap) / 2;
            return InternalChildren.Count > 1 && half >= NarrowestColumn * TextScale.WindowFactor ? half : width;
        }

        protected override System.Windows.Size MeasureOverride(System.Windows.Size available)
        {
            var column = ColumnWidth(available.Width);
            foreach (UIElement child in InternalChildren) child.Measure(new System.Windows.Size(column, double.PositiveInfinity));
            var heights = InternalChildren.Cast<UIElement>().Select(child => child.DesiredSize.Height).ToArray();
            _firstOfSecond = column == available.Width ? heights.Length
                : Enumerable.Range(1, heights.Length - 1).MinBy(first => Math.Max(heights[..first].Sum(), heights[first..].Sum()));
            return new System.Windows.Size(available.Width, Math.Max(heights[.._firstOfSecond].Sum(), heights[_firstOfSecond..].Sum()));
        }

        protected override System.Windows.Size ArrangeOverride(System.Windows.Size final)
        {
            var column = ColumnWidth(final.Width);
            var top = 0d;
            for (var index = 0; index < InternalChildren.Count; index++)
            {
                if (index == _firstOfSecond) top = 0;
                var child = InternalChildren[index];
                child.Arrange(new Rect(index < _firstOfSecond ? 0 : column + Gap, top, column, child.DesiredSize.Height));
                top += child.DesiredSize.Height;
            }
            return final;
        }
    }

    /// <summary>Visual-only keycaps; the row label already carries the shortcut for assistive technology.</summary>
    private sealed class DecorativePanel : StackPanel
    {
        protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() =>
            new DecorativePeer(this);

        private sealed class DecorativePeer(FrameworkElement owner)
            : System.Windows.Automation.Peers.FrameworkElementAutomationPeer(owner)
        {
            protected override List<System.Windows.Automation.Peers.AutomationPeer>? GetChildrenCore() => null;
            protected override bool IsControlElementCore() => false;
            protected override bool IsContentElementCore() => false;
        }
    }
}
