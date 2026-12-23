using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace RDCM;

/// <summary>
/// Which element a window gives the keyboard to when it's used again, for what changes while another window or program is
/// in use: a session ends, or the jump list opens a tab. The window in use always keeps the keyboard.
/// </summary>
internal static class WindowFocus
{
    /// <summary>Changes the element that a window remembers, and never brings the window forward.</summary>
    public static void Remember(Window window, UIElement target)
    {
        // A tab that gets the keyboard is selected with it.
        if (window.IsVisible && target is TabItem { IsSelected: false }) return;
        // While no element has the keyboard WPF gives it to the remembered one as well. That is also how it looks while
        // another window's remote desktop has it, and then what is typed there would go to this window. Left as it is,
        // Track corrects it later.
        if (!window.IsActive && Keyboard.FocusedElement is null && PresentationSource.FromVisual(window) is not null) return;
        FocusManager.SetFocusedElement(FocusManager.GetFocusScope(target), target);
    }

    /// <summary>
    /// Each time the window is used again: when the element it remembers can't have the keyboard any more, or is a tab that
    /// isn't the selected one now (WPF would select it), <paramref name="instead"/> gets it. When the remote desktop of
    /// <paramref name="session"/> had the keyboard, WPF gives it back to that one, whatever element the window remembers from
    /// before; if that desktop isn't shown any more, <paramref name="instead"/> gets it, or no element at all would.
    /// </summary>
    public static void Track(Window window, Func<SessionView?> session, Func<UIElement?> instead)
    {
        SessionView? left = null;
        // No element has the keyboard while a remote desktop has it, and none any more when the window is being minimised.
        window.Deactivated += (_, _) => left = Keyboard.FocusedElement is null or HwndHost && session() is { ShowsDesktop: true } shown ? shown : null;
        window.Activated += (_, _) =>
        {
            var before = left;
            left = null;
            if (before is { ShowsDesktop: true } && ReferenceEquals(before, session())) return;
            if (before is not null || FocusManager.GetFocusedElement(window) is UIElement remembered &&
                (remembered is TabItem { IsSelected: false } || !remembered.IsEnabled || !remembered.IsVisible))
            {
                instead()?.Focus();
            }
        };
    }
}
