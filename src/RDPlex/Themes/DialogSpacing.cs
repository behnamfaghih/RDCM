using System.Windows;

namespace RDCM;

/// <summary>
/// A dialog's margins, smaller on a short screen. A 1920 x 1080 screen at 175% leaves a window 569 units, taskbar and scale
/// taken off, and the tallest dialog wants 664. Its page then fits because the space around it gives way, not by scrolling.
/// </summary>
internal static class DialogSpacing
{
    /// <summary>Below this work area height, in a window's own units. 1920 x 1080 at 150% has 672.</summary>
    internal const double ShortScreen = 640;

    private static readonly (string Token, object Value)[] Short =
    [
        ("DialogHeadMargin", new Thickness(24, 12, 24, 12)), ("FormHeadMargin", new Thickness(24, 12, 24, 8)),
        ("DialogFooterPadding", new Thickness(24, 12, 24, 12)), ("CardPadding", new Thickness(24, 16, 24, 16)),
        ("EditorHeadHeight", 48d), ("SettingRowHeight", 60d), ("CategoryMargin", new Thickness(0, 0, 0, 12))
    ];

    public static void Fit(Window dialog, double workAreaHeight)
    {
        foreach (var (token, value) in Short)
        {
            if (workAreaHeight < ShortScreen) dialog.Resources[token] = value;
            else if (dialog.Resources.Contains(token)) dialog.Resources.Remove(token);
        }
    }
}
