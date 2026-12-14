using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;

namespace RDCM;

/// <summary>
/// Motion policy (C10). Follows the Windows "Animation effects" setting (client-area animation). When it is off, every
/// motion token is zero and the connecting indicator stops and hides. When it is on, transitions last 150 ms or less.
/// Drop-downs, menus and tooltips never animate, because they can open over a connected session (TD-09 airspace).
/// </summary>
public sealed class MotionPolicy : INotifyPropertyChanged
{
    public static readonly TimeSpan FastDuration = TimeSpan.FromMilliseconds(83);
    public static readonly TimeSpan NormalDuration = TimeSpan.FromMilliseconds(150);

    private static readonly ResourceKey[] SystemPopupAnimationKeys =
    [
        SystemParameters.MenuPopupAnimationKey,
        SystemParameters.ToolTipPopupAnimationKey,
        SystemParameters.ComboBoxPopupAnimationKey
    ];

    private MotionPolicy()
    {
    }

    /// <summary>The shared policy that templates bind to (for example the activity bar).</summary>
    public static MotionPolicy Current { get; } = new();

    public bool AnimationsEnabled { get; private set; } = SystemParameters.ClientAreaAnimation;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Publishes the motion tokens. ThemeManager calls this with the current Windows setting, and again whenever a
    /// system parameter changes, so a change made while RDCM is running takes effect at once.
    /// </summary>
    public static void Apply(ResourceDictionary resources, bool animationsEnabled)
    {
        resources["MotionDurationNone"] = new Duration(TimeSpan.Zero);
        resources["MotionDurationFast"] = new Duration(animationsEnabled ? FastDuration : TimeSpan.Zero);
        resources["MotionDurationNormal"] = new Duration(animationsEnabled ? NormalDuration : TimeSpan.Zero);
        // Drop-downs, menus and tooltips can open over a connected session, so they never animate (TD-09 airspace).
        resources["MotionPopupAnimation"] = PopupAnimation.None;
        foreach (var key in SystemPopupAnimationKeys)
        {
            resources[key] = PopupAnimation.None;
        }

        if (Current.AnimationsEnabled != animationsEnabled)
        {
            Current.AnimationsEnabled = animationsEnabled;
            Current.PropertyChanged?.Invoke(Current, new PropertyChangedEventArgs(nameof(AnimationsEnabled)));
        }
    }
}
