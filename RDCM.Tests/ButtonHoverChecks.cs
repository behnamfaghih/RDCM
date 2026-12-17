using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Point = System.Windows.Point;

/// <summary>
/// A themed button must stay hovered while the pointer rests on an empty part of it. When the shared button template
/// couldn't resolve its hover brush (as in this test host), the chrome lost its background, stopped being
/// hit-testable and flipped between hover states on every frame. That starved the dispatcher and stalled the S14
/// audit whenever the pointer happened to rest where a dialog button opened.
/// </summary>
internal static class ButtonHoverChecks
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    public static void PointerRestsOnButtons()
    {
        if (!GetCursorPos(out var original))
        {
            Console.WriteLine("NOTE button hover: no pointer on this desktop, so the hover check didn't run.");
            return;
        }
        var problems = new List<string>();
        var delivered = 0;
        try
        {
            foreach (var key in new object[] { typeof(Button), "AccentButton", "DialogButton", "DialogAccentButton", "SubtleButton" })
            {
                var button = new Button
                {
                    Content = "Synthetic", MinWidth = 160, MinHeight = 40, Style = (Style)Application.Current.FindResource(key)
                };
                var window = new Window
                {
                    Title = "Synthetic hover", Content = button, SizeToContent = SizeToContent.WidthAndHeight,
                    ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = SystemParameters.WorkArea.Left + 40, Top = SystemParameters.WorkArea.Top + 40
                };
                window.Show();
                try
                {
                    Pump(window.Dispatcher, 200);
                    // An empty corner of the chrome, inside its 1 DIP border and away from the caption.
                    var corner = button.PointToScreen(new Point(4, 4));
                    SetCursorPos((int)Math.Round(corner.X), (int)Math.Round(corner.Y));
                    Pump(window.Dispatcher, 250);
                    var layouts = 0;
                    var leaves = 0;
                    EventHandler counted = (_, _) => layouts++;
                    System.Windows.Input.MouseEventHandler left = (_, _) => leaves++;
                    window.LayoutUpdated += counted;
                    button.MouseLeave += left;
                    Pump(window.Dispatcher, 400);
                    window.LayoutUpdated -= counted;
                    button.MouseLeave -= left;
                    var chrome = button.Template.FindName("Chrome", button) as Border;
                    if (button.IsMouseOver || leaves > 0) delivered++;
                    if (leaves > 0 || layouts > 40 || (button.IsMouseOver && chrome?.Background is null))
                    {
                        problems.Add($"{key}: left {leaves} times and laid out {layouts} times in 400 ms with the pointer resting on it; " +
                            $"hovered {button.IsMouseOver}, chrome background {chrome?.Background?.ToString() ?? "none"}");
                    }
                }
                finally
                {
                    window.Close();
                }
            }
        }
        finally
        {
            SetCursorPos(original.X, original.Y);
        }
        if (problems.Count > 0) throw new InvalidOperationException("A hovered button lost the pointer: " + string.Join("; ", problems));
        if (delivered == 0) Console.WriteLine("NOTE button hover: the pointer never reached the synthetic buttons on this desktop, so nothing was checked.");
    }

    private static void Pump(Dispatcher dispatcher, int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Send, dispatcher) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
