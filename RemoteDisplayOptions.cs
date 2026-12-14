using System.Text.Json.Serialization;

namespace RDCM;

public sealed record RemoteResolution(string Label, int Width, int Height)
{
    public bool IsFitToTab => Width == 0 && Height == 0;
}

public sealed record RemoteScale(string Label, uint Percent);

/// <summary>
/// B2: a saved profile's display preferences, used when a new tab opens for it. Saved as the profile's optional
/// <c>Display</c> member, with each value only when it differs from its default (Fit to tab, 100%, windowed), so a profile
/// without preferences is written exactly as 1.5.3 wrote it (TD-01). Values this version doesn't offer are kept unchanged;
/// a new tab uses the default for them.
/// </summary>
public sealed record ProfileDisplay
{
    internal const uint DefaultScale = 100;

    /// <summary>Remote desktop width in pixels; 0 with <see cref="Height"/> 0 is Fit to tab.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Width { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Height { get; init; }

    /// <summary>Remote scaling in percent; 0 (omitted) is 100%.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public uint Scale { get; init; }

    /// <summary>The new tab goes full screen when it first connects.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool StartFullScreen { get; init; }

    [JsonIgnore]
    public bool IsDefault => Width == 0 && Height == 0 && (Scale == 0 || Scale == DefaultScale) && !StartFullScreen;

    /// <summary>The preferences as saved: null when every value is the default, and 100% written as omitted.</summary>
    public static ProfileDisplay? Normalize(ProfileDisplay? display) =>
        display is null || display.IsDefault ? null
        : display.Scale == DefaultScale ? display with { Scale = 0 }
        : display;

    public static ProfileDisplay? From(RemoteResolution resolution, RemoteScale scale, bool startFullScreen) =>
        Normalize(new() { Width = resolution.Width, Height = resolution.Height, Scale = scale.Percent, StartFullScreen = startFullScreen });
}

public static class RemoteDisplayOptions
{
    public static IReadOnlyList<RemoteResolution> Resolutions { get; } =
    [
        new("Fit to tab", 0, 0),
        new("1024 × 768", 1024, 768),
        new("1280 × 720", 1280, 720),
        new("1366 × 768", 1366, 768),
        new("1600 × 900", 1600, 900),
        new("1920 × 1080", 1920, 1080),
        new("2560 × 1440", 2560, 1440)
    ];

    public static IReadOnlyList<RemoteScale> Scales { get; } =
    [
        new("100%", 100),
        new("125%", 125),
        new("150%", 150),
        new("175%", 175),
        new("200%", 200),
        new("250%", 250)
    ];

    /// <summary>The listed resolution a new tab starts with: Fit to tab when none is saved or the saved size isn't offered.</summary>
    public static RemoteResolution ResolutionFor(ProfileDisplay? display) =>
        display is null ? Resolutions[0]
        : Resolutions.FirstOrDefault(item => item.Width == display.Width && item.Height == display.Height) ?? Resolutions[0];

    /// <summary>The listed scale a new tab starts with: 100% when none is saved or the saved scale isn't offered.</summary>
    public static RemoteScale ScaleFor(ProfileDisplay? display)
    {
        var percent = display is null || display.Scale == 0 ? ProfileDisplay.DefaultScale : display.Scale;
        return Scales.FirstOrDefault(item => item.Percent == percent) ?? Scales[0];
    }
}
