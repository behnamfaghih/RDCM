using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RDCM;
using Button = System.Windows.Controls.Button;
using Application = System.Windows.Application;
using Color = System.Windows.Media.Color;
using ComboBox = System.Windows.Controls.ComboBox;
using StackPanel = System.Windows.Controls.StackPanel;
using TextBox = System.Windows.Controls.TextBox;

/// <summary>What the sixth independent review of the interface's pictures found, each kept right by a check. Fictional data only.</summary>
internal static class SixthReviewChecks
{
    /// <summary>Release keyboard can only be used while there is a remote desktop to take the keyboard from.</summary>
    public static void Session() => HomeChecks.WithWindow((window, open) =>
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        var tab = open("Alpha");
        var view = tab.View!;
        var release = view.AppControlsButton;
        long number = 0;
        void Set(RdpSessionState state)
        {
            view.Apply(new RdpSessionSnapshot(++number, state, RdpEndReason.None, "Synthetic", null, tab.Identity));
            HomeChecks.Idle(window);
        }
        foreach (var state in new[] { RdpSessionState.Connecting, RdpSessionState.Failed, RdpSessionState.Disconnected })
        {
            Set(state);
            Expect(!release.IsEnabled, $"{state}: there is no keyboard to release");
            Expect(ToolTipService.GetShowOnDisabled(release) && release.ToolTip is string why && why.Contains("once the session is connected", StringComparison.Ordinal), $"{state}: Release keyboard says when it can be used ({release.ToolTip})");
        }
        foreach (var state in new[] { RdpSessionState.Connected, RdpSessionState.AutoReconnecting })
        {
            Set(state);
            Expect(release.IsEnabled && release.ToolTip is string how && how.StartsWith("Release keyboard: move", StringComparison.Ordinal), $"{state}: Release keyboard can be used ({release.ToolTip})");
        }
        window.Activate();
        if (release.Focus())
        {
            Set(RdpSessionState.Failed);
            Expect(ReferenceEquals(System.Windows.Input.FocusManager.GetFocusedElement(window), tab.Container), $"the keyboard goes from Release keyboard to the session's tab when the session ends, not to {System.Windows.Input.FocusManager.GetFocusedElement(window)}");
        }
        else Console.WriteLine("  (not checked: the keyboard leaving Release keyboard, because the window didn't get it)");
        Report(failed);
    });

    /// <summary>
    /// Two windows, as with a session in a window of its own. A remote desktop's own window has the keyboard, which WPF reports
    /// as no focused element at all; what happens to the other window's session may not take the keyboard from it.
    /// </summary>
    public static void Windows() => HomeChecks.WithWindow((window, open) =>
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        var tab = open("Alpha");
        var view = tab.View!;
        long number = 0;
        void Set(RdpSessionState state)
        {
            view.Apply(new RdpSessionSnapshot(++number, state, RdpEndReason.None, "Synthetic", null, tab.Identity));
            HomeChecks.Idle(window);
        }
        var desktop = new NativeInput();
        var other = new Window { Content = desktop, Width = 400, Height = 300, ShowInTaskbar = false, Left = window.Left + 40, Top = window.Top + 40 };
        try
        {
            other.Show();
            bool Typing()
            {
                other.Activate();
                desktop.TakeKeyboard();
                HomeChecks.Idle(window);
                return other.IsActive && desktop.HasKeyboard && System.Windows.Input.Keyboard.FocusedElement is null;
            }
            using var session = new EmbeddedRdpControl(tab.Identity);
            var host = new System.Windows.Forms.Integration.WindowsFormsHost { Child = session };
            view.AttachSession(session, host);
            foreach (var (name, holder) in new (string, UIElement)[] { ("Release keyboard", view.AppControlsButton), ("the remote desktop", host) })
            {
                Set(RdpSessionState.Connected);
                window.Activate();
                holder.Focus();
                HomeChecks.Idle(window);
                if (!holder.IsKeyboardFocusWithin || !Typing())
                {
                    Console.WriteLine($"  (not checked: a session that ends elsewhere with the keyboard on {name}, because the windows didn't get it; {holder.IsKeyboardFocusWithin}, {other.IsActive}, {desktop.HasKeyboard}, {System.Windows.Input.Keyboard.FocusedElement})");
                    continue;
                }
                Set(RdpSessionState.Failed);
                Expect(other.IsActive && desktop.HasKeyboard, $"a session that ends in a window that isn't in use leaves the keyboard where it is ({name} had it last; the other window is {(other.IsActive ? "" : "not ")}active, its desktop has {(desktop.HasKeyboard ? "" : "not ")}the keyboard)");
                window.Activate();
                HomeChecks.Idle(window);
                Expect(ReferenceEquals(System.Windows.Input.Keyboard.FocusedElement, tab.Container), $"used again, the first window has the keyboard on the session's tab, not on {System.Windows.Input.Keyboard.FocusedElement?.ToString() ?? "nothing"} ({name} had it last)");
            }

            // The other way round: a window with a live session is left and used again. The button that connected it is hidden
            // since then, but the window can still remember it; the remote desktop had the keyboard and gets it back.
            void LeaveAndReturn(Window used, SessionView shown, EmbeddedRdpControl control, Action<RdpSessionState> set, string where, bool minimise)
            {
                if (minimise) where += ", minimised in between,";
                set(RdpSessionState.Disconnected);
                used.Activate();
                shown.PanelPrimaryButton.Focus();
                var pressed = shown.PanelPrimaryButton.IsKeyboardFocused;
                set(RdpSessionState.Connected);
                // The remote desktop's own window is inside the control and isn't one of WinForms' controls.
                var inside = NativeInput.Create(control.Handle);
                NativeInput.Give(inside);
                HomeChecks.Idle(used);
                var given = NativeInput.Has(inside);
                if (minimise) used.WindowState = WindowState.Minimized;
                if (!pressed || !given || !Typing())
                {
                    Console.WriteLine($"  (not checked: a live session {where} whose window is used again, because the windows didn't get the keyboard; {pressed}, {given})");
                    used.WindowState = WindowState.Normal;
                    return;
                }
                if (minimise) used.WindowState = WindowState.Normal;
                used.Activate();
                HomeChecks.Idle(used);
                // WPF names the host; which of the control's windows gets it is the remote desktop's own business.
                Expect(NativeInput.IsIn(control.Handle) || System.Windows.Input.Keyboard.FocusedElement is System.Windows.Forms.Integration.WindowsFormsHost, $"a remote desktop {where} that had the keyboard has it again when its window is used again, not {System.Windows.Input.Keyboard.FocusedElement?.ToString() ?? "nothing"}");
            }
            foreach (var minimise in new[] { false, true }) LeaveAndReturn(window, view, session, Set, "in a tab", minimise);

            // From the jump list: another session is chosen and the window comes forward at once, before it is laid out again.
            var sessions = (TabControl)window.FindName("WorkspaceTabs");
            var second = open("Charlie");
            sessions.SelectedItem = tab.Container;
            HomeChecks.Idle(window);
            NativeInput.Give(NativeInput.Create(session.Handle));
            HomeChecks.Idle(window);
            if (NativeInput.IsIn(session.Handle) && Typing())
            {
                sessions.SelectedItem = second.Container;
                window.Activate();
                HomeChecks.Idle(window);
                Expect(second.Container.IsSelected && second.Container.IsKeyboardFocusWithin && !NativeInput.IsIn(session.Handle),
                    $"a session opened from elsewhere has the keyboard, not the one before it ({System.Windows.Input.Keyboard.FocusedElement?.ToString() ?? "nothing"}, in the first one's desktop {NativeInput.IsIn(session.Handle)})");
            }
            else Console.WriteLine("  (not checked: a session opened from elsewhere while another had the keyboard, because the windows didn't get it)");
            sessions.SelectedItem = tab.Container;
            HomeChecks.Idle(window);

            // The window remembers the row that opened the session. It can have the keyboard, so nothing seems wrong with it,
            // but the remote desktop that had the keyboard since then is gone, or another one is shown.
            var list = (ListBox)window.FindName("ConnectionsList");
            foreach (var ends in new[] { true, false })
            {
                Set(RdpSessionState.Connected);
                window.Activate();
                list.SelectedIndex = 0;
                list.UpdateLayout();
                var row = list.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem;
                var chosen = row?.Focus() == true && row.IsKeyboardFocused;
                NativeInput.Give(NativeInput.Create(session.Handle));
                HomeChecks.Idle(window);
                if (!chosen || !NativeInput.IsIn(session.Handle) || !Typing())
                {
                    Console.WriteLine($"  (not checked: a session opened from a row, because the windows didn't get the keyboard; {chosen}, {NativeInput.IsIn(session.Handle)})");
                    continue;
                }
                if (ends) Set(RdpSessionState.Failed); else sessions.SelectedItem = second.Container;
                HomeChecks.Idle(window);
                window.Activate();
                HomeChecks.Idle(window);
                Expect(System.Windows.Input.Keyboard.FocusedElement is UIElement { IsVisible: true } and not System.Windows.Forms.Integration.WindowsFormsHost && !NativeInput.IsIn(session.Handle),
                    $"a session opened from a row that {(ends ? "ended" : "isn't in front any more")} leaves the keyboard on something that is shown, not on {System.Windows.Input.Keyboard.FocusedElement?.ToString() ?? "nothing"} (in the hidden desktop {NativeInput.IsIn(session.Handle)})");
            }
            Set(RdpSessionState.Connected);
            ((TabControl)window.FindName("WorkspaceTabs")).SelectedItem = tab.Container;
            HomeChecks.Idle(window);

            // The same in a window of its own, where there is no tab to go to.
            var moved = new SessionView();
            var separate = new SessionWindow(moved, "Bravo", null) { Width = 700, Height = 400, ShowInTaskbar = false };
            try
            {
                moved.Apply(new RdpSessionSnapshot(1, RdpSessionState.Connected, RdpEndReason.None, "Synthetic", null, tab.Identity));
                separate.Show();
                separate.Activate();
                HomeChecks.Idle(separate);
                moved.AppControlsButton.Focus();
                if (moved.AppControlsButton.IsKeyboardFocused && Typing())
                {
                    moved.Apply(new RdpSessionSnapshot(2, RdpSessionState.Failed, RdpEndReason.ConnectFailed, "Synthetic", null, tab.Identity));
                    HomeChecks.Idle(separate);
                    Expect(other.IsActive && desktop.HasKeyboard, "a session that ends in a window of its own leaves the keyboard where it is");
                    separate.Activate();
                    HomeChecks.Idle(separate);
                    Expect(moved.MoreButton.IsKeyboardFocused, $"used again, that window has the keyboard on its button for more commands, not on {System.Windows.Input.Keyboard.FocusedElement?.ToString() ?? "nothing"}");
                }
                else Console.WriteLine("  (not checked: a session that ends in a window of its own, because the windows didn't get the keyboard)");
                using var own = new EmbeddedRdpControl(tab.Identity);
                moved.AttachSession(own, new System.Windows.Forms.Integration.WindowsFormsHost { Child = own });
                var next = 2;
                foreach (var minimise in new[] { false, true })
                {
                    LeaveAndReturn(separate, moved, own, state =>
                    {
                        moved.Apply(new RdpSessionSnapshot(++next, state, RdpEndReason.None, "Synthetic", null, tab.Identity));
                        HomeChecks.Idle(separate);
                    }, "in a window of its own", minimise);
                }
            }
            finally { separate.Release(); }

            var tabs = sessions;
            tabs.SelectedIndex = 0;
            window.Activate();
            ((TabItem)tabs.Items[0]).Focus();
            HomeChecks.Idle(window);
            if (((TabItem)tabs.Items[0]).IsKeyboardFocused && Typing())
            {
                tabs.SelectedItem = tab.Container;
                HomeChecks.Idle(window);
                window.Activate();
                HomeChecks.Idle(window);
                Expect(ReferenceEquals(tabs.SelectedItem, tab.Container), $"a tab that was opened while another window was in use is still the selected one when its own window is used again, not {((TabItem)tabs.SelectedItem).Header}");
            }
            else Console.WriteLine("  (not checked: a tab opened from elsewhere, because the windows didn't get the keyboard)");
        }
        finally { other.Close(); }
        Report(failed);
    });

    /// <summary>A window that isn't WPF's own and takes the keyboard, as the remote desktop's does.</summary>
    private sealed class NativeInput : System.Windows.Interop.HwndHost
    {
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr CreateWindowExW(int extended, string type, string text, int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr data);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr window);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetFocus();
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr window);

        public bool HasKeyboard => Has(Handle);

        public void TakeKeyboard() => Give(Handle);

        public static bool Has(IntPtr window) => GetFocus() == window;

        public static bool IsIn(IntPtr window) => GetFocus() is var focused && focused != IntPtr.Zero && (focused == window || IsChild(window, focused));

        public static void Give(IntPtr window) => SetFocus(window);

        protected override System.Runtime.InteropServices.HandleRef BuildWindowCore(System.Runtime.InteropServices.HandleRef parent) =>
            new(this, Create(parent.Handle));

        public static IntPtr Create(IntPtr parent) => CreateWindowExW(0, "EDIT", "", 0x50000000, 0, 0, 100, 100, parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

        protected override void DestroyWindowCore(System.Runtime.InteropServices.HandleRef window) => DestroyWindow(window.Handle);
    }

    /// <summary>What can't be used is faint as a whole, and an export's last card keeps its distance from the buttons.</summary>
    public static void Controls()
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        foreach (var palette in new[] { "Light", "Dark", "HighContrast" })
        {
            LayoutAuditChecks.With(palette, 1, () =>
            {
                Color Role(string name) => ((SolidColorBrush)Application.Current.Resources[name]).Color;
                var text = new TextBox { Width = 200 };
                var list = new ComboBox { Width = 200, IsEditable = true };
                var tags = new ComboBox { Width = 200, IsEditable = true, Style = (Style)Application.Current.FindResource("TagInput") };
                var button = new Button { Content = "Rename" };
                var fields = new System.Windows.Controls.Control[] { text, list, tags };
                foreach (var field in fields) UiAssist.SetPlaceholder(field, "Optional");
                var host = new Window { Content = new StackPanel { Children = { text, list, tags, button } }, SizeToContent = SizeToContent.WidthAndHeight, ShowActivated = false, ShowInTaskbar = false };
                try
                {
                    host.Show();
                    foreach (var enabled in new[] { false, true })
                    {
                        foreach (var control in fields.Append(button)) control.IsEnabled = enabled;
                        LayoutAuditWindows.Idle(host);
                        foreach (var field in fields)
                        {
                            var hint = HomeChecks.Descendants<TextBlock>(field).Single(block => block.IsVisible && block.Text == "Optional");
                            Expect(((SolidColorBrush)hint.Foreground).Color == Role(enabled ? "TertiaryText" : "DisabledText"), $"{palette}: the hint of the {field.GetType().Name} {Array.IndexOf(fields, field) + 1} is {(enabled ? "plain while it can" : "faint while it can't")} be used");
                        }
                        var edge = HomeChecks.Descendants<Border>(button).First(border => border.BorderThickness.Left > 0);
                        Expect(((SolidColorBrush)edge.BorderBrush).Color == Role(enabled ? "BorderBrushColor" : "DisabledStrokeBrush"), $"{palette}: a button's edge is {(enabled ? "plain while it can" : "faint while it can't")} be used");
                    }
                }
                finally { host.Close(); }

                var plain = new ConnectionProfile { Name = "SQL 01", Host = "sql01.example.test" };
                var export = new ExportDialog([plain], [plain]);
                LayoutAuditWindows.AllowAnySize(export);
                try
                {
                    export.Show();
                    LayoutAuditWindows.Idle(export);
                    var card = HomeChecks.Descendants<Border>(export).Last(border => ReferenceEquals(border.Style, Application.Current.TryFindResource("Card")));
                    var footer = HomeChecks.Descendants<Border>(export).Single(border => ReferenceEquals(border.Style, Application.Current.TryFindResource("DialogFooter")));
                    var gap = footer.TranslatePoint(new System.Windows.Point(), export).Y - card.TranslatePoint(new System.Windows.Point(0, card.ActualHeight), export).Y;
                    Expect(gap is >= 15.5 and <= 24.5, $"{palette}: Export's last card is {gap:0.#} above the footer");
                }
                finally { export.Close(); }
            });
        }
        Report(failed);
    }

    private static void Report(List<string> failed)
    {
        if (failed.Count > 0) throw new InvalidOperationException("Sixth review check failed: " + string.Join(". ", failed) + ".");
    }
}
