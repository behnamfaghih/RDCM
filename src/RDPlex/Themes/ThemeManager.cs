using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Color = System.Windows.Media.Color;
using SystemColors = System.Windows.SystemColors;

namespace RDCM;

public static class ThemeManager
{
    private const int DwmUseImmersiveDarkModeLegacy = 19;
    private const int DwmUseImmersiveDarkMode = 20;
    private const uint WmNcActivate = 0x0086;
    private const int DwmCaptionColor = 35;
    private const int DwmTextColor = 36;
    private const int DwmColorDefault = unchecked((int)0xFFFFFFFF);

    private static Dictionary<string, Color> _palette = DarkPalette();
    private static bool _isDark = true;
    private static bool _isHighContrast;

    /// <summary>The roles that a chosen row can show, and that High Contrast draws in the selection's text colour there.</summary>
    private static readonly string[] TextOnSelection =
    [
        "PrimaryText", "SecondaryText", "TertiaryText", "AccentText", "AccentBrush", "ChipText", "ChipBorder", "QuietButtonBorder", "QuietButtonText", "SuccessBrush", "WarningBrush", "FavoriteBrush",
        "ErrorBrush", "ConnectedBrush", "BorderBrushColor", "StrongBorderBrush", "InputStrokeBrush", "CardBorder", "DividerBrush", "PopupBorder", "SearchMatchBackground",
        "EnvironmentProductionBrush", "EnvironmentStagingBrush", "EnvironmentTestBrush", "EnvironmentDevelopmentBrush",
        "EnvironmentProductionTextBrush", "EnvironmentStagingTextBrush", "EnvironmentTestTextBrush", "EnvironmentDevelopmentTextBrush"
    ];

    /// <summary>And those it draws in the selection colour itself: what lies behind a button or a tag in the row, or its tooltip.</summary>
    private static readonly string[] BackgroundOnSelection =
        ["ControlBackground", "ControlHover", "ControlPressed", "PanelHover", "CardBackground", "ChipBackground", "IconBackground", "PopupBackground", "SearchMatchText"];

    /// <summary>One for each thread with windows, because the rows that use it belong to that thread.</summary>
    [ThreadStatic]
    private static ResourceDictionary? _selectionColors;

    /// <summary>
    /// High Contrast paints a chosen row in the system's selection colour, where the window's text colour can vanish, so
    /// everything in the row uses the selection's own pair of colours. Empty in Light and Dark: their chosen rows keep
    /// the usual colours. See <see cref="UiAssist.IsOnSelectionProperty"/>.
    /// </summary>
    internal static ResourceDictionary SelectionColors => _selectionColors ??= FillSelectionColors(new ResourceDictionary());

    private static ResourceDictionary FillSelectionColors(ResourceDictionary colors)
    {
        foreach (var key in TextOnSelection) Fill(key, "SelectedText");
        foreach (var key in BackgroundOnSelection) Fill(key, "SelectedBackground");
        return colors;

        void Fill(string key, string role)
        {
            if (!_isHighContrast)
            {
                colors.Remove(key);
                return;
            }
            var brush = new SolidColorBrush(_palette[role]);
            brush.Freeze();
            colors[key] = brush;
        }
    }

    /// <summary>True while a Windows contrast theme decides every colour.</summary>
    internal static bool IsHighContrast => _isHighContrast;

    /// <summary>For checks: High Contrast's colours, also in a window that applies its settings when it opens.</summary>
    internal static bool SimulateHighContrast { get; set; }

    public static void Apply(string appearance)
    {
        var app = System.Windows.Application.Current;
        var highContrast = SystemParameters.HighContrast || SimulateHighContrast;
        _isHighContrast = highContrast;
        _isDark = !highContrast && appearance switch
        {
            "Light" => false,
            "Dark" => true,
            _ => !IsWindowsLightTheme()
        };
        _palette = highContrast
            ? HighContrastPalette()
            : _isDark ? DarkPalette() : LightPalette();

        foreach (var (key, color) in _palette)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            app.Resources[key] = brush;
        }
        FillSelectionColors(SelectionColors);

        // Selected text shows through a tint of the accent colour. High Contrast needs Windows' own pair of colours instead.
        app.Resources["TextSelectionOpacity"] = highContrast ? 1d : 0.4;
        // The field with the cursor: there a change of colour alone can be too faint, such as dark purple beside black.
        app.Resources["InputFocusOutline"] = new Thickness(highContrast ? 2 : 0);
        app.Resources["InputFocusLineHeight"] = highContrast ? 0d : 2d;
        // Without its colour the line above a Production session would only look like an edge; the word is in the toolbar.
        app.Resources["ProductionLineHeight"] = highContrast ? 0d : 2d;

