using System.Runtime.InteropServices;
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
    /// isn't the selected one now (WPF would select it), <paramref name="instead"/> gets it. A remote desktop that had the
    /// keyboard and is still shown gets it back from WPF, whatever element the window remembers from before.
    /// </summary>
    public static void Track(Window window, Func<UIElement?> instead)
    {
        var desktop = IntPtr.Zero;
        window.Deactivated += (_, _) => desktop = HostedWindowWithKeyboard(new WindowInteropHelper(window).Handle);
        window.Activated += (_, _) =>
        {
            if (desktop != IntPtr.Zero && IsWindowVisible(desktop)) return;
            if (FocusManager.GetFocusedElement(window) is UIElement remembered &&
                (remembered is TabItem { IsSelected: false } || !remembered.IsEnabled || !remembered.IsVisible))
            {
                instead()?.Focus();
            }
        };
    }

    /// <summary>
    /// The window directly inside <paramref name="window"/> that has the keyboard in it, or zero while WPF has it. A session
    /// keeps that one when it reconnects; what is inside it is new then.
    /// </summary>
    private static IntPtr HostedWindowWithKeyboard(IntPtr window)
    {
        var inside = GetFocus();
        if (window == IntPtr.Zero || !IsChild(window, inside)) return IntPtr.Zero;
        while (GetParent(inside) is var parent && parent != window && parent != IntPtr.Zero) inside = parent;
        return inside;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetFocus();
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsChild(IntPtr parent, IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(IntPtr window);
}
