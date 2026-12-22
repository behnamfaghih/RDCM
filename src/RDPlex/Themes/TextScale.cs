using System.Windows;
using Microsoft.Win32;

namespace RDCM;

/// <summary>
/// Windows' text size (Settings, Accessibility, Text size: 100 to 225%). WPF doesn't follow it, so RDPlex scales its own
/// font sizes. Larger text grows less than small text, as in Windows, because it is readable sooner and has less room.
/// </summary>
internal static class TextScale
{
    /// <summary>Above this a few layouts trade an icon or a fixed height for room for the words.</summary>
    internal const double Large = 1.5;

    public const double Largest = 2.25;

    private static readonly (string Token, double Size, double Share)[] Sizes =
    [
        ("FontSizeCaption", 12, 1), ("FontSizeBody", 14, 1), ("FontSizeIcon", 16, 0.8),
        ("FontSizeSubtitle", 18, 0.8), ("FontSizeTitle", 22, 0.6), ("FontSizeDisplay", 28, 0.5),
        ("TabStripHeight", 44, 0.5)
    ];

    /// <summary>The factor in use: 1 at Windows' default text size.</summary>
    public static double Factor { get; private set; } = 1;

    /// <summary>How much larger a window has to be for the text in it: between the text's own growth and none.</summary>
    public static double WindowFactor => 1 + (Factor - 1) * 0.6;

    public static double Read()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Accessibility");
            return key?.GetValue("TextScaleFactor") is int percent ? Math.Clamp(percent / 100d, 1, Largest) : 1;
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            AppLog.Warning("Windows' text size couldn't be read; RDPlex uses the default size.", exception);
            return 1;
        }
    }

    public static void Apply(ResourceDictionary resources, double factor)
    {
        Factor = Math.Clamp(factor, 1, Largest);
        foreach (var (token, size, share) in Sizes) resources[token] = Math.Round(size * (1 + (Factor - 1) * share), 1);
    }
}
