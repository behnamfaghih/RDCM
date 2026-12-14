using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace RDCM;

/// <summary>
/// A15: a profile's environment as text (PROD, STAGE, TEST, DEV) on its environment colour, never colour alone. The
/// brushes are references to the C6 environment tokens, so a theme change applies at once; in High Contrast those tokens
/// are WindowText on Window, so the badge is text only. Collapsed when there is no label. Not focusable: screen readers
/// hear "Production environment" through the text, and rows and tabs also carry it in their accessible names.
/// </summary>
public sealed class EnvironmentBadge : Border
{
    public static readonly DependencyProperty EnvironmentProperty = DependencyProperty.Register(
        nameof(Environment), typeof(string), typeof(EnvironmentBadge),
        new PropertyMetadata(null, (badge, _) => ((EnvironmentBadge)badge).Update()));

    public EnvironmentBadge()
    {
        Label = new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        Label.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeCaption");
        Child = Label;
        CornerRadius = new CornerRadius(3);
        Padding = new Thickness(5, 0, 5, 1);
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

    internal TextBlock Label { get; }

    private void Update()
    {
        if (!ProfileEnvironment.TryNormalize(Environment, out var environment) || environment is null)
        {
            Visibility = Visibility.Collapsed;
            Label.Text = "";
            ToolTip = null;
            AutomationProperties.SetName(Label, "");
            ClearValue(BackgroundProperty);
            Label.ClearValue(TextBlock.ForegroundProperty);
            return;
        }
        Label.Text = ProfileEnvironment.ShortLabel(environment);
        SetResourceReference(BackgroundProperty, ProfileEnvironment.BrushKey(environment));
        Label.SetResourceReference(TextBlock.ForegroundProperty, ProfileEnvironment.TextBrushKey(environment));
        var name = ProfileEnvironment.AccessibleName(environment);
        AutomationProperties.SetName(Label, name);
        ToolTip = name;
        Visibility = Visibility.Visible;
    }
}
