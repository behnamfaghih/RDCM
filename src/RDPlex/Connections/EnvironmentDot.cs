using System.Windows;
using System.Windows.Controls;

namespace RDCM;

/// <summary>The colour of an environment as a small dot. It always stands beside the environment's name.</summary>
public sealed class EnvironmentDot : Border
{
    public static readonly DependencyProperty EnvironmentProperty = DependencyProperty.Register(
        nameof(Environment), typeof(string), typeof(EnvironmentDot),
        new PropertyMetadata(null, (dot, _) => ((EnvironmentDot)dot).Update()));

    public EnvironmentDot()
    {
        Width = Height = 8;
        CornerRadius = new CornerRadius(4);
        VerticalAlignment = VerticalAlignment.Center;
        Update();
    }

    /// <summary>Production, Staging, Test or Development; anything else is the neutral dot.</summary>
    public string? Environment
    {
        get => (string?)GetValue(EnvironmentProperty);
        set => SetValue(EnvironmentProperty, value);
    }

    private void Update() => SetResourceReference(BackgroundProperty,
        ProfileEnvironment.TryNormalize(Environment, out var environment) && environment is not null
            ? ProfileEnvironment.BrushKey(environment) : "EnvironmentNoneBrush");
}
