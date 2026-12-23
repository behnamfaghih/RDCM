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
        Width = 1060;
        Height = 584;
        MinWidth = 420;
        MinHeight = 320;
        ShowInTaskbar = false;
        ThemeManager.TrackWindow(this);
        WindowPlacer.TrackDialog(this);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new StackPanel();
        header.SetResourceReference(MarginProperty, "DialogHeadMargin");
        var heading = new TextBlock
        {
            Text = "Keyboard shortcuts",
            Style = (Style)Application.Current.FindResource("TitleText")
        };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        header.Children.Add(heading);
        header.Children.Add(new TextBlock
        {
            Text = "Most work only when RDPlex has the keyboard, not the remote desktop.",
            Style = (Style)Application.Current.FindResource("CaptionText"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0)
        });
        root.Children.Add(header);

        var list = new CategoryPanel();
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
        // A scroll bar stands in the margin. Narrower columns would wrap their text, and could need the bar only because it's there.
        const double margin = 24, scrollBar = 10, end = 4;
        var beside = new DataTrigger { Binding = new System.Windows.Data.Binding(nameof(ScrollViewer.ComputedVerticalScrollBarVisibility)) { Source = scroll }, Value = Visibility.Visible };
        beside.Setters.Add(new Setter(MarginProperty, new Thickness(margin, 0, margin - scrollBar, end)));
        list.Style = new Style(typeof(CategoryPanel)) { Setters = { new Setter(MarginProperty, new Thickness(margin, 0, margin, end)) }, Triggers = { beside } };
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
        // The space below each one keeps the next apart; the list has its own below the last.
        var category = new StackPanel();
        category.SetResourceReference(MarginProperty, "CategoryMargin");
        var header = new TextBlock
        {
            Text = name,
            Style = (Style)Application.Current.FindResource("BodyStrongText"),
            Margin = new Thickness(0, 0, 0, 8)
        };
        AutomationProperties.SetHeadingLevel(header, AutomationHeadingLevel.Level2);
        category.Children.Add(header);
        var rows = new StackPanel();
        foreach (var command in commands) rows.Children.Add(CreateRow(command));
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
                       (EmbeddedRdpControl.ArrowKeysAlwaysLeave ? "If they don't, select" : "Turn them on in Settings, or select") +
                       $" Release keyboard in the session's toolbar. {SessionFullScreen.ExitKeys} leaves full screen.",
                Style = (Style)Application.Current.FindResource("FieldHintText")
            });
        }
        return category;
    }

    private static Grid CreateRow(AppCommand command)
    {
        var (title, shortcut) = (command.Title.TrimEnd('…'), command.DisplayShortcut!);
        var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new TextBlock { Text = command.ReferenceTitle ?? title, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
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
        // Screen readers announce each row as one phrase that says it all, for example "Next session tab: Ctrl+Tab".
        AutomationProperties.SetName(label, $"{title}: {shortcut}");
        row.Children.Add(keys);
        return row;
    }

    /// <summary>The categories in up to three columns that are wide enough to read, in their order and about equally tall.</summary>
    private sealed class CategoryPanel : System.Windows.Controls.Panel
    {
        private const double Gap = 24;
        // Three of these fit the window's usual width with room to spare for Windows' own frame.
        private const double NarrowestColumn = 300;
        private const int MostColumns = 3;
        private int[] _columnOf = [];
        private double _columnWidth;

        protected override System.Windows.Size MeasureOverride(System.Windows.Size available)
        {
            var columns = Math.Clamp((int)((available.Width + Gap) / (NarrowestColumn * TextScale.WindowFactor + Gap)), 1, Math.Clamp(InternalChildren.Count, 1, MostColumns));
            _columnWidth = (available.Width - (columns - 1) * Gap) / columns;
            foreach (UIElement child in InternalChildren) child.Measure(new System.Windows.Size(_columnWidth, double.PositiveInfinity));
            var heights = InternalChildren.Cast<UIElement>().Select(child => child.DesiredSize.Height).ToArray();
            _columnOf = Arrangements(heights.Length, columns).MinBy(columnOf => Tallest(heights, columnOf)) ?? [];
            // Nothing comes after the last category, so its space isn't counted.
            var after = InternalChildren.OfType<FrameworkElement>().Select(child => child.Margin.Bottom).DefaultIfEmpty().Max();
            return new System.Windows.Size(available.Width, Math.Max(0, Tallest(heights, _columnOf) - after));
        }

        protected override System.Windows.Size ArrangeOverride(System.Windows.Size final)
        {
            var tops = new double[MostColumns];
            for (var index = 0; index < InternalChildren.Count; index++)
            {
                var (child, column) = (InternalChildren[index], _columnOf[index]);
                child.Arrange(new Rect(column * (_columnWidth + Gap), tops[column], _columnWidth, child.DesiredSize.Height));
                tops[column] += child.DesiredSize.Height;
            }
            return final;
        }

        private static double Tallest(double[] heights, int[] columnOf) =>
            heights.Select((height, index) => (Height: height, Column: columnOf[index])).GroupBy(item => item.Column).Select(column => column.Sum(item => item.Height)).DefaultIfEmpty().Max();

        /// <summary>Every way to put the categories, in their order, into the columns.</summary>
        private static IEnumerable<int[]> Arrangements(int count, int columns)
        {
            IEnumerable<int[]> found = [[]];
            for (var index = 0; index < count; index++)
                found = found.SelectMany(columnOf => Enumerable.Range(columnOf.LastOrDefault(), columns - columnOf.LastOrDefault()).Take(2), (columnOf, column) => columnOf.Append(column).ToArray());
            return found.Where(columnOf => columnOf.Length == 0 || columnOf[0] == 0);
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
