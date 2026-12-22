using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;

namespace RDCM;

/// <summary>
/// A session's state as a small sign: a green dot when connected, a blue ring while connecting, a warning sign when it
/// failed and a grey ring when disconnected. Red, amber and purple dots stay free for environments. The state is in words
/// beside it or in the accessible name of its row or tab, so screen readers skip it. Nothing shows without a session.
/// </summary>
public sealed class SessionMark : Grid
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(string), typeof(SessionMark),
        new PropertyMetadata(SessionIndicator.None, (mark, _) => ((SessionMark)mark).Update()));

    private readonly Ellipse _dot = new() { Width = 8, Height = 8, StrokeThickness = 2 };
    private readonly Glyph _warning = new() { Text = "\uE7BA", FontSize = 12 };

    public SessionMark()
    {
        _warning.SetResourceReference(StyleProperty, "IconGlyph");
        _warning.FontSize = 12;
        _warning.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
        _warning.Margin = new Thickness(-2, 0, -2, 0);
        Children.Add(_dot);
        Children.Add(_warning);
        VerticalAlignment = VerticalAlignment.Center;
        Update();
    }

    /// <summary>One of <see cref="SessionIndicator"/>'s names.</summary>
    public string State
    {
        get => (string)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    private void Update()
    {
        Visibility = State is SessionIndicator.None or null ? Visibility.Collapsed : Visibility.Visible;
        _warning.Visibility = State == SessionIndicator.Failed ? Visibility.Visible : Visibility.Collapsed;
        _dot.Visibility = State == SessionIndicator.Failed ? Visibility.Collapsed : Visibility.Visible;
        if (State == SessionIndicator.Connected) _dot.SetResourceReference(Shape.FillProperty, "SuccessBrush");
        else _dot.ClearValue(Shape.FillProperty);
        _dot.SetResourceReference(Shape.StrokeProperty, State switch
        {
            SessionIndicator.Connected => "SuccessBrush",
            SessionIndicator.Busy => "AccentBrush",
            _ => "TertiaryText"
        });
    }
}
