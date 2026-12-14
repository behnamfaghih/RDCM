namespace RDCM;

/// <summary>
/// The environment a profile or template names (A8, A15): one of four listed names, or none. Saved as an optional
/// "Environment" member that is omitted when there is none (TD-01 rule 1). It is local metadata only: it never changes
/// how a session connects, and it isn't a credential.
/// </summary>
public static class ProfileEnvironment
{
    /// <summary>The editors' label for no environment; never saved.</summary>
    public const string NoneLabel = "None";

    public const string Limits = "Choose Production, Staging, Test, Development or None for the environment.";

    public const string Production = "Production";
    public const string Staging = "Staging";
    public const string Test = "Test";
    public const string Development = "Development";

    /// <summary>The labels RDCM offers, in the order the editor lists them after None.</summary>
    public static IReadOnlyList<string> All { get; } = [Production, Staging, Test, Development];
    public static IReadOnlyList<string> Names => All;

    /// <summary>The editors' choices: None, then the listed names.</summary>
    public static IReadOnlyList<string> Choices { get; } = [NoneLabel, .. Names];

    /// <summary>
    /// The value as held: null when blank; a listed name in its listed case; anything else trimmed, so validation
    /// refuses it rather than it being silently dropped.
    /// </summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return Names.FirstOrDefault(name => string.Equals(name, trimmed, StringComparison.OrdinalIgnoreCase)) ?? trimmed;
    }

    public static bool IsValid(string? value) => value is null || Names.Contains(value, StringComparer.Ordinal);

    /// <summary>Reads an editor's choice: None, or nothing chosen, is no environment.</summary>
    public static string? FromChoice(object? choice) => choice is string name && name != NoneLabel ? name : null;

    /// <summary>The editor's choice for a value.</summary>
    public static string ToChoice(string? value) => value ?? NoneLabel;

    public static bool TryNormalize(string? value, out string? environment)
    {
        environment = Normalize(value);
        if (IsValid(environment)) return true;
        environment = null;
        return false;
    }

    public static bool IsProduction(string? value) => Normalize(value) == Production;

    /// <summary>The badge text: PROD, STAGE, TEST or DEV; empty for none.</summary>
    public static string ShortLabel(string? value) => Normalize(value) switch
    {
        Production => "PROD",
        Staging => "STAGE",
        Test => "TEST",
        Development => "DEV",
        _ => ""
    };

    /// <summary>What screen readers hear for the badge, for example "Production environment"; empty for none.</summary>
    public static string AccessibleName(string? value) => TryNormalize(value, out var environment) && environment is not null ? $"{environment} environment" : "";

    /// <summary>The C6 fill token, for example EnvironmentProductionBrush. High Contrast maps it to Window.</summary>
    public static string BrushKey(string environment) => $"Environment{environment}Brush";

    /// <summary>The C6 badge text token, for example EnvironmentProductionTextBrush. High Contrast maps it to WindowText.</summary>
    public static string TextBrushKey(string environment) => $"Environment{environment}TextBrush";
}