        TextScale.Apply(app.Resources, TextScale.Read());

        // C10: motion follows the Windows "Animation effects" setting. MainWindow calls Apply again when it changes.
        MotionPolicy.Apply(app.Resources, SystemParameters.ClientAreaAnimation);

        foreach (Window window in app.Windows)
        {
            ApplyWindowChrome(window);
        }
    }

    /// <summary>The colour roles of the "Light", "Dark" or "HighContrast" palette.</summary>
    public static IReadOnlyDictionary<string, Color> GetPalette(string name) => name switch
    {
        "Light" => LightPalette(),
        "Dark" => DarkPalette(),
        "HighContrast" => HighContrastPalette(),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Expected Light, Dark or HighContrast.")
    };

    /// <summary>
    /// Matches the native title bar to the active palette (dark mode on Windows 10 20H1+,
    /// caption colour on Windows 11). Unsupported attributes are ignored by DWM.
    /// </summary>
    public static void ApplyWindowChrome(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        // The size of a window that fits its content is rounded, which can leave a line of pixels under its footer that no
        // element draws: black without this.
        if (window.SizeToContent != SizeToContent.Manual && window.WindowStyle != WindowStyle.None && HwndSource.FromHwnd(handle)?.CompositionTarget is { } target)
        {
            target.BackgroundColor = _palette["HeaderBackground"];
        }

        var dark = _isDark ? 1 : 0;
        // Where attribute 20 can't be read (older builds use 19), nothing is sent, as before.
        var changed = DwmGetWindowAttribute(handle, DwmUseImmersiveDarkMode, out var current, sizeof(int)) == 0 && current != dark;
        if (DwmSetWindowAttribute(handle, DwmUseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
        {
            DwmSetWindowAttribute(handle, DwmUseImmersiveDarkModeLegacy, ref dark, sizeof(int));
        }
        // C14: on a hosted Windows Server 2022 runner an active main window with session tabs kept its old caption after
        // a theme change (the screen and PrintWindow agreed). Setting the attribute again and SWP_FRAMECHANGED didn't
        // repaint it; an inactive and an active WM_NCACTIVATE did. An inactive window repaints when it's activated.
        if (changed && window.IsActive)
        {
            SendMessage(handle, WmNcActivate, IntPtr.Zero, IntPtr.Zero);
            SendMessage(handle, WmNcActivate, new IntPtr(1), IntPtr.Zero);
        }

        var caption = DwmColorDefault;
        var text = DwmColorDefault;
        if (!SystemParameters.HighContrast)
        {
            caption = ToColorRef(_palette["HeaderBackground"]);
            text = ToColorRef(_palette["PrimaryText"]);
        }
        DwmSetWindowAttribute(handle, DwmCaptionColor, ref caption, sizeof(int));
        DwmSetWindowAttribute(handle, DwmTextColor, ref text, sizeof(int));
    }

    /// <summary>Attaches title bar theming to a window before it is first shown, and gives it RDPlex's icon.</summary>
    public static void TrackWindow(Window window)
    {
        window.Icon ??= _icon ??= System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/RDPlex;component/Assets/RDCM.ico"));
        window.SourceInitialized += (_, _) => ApplyWindowChrome(window);
    }

    /// <summary>One for each thread with windows: an icon's decoder belongs to the thread that read it.</summary>
    [ThreadStatic]
    private static ImageSource? _icon;

    private static int ToColorRef(Color color) => color.R | color.G << 8 | color.B << 16;

    private static Dictionary<string, Color> DarkPalette() => new()
    {
        ["WindowBackground"] = Rgb(0x1A1E25),
        ["HeaderBackground"] = Rgb(0x15181E),
        ["SurfaceBackground"] = Rgb(0x171A20),
        ["CardBackground"] = Rgb(0x20242C),
        ["CardBorder"] = Rgb(0x2D323C),
        ["ControlBackground"] = Rgb(0x262B34),
        ["ControlHover"] = Rgb(0x2F3541),
        ["ControlPressed"] = Rgb(0x21252D),
        ["InputFocusBackground"] = Rgb(0x1C2027),
        ["BorderBrushColor"] = Rgb(0x3C434F),
        ["StrongBorderBrush"] = Rgb(0x929BAB),
        ["DividerBrush"] = Rgb(0x2D323C),
        ["PanelHover"] = Rgb(0x262B34),
        ["SelectedBackground"] = Rgb(0x2C3340),
        ["SelectedText"] = Rgb(0xEDF0F5),
        ["SelectionBar"] = Rgb(0x8AB4FF),
        ["TrackBackground"] = Rgb(0x14171C),
        ["TrackBorder"] = Rgb(0x14171C),
        ["DisabledTrackBorder"] = Rgb(0x14171C),
        ["SegmentBackground"] = Rgb(0x363E4B),
        ["SegmentText"] = Rgb(0xEDF0F5),
        ["ChipBackground"] = Rgb(0x263655),
        ["ChipBorder"] = Rgb(0x263655),
        ["QuietButtonBorder"] = Colors.Transparent,
        ["ChipText"] = Rgb(0xB9D1FF),
        ["SearchMatchBackground"] = Rgb(0x6B5512),
        ["SearchMatchText"] = Rgb(0xF6F8FB),
        ["PrimaryText"] = Rgb(0xEDF0F5),
        ["SecondaryText"] = Rgb(0xB4BCCA),
        ["TertiaryText"] = Rgb(0x98A1B1),
        ["DisabledText"] = Rgb(0x6B7382),
        ["AccentBrush"] = Rgb(0x8AB4FF),
        ["AccentText"] = Rgb(0xA5C5FF),
        ["AccentButtonBackground"] = Rgb(0x8AB4FF),
        ["AccentButtonHover"] = Rgb(0xA5C5FF),
        ["AccentButtonPressed"] = Rgb(0x76A3F2),
        ["AccentButtonBorder"] = Rgb(0x8AB4FF),
        ["AccentForeground"] = Rgb(0x0F1F3D),
        ["SuccessBrush"] = Rgb(0x4CC38A),
        ["WarningBrush"] = Rgb(0xFFC266),
        ["FavoriteBrush"] = Rgb(0xF2C14E),
        ["ErrorBrush"] = Rgb(0xFF9BA8),
        ["FocusBrush"] = Rgb(0xFFFFFF),
        ["PopupBackground"] = Rgb(0x262B34),
        ["PopupBorder"] = Rgb(0x3C434F),
        ["ScrollThumb"] = Rgb(0x565E6C),
        ["ScrollThumbHover"] = Rgb(0x7A8394),
        ["IconBackground"] = Rgb(0x263655),
        ["InputStrokeBrush"] = Rgb(0x7F8898),
        ["InputFocusStroke"] = Rgb(0x7F8898),
        ["QuietButtonText"] = Rgb(0xA5C5FF),
        ["TileBackground"] = Rgb(0x8AB4FF),
        ["TileText"] = Rgb(0x0F1F3D),
        ["DisabledStrokeBrush"] = Rgb(0x2D323C),
        ["FocusStrokeBrush"] = Rgb(0xFFFFFF),
        ["FocusInnerBrush"] = Colors.Transparent,
        ["ConnectedBrush"] = Rgb(0x4CC38A),
        ["EnvironmentProductionBrush"] = Rgb(0xF0788A),
        ["EnvironmentStagingBrush"] = Rgb(0xFFC266),
        ["EnvironmentTestBrush"] = Rgb(0xC3A1F2),
        ["EnvironmentDevelopmentBrush"] = Rgb(0x8AB4FF),
        ["EnvironmentProductionTextBrush"] = Rgb(0xFF9BA8),
        ["EnvironmentStagingTextBrush"] = Rgb(0xFFC266),
        ["EnvironmentTestTextBrush"] = Rgb(0xCDB2F5),
        ["EnvironmentDevelopmentTextBrush"] = Rgb(0xA5C5FF)
    };

    private static Dictionary<string, Color> LightPalette() => new()
    {
        ["WindowBackground"] = Rgb(0xF4F6F9),
        ["HeaderBackground"] = Rgb(0xECEFF4),
        ["SurfaceBackground"] = Rgb(0xF9FAFC),
        ["CardBackground"] = Rgb(0xFFFFFF),
        ["CardBorder"] = Rgb(0xE3E7ED),
        ["ControlBackground"] = Rgb(0xFFFFFF),
        ["ControlHover"] = Rgb(0xF1F4F8),
        ["ControlPressed"] = Rgb(0xE6EAF0),
        ["InputFocusBackground"] = Rgb(0xFFFFFF),
        ["BorderBrushColor"] = Rgb(0xCFD6E0),
        ["StrongBorderBrush"] = Rgb(0x5F697A),
        ["DividerBrush"] = Rgb(0xE0E5EC),
        ["PanelHover"] = Rgb(0xE9EDF3),
        ["SelectedBackground"] = Rgb(0xE3E8F0),
        ["SelectedText"] = Rgb(0x1A1E26),
        ["SelectionBar"] = Rgb(0x2B62C9),
        ["TrackBackground"] = Rgb(0xE9EDF3),
        ["TrackBorder"] = Rgb(0xE9EDF3),
        ["DisabledTrackBorder"] = Rgb(0xE9EDF3),
        ["SegmentBackground"] = Rgb(0xFFFFFF),
        ["SegmentText"] = Rgb(0x1A1E26),
        ["ChipBackground"] = Rgb(0xE6EDFA),
        ["ChipBorder"] = Rgb(0xE6EDFA),
        ["QuietButtonBorder"] = Colors.Transparent,
        ["ChipText"] = Rgb(0x1E4A9C),
        ["SearchMatchBackground"] = Rgb(0xFCE8A6),
        ["SearchMatchText"] = Rgb(0x1A1E26),
        ["PrimaryText"] = Rgb(0x1A1E26),
        ["SecondaryText"] = Rgb(0x566072),
        ["TertiaryText"] = Rgb(0x5F697A),
        ["DisabledText"] = Rgb(0x9AA3B2),
        ["AccentBrush"] = Rgb(0x2B62C9),
        ["AccentText"] = Rgb(0x2458B8),
        ["AccentButtonBackground"] = Rgb(0x2B62C9),
        ["AccentButtonHover"] = Rgb(0x2458B8),
        ["AccentButtonPressed"] = Rgb(0x1E4A9C),
        ["AccentButtonBorder"] = Rgb(0x2458B8),
        ["AccentForeground"] = Rgb(0xFFFFFF),
        ["SuccessBrush"] = Rgb(0x14733F),
        ["WarningBrush"] = Rgb(0x8F5500),
        ["FavoriteBrush"] = Rgb(0xB07800),
        ["ErrorBrush"] = Rgb(0xB3261E),
        ["FocusBrush"] = Rgb(0x1A1E26),
        ["PopupBackground"] = Rgb(0xFFFFFF),
        ["PopupBorder"] = Rgb(0xCFD6E0),
        ["ScrollThumb"] = Rgb(0xA3ABB8),
        ["ScrollThumbHover"] = Rgb(0x7F8898),
        ["IconBackground"] = Rgb(0xE6EDFA),
        ["InputStrokeBrush"] = Rgb(0x7A8394),
        ["InputFocusStroke"] = Rgb(0x7A8394),
        ["QuietButtonText"] = Rgb(0x2458B8),
        ["TileBackground"] = Rgb(0x2B62C9),
        ["TileText"] = Rgb(0xFFFFFF),
        ["DisabledStrokeBrush"] = Rgb(0xE0E5EC),
        ["FocusStrokeBrush"] = Rgb(0x1A1E26),
        ["FocusInnerBrush"] = Colors.Transparent,
        ["ConnectedBrush"] = Rgb(0x1E8E5A),
        ["EnvironmentProductionBrush"] = Rgb(0xC4314B),
        ["EnvironmentStagingBrush"] = Rgb(0xB86E00),
        ["EnvironmentTestBrush"] = Rgb(0x7A52B3),
        ["EnvironmentDevelopmentBrush"] = Rgb(0x2B62C9),
        ["EnvironmentProductionTextBrush"] = Rgb(0xA3243B),
        ["EnvironmentStagingTextBrush"] = Rgb(0x8F5500),
        ["EnvironmentTestTextBrush"] = Rgb(0x6A44A3),
        ["EnvironmentDevelopmentTextBrush"] = Rgb(0x2458B8)
    };

    /// <summary>High Contrast maps every role to a Windows system colour; environment dots and names are WindowText.</summary>
    private static Dictionary<string, Color> HighContrastPalette() => new()
    {
        ["WindowBackground"] = SystemColors.WindowColor,
        ["HeaderBackground"] = SystemColors.WindowColor,
        ["SurfaceBackground"] = SystemColors.WindowColor,
        ["CardBackground"] = SystemColors.WindowColor,
        ["CardBorder"] = SystemColors.WindowTextColor,
        // The whole row is in the selection's colour, so a bar in another one would look like a piece cut out of it.
        ["SelectionBar"] = SystemColors.HighlightColor,
        ["TrackBackground"] = SystemColors.WindowColor,
        ["TrackBorder"] = SystemColors.WindowTextColor,
        ["DisabledTrackBorder"] = SystemColors.GrayTextColor,
        ["SegmentBackground"] = SystemColors.HighlightColor,
        ["SegmentText"] = SystemColors.HighlightTextColor,
        ["ChipBackground"] = SystemColors.WindowColor,
        // Fills and tints are gone here, so a tag and an action in words have an outline that they don't need elsewhere.
        ["ChipBorder"] = SystemColors.WindowTextColor,
        ["QuietButtonBorder"] = SystemColors.WindowTextColor,
        ["ChipText"] = SystemColors.WindowTextColor,
        ["ConnectedBrush"] = SystemColors.WindowTextColor,
        ["ControlBackground"] = SystemColors.ControlColor,
        ["ControlHover"] = SystemColors.ControlColor,
        ["ControlPressed"] = SystemColors.ControlColor,
        ["InputFocusBackground"] = SystemColors.WindowColor,
        ["BorderBrushColor"] = SystemColors.WindowTextColor,
        ["StrongBorderBrush"] = SystemColors.HighlightColor,
        ["DividerBrush"] = SystemColors.WindowTextColor,
        ["PanelHover"] = SystemColors.ControlColor,
        ["SelectedBackground"] = SystemColors.HighlightColor,
        ["SelectedText"] = SystemColors.HighlightTextColor,
        ["SearchMatchBackground"] = SystemColors.HighlightColor,
        ["SearchMatchText"] = SystemColors.HighlightTextColor,
        ["PrimaryText"] = SystemColors.WindowTextColor,
        ["SecondaryText"] = SystemColors.WindowTextColor,
        ["TertiaryText"] = SystemColors.WindowTextColor,
        ["DisabledText"] = SystemColors.GrayTextColor,
        ["AccentBrush"] = SystemColors.HighlightColor,
        ["AccentText"] = SystemColors.HotTrackColor,
        ["AccentButtonBackground"] = SystemColors.HighlightColor,
        ["AccentButtonHover"] = SystemColors.HighlightColor,
        ["AccentButtonPressed"] = SystemColors.HighlightColor,
        ["AccentButtonBorder"] = SystemColors.WindowTextColor,
        ["AccentForeground"] = SystemColors.HighlightTextColor,
        ["SuccessBrush"] = SystemColors.WindowTextColor,
        ["WarningBrush"] = SystemColors.WindowTextColor,
        ["FavoriteBrush"] = SystemColors.WindowTextColor,
        ["ErrorBrush"] = SystemColors.WindowTextColor,
        ["FocusBrush"] = SystemColors.WindowTextColor,
        ["PopupBackground"] = SystemColors.WindowColor,
        ["PopupBorder"] = SystemColors.WindowTextColor,
        ["ScrollThumb"] = SystemColors.WindowTextColor,
        ["ScrollThumbHover"] = SystemColors.HighlightColor,
        ["IconBackground"] = SystemColors.ControlColor,
        ["InputStrokeBrush"] = SystemColors.WindowTextColor,
        ["InputFocusStroke"] = SystemColors.HighlightColor,
        // With an outline of its own an action in words is a button, not a link.
        ["QuietButtonText"] = SystemColors.WindowTextColor,
        // The accent colour means "chosen" here, so an icon's tile has an outline instead.
        ["TileBackground"] = SystemColors.WindowColor,
        ["TileText"] = SystemColors.WindowTextColor,
        ["DisabledStrokeBrush"] = SystemColors.GrayTextColor,
        ["FocusStrokeBrush"] = SystemColors.WindowTextColor,
        ["FocusInnerBrush"] = SystemColors.HighlightTextColor,
        ["EnvironmentProductionBrush"] = SystemColors.WindowTextColor,
        ["EnvironmentStagingBrush"] = SystemColors.WindowTextColor,
        ["EnvironmentTestBrush"] = SystemColors.WindowTextColor,
        ["EnvironmentDevelopmentBrush"] = SystemColors.WindowTextColor,
        ["EnvironmentProductionTextBrush"] = SystemColors.WindowTextColor,
        ["EnvironmentStagingTextBrush"] = SystemColors.WindowTextColor,
        ["EnvironmentTestTextBrush"] = SystemColors.WindowTextColor,
        ["EnvironmentDevelopmentTextBrush"] = SystemColors.WindowTextColor
    };

    private static Color Rgb(int value) =>
        Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);

    private static bool IsWindowsLightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int value && value != 0;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
}
