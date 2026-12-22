using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace RDCM;

/// <summary>
/// A15: a profile's environment as its name beside a dot in its colour, never colour alone. The brushes are references to
/// the C6 environment tokens, so a theme change applies at once; in High Contrast both are WindowText. Collapsed when there
/// is no environment. Not focusable: screen readers hear "Production environment" through the text, and rows and tabs also
/// carry it in their accessible names.
/// </summary>
public sealed class EnvironmentBadge : Border
{
    public static readonly DependencyProperty EnvironmentProperty = DependencyProperty.Register(
        nameof(Environment), typeof(string), typeof(EnvironmentBadge),
        new PropertyMetadata(null, (badge, _) => ((EnvironmentBadge)badge).Update()));

    public EnvironmentBadge()
    {
        Label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        Label.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeCaption");
        var content = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        content.Children.Add(Dot);
        content.Children.Add(Label);
        Child = content;
        VerticalAlignment = VerticalAlignment.Center;
        Focusable = false;
        Update();
    }

    /// <summary>Production, Staging, Test or Development; anything else shows nothing.</summary>
    public string? Environment
    {
        get => (string?)GetValue(EnvironmentProperty);
        set => SetValue(EnvironmentProperty, value);
    }

    /// <summary>False where another dot is close by (a tab's state): the word in its colour is enough there.</summary>
    public bool ShowsDot
    {
        get => Dot.Visibility == Visibility.Visible;
        set
        {
            Dot.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            Label.Margin = new Thickness(value ? 6 : 0, 0, 0, 0);
        }
    }

    internal TextBlock Label { get; }

    private EnvironmentDot Dot { get; } = new();

    private void Update()
    {
        if (!ProfileEnvironment.TryNormalize(Environment, out var environment) || environment is null)
        {
            Visibility = Visibility.Collapsed;
            Label.Text = "";
            ToolTip = null;
            AutomationProperties.SetName(Label, "");
            Label.ClearValue(TextBlock.ForegroundProperty);
            return;
        }
        Label.Text = environment;
        Dot.Environment = environment;
        Label.SetResourceReference(TextBlock.ForegroundProperty, ProfileEnvironment.TextBrushKey(environment));
        var name = ProfileEnvironment.AccessibleName(environment);
        AutomationProperties.SetName(Label, name);
        ToolTip = name;
        Visibility = Visibility.Visible;
    }
}
