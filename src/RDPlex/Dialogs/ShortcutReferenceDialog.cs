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
        Width = 520;
        Height = 600;
        MinWidth = 420;
        MinHeight = 320;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        ShowInTaskbar = false;
        ThemeManager.TrackWindow(this);
        WindowPlacer.TrackDialog(this);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var list = new StackPanel { Margin = new Thickness(24, 20, 24, 16) };
        var heading = new TextBlock
        {
            Text = "Keyboard shortcuts",
            Style = (Style)Application.Current.FindResource("TitleText")
        };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        list.Children.Add(heading);
        list.Children.Add(new TextBlock
        {
            Text = "RDPlex shortcuts work when RDPlex has keyboard focus. In a windowed remote desktop, " +
                   $"{SessionFocusRelease.LeftKeys} and {SessionFocusRelease.RightKeys} can return focus to RDPlex. " +
                   "If focus stays in the session, select the keyboard icon beside Disconnect (Release keyboard).",
            Style = (Style)Application.Current.FindResource("CaptionText"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 4)
        });

        foreach (var category in commands
                     .Where(command => command.ShowInReference && command.DisplayShortcut is not null)
                     .GroupBy(command => command.Category))
        {
            var header = new TextBlock
            {
                Text = category.Key,
                Style = (Style)Application.Current.FindResource("BodyStrongText"),
                Margin = new Thickness(0, 16, 0, 8)
            };
            AutomationProperties.SetHeadingLevel(header, AutomationHeadingLevel.Level2);
            list.Children.Add(header);
            var rows = new StackPanel();
            foreach (var command in category) rows.Children.Add(CreateRow(command.Title, command.DisplayShortcut!));
            list.Children.Add(new Border
            {
                Style = (Style)Application.Current.FindResource("Card"), Padding = new Thickness(20, 8, 16, 8), Child = rows
            });
        }

        var scroll = new ScrollViewer
        {
            Content = list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = true
        };
        AutomationProperties.SetName(scroll, "Keyboard shortcut list");
        root.Children.Add(scroll);

        var footer = new Border { Style = (Style)Application.Current.FindResource("DialogFooter") };
        Grid.SetRow(footer, 1);
        var close = new Button
        {
            Content = "Close",
            IsDefault = true,
            IsCancel = true,
            HorizontalAlignment = HorizontalAlignment.Right,
            Style = (Style)Application.Current.FindResource("DialogAccentButton")
        };
        AutomationProperties.SetName(close, "Close keyboard shortcuts");
        close.Click += (_, _) => Close();
        footer.Child = close;
        root.Children.Add(footer);
        Content = root;
        Loaded += (_, _) => scroll.Focus();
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
