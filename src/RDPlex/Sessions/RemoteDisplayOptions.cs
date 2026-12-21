using System.Text.Json.Serialization;

namespace RDCM;

public sealed record RemoteResolution(string Label, int Width, int Height)
{
    public bool IsFitToTab => Width == 0 && Height == 0;
}

public sealed record RemoteScale(string Label, uint Percent);

/// <summary>
/// B8: where Windows key combinations such as Alt+Tab go, as mstsc's "Apply Windows key combinations" offers. Saved as a
/// number; <see cref="FullScreen"/>, the Remote Desktop control's own default, is omitted.
/// </summary>
public enum WindowsKeyTarget
{
    FullScreen = 0,
    Remote = 1,
    Local = 2
}

/// <summary>A B8 picker choice; ToString gives screen readers the label.</summary>
public sealed record WindowsKeyChoice(string Label, WindowsKeyTarget Target)
{
    public override string ToString() => Label;
}

/// <summary>
/// B3: which monitors a full-screen session covers, as mstsc's "Use all my monitors for the remote session". Saved as a
/// number; <see cref="Current"/>, the control's own default, is omitted.
/// </summary>
public enum FullScreenMonitors
{
    Current = 0,
    All = 1
}

/// <summary>A B3 picker choice; ToString gives screen readers the label.</summary>
public sealed record MonitorChoice(string Label, FullScreenMonitors Monitors)
{
    public override string ToString() => Label;
}

/// <summary>
/// B2: a saved profile's display preferences, used when a new tab opens for it. Saved as the profile's optional
/// <c>Display</c> member, with each value only when it differs from its default (Fit to tab, 100%, windowed, Windows key
/// combinations only in full screen), so a profile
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

    /// <summary>B8: where Windows key combinations go in the new tab, set before each connection it makes.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public WindowsKeyTarget WindowsKeys { get; init; }

    /// <summary>B3: the monitors full screen covers in the new tab, set before each connection it makes.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public FullScreenMonitors Monitors { get; init; }

    [JsonIgnore]
    public bool IsDefault => Width == 0 && Height == 0 && (Scale == 0 || Scale == DefaultScale) && !StartFullScreen &&
        WindowsKeys == WindowsKeyTarget.FullScreen && Monitors == FullScreenMonitors.Current;

    /// <summary>The preferences as saved: null when every value is the default, and 100% written as omitted.</summary>
    public static ProfileDisplay? Normalize(ProfileDisplay? display) =>
        display is null || display.IsDefault ? null
        : display.Scale == DefaultScale ? display with { Scale = 0 }
        : display;

    public static ProfileDisplay? From(RemoteResolution resolution, RemoteScale scale, bool startFullScreen,
        WindowsKeyTarget windowsKeys = WindowsKeyTarget.FullScreen, FullScreenMonitors monitors = FullScreenMonitors.Current) =>
        Normalize(new() { Width = resolution.Width, Height = resolution.Height, Scale = scale.Percent, StartFullScreen = startFullScreen,
            WindowsKeys = windowsKeys, Monitors = monitors });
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

    /// <summary>B8: the choices, in mstsc's words, the default first.</summary>
    public static IReadOnlyList<WindowsKeyChoice> WindowsKeyChoices { get; } =
    [
        new("Only in full screen", WindowsKeyTarget.FullScreen),
        new("On the remote computer", WindowsKeyTarget.Remote),
        new("On this computer", WindowsKeyTarget.Local)
    ];

    /// <summary>
    /// B8: an editor's choices with the saved one selected. A value this version doesn't offer (saved by a later one) is
    /// listed as saved, so saving the form keeps it unless the user picks another.
    /// </summary>
    internal static (IReadOnlyList<WindowsKeyChoice> Choices, WindowsKeyChoice Selected) WindowsKeysFor(ProfileDisplay? display)
    {
        var target = display?.WindowsKeys ?? WindowsKeyTarget.FullScreen;
        if (WindowsKeyChoices.FirstOrDefault(choice => choice.Target == target) is { } listed)
        {
            return (WindowsKeyChoices, listed);
        }
        var saved = new WindowsKeyChoice("Set by a later version (saved)", target);
        return ([.. WindowsKeyChoices, saved], saved);
    }

    /// <summary>B3: the choices, the default first.</summary>
    public static IReadOnlyList<MonitorChoice> MonitorChoices { get; } =
    [
        new("The monitor RDPlex is on", FullScreenMonitors.Current),
        new("All monitors", FullScreenMonitors.All)
    ];

    /// <summary>B3: as <see cref="WindowsKeysFor"/>, a value saved by a later version is listed as saved.</summary>
    internal static (IReadOnlyList<MonitorChoice> Choices, MonitorChoice Selected) MonitorsFor(ProfileDisplay? display)
    {
        var monitors = display?.Monitors ?? FullScreenMonitors.Current;
        if (MonitorChoices.FirstOrDefault(choice => choice.Monitors == monitors) is { } listed)
        {
            return (MonitorChoices, listed);
        }
        var saved = new MonitorChoice("Set by a later version (saved)", monitors);
        return ([.. MonitorChoices, saved], saved);
    }

    /// <summary>
    /// B3: whether a connection's full screen spans every monitor (container-handled, with the control's UseMultimon). A
    /// value this version doesn't offer uses the default, one monitor. Never for a temporary session, nor for a control
    /// generation restricted to its window to keep a temporary session's address private.
    /// </summary>
    internal static bool SpansMonitors(FullScreenMonitors monitors, bool transient, bool windowedOnly) =>
        monitors == FullScreenMonitors.All && !transient && !windowedOnly;

    /// <summary>
    /// B8: IMsRdpClientSecuredSettings.KeyboardHookMode for a choice: 0 this computer, 1 the remote computer, 2 the remote
    /// computer only in full screen. A value this version doesn't offer uses the default, 2.
    /// </summary>
    internal static int KeyboardHookMode(WindowsKeyTarget target) => target switch
    {
        WindowsKeyTarget.Local => 0,
        WindowsKeyTarget.Remote => 1,
        _ => 2
    };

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
