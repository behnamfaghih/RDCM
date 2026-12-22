using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;
using Size = System.Drawing.Size;

namespace RDCM;

/// <summary>
/// Where RDPlex's windows go. Every dialog, message and session window opens wholly inside the work area of one monitor:
/// its owner's, or the one with the mouse pointer when it has no owner. It is put back inside after its content, its
/// monitor, that monitor's scale or the work area changes. A window the user drags stays where they drop it.
/// </summary>
/// <remarks>
/// WPF's CenterOwner isn't enough. It centres a window at the size it was given and only then applies MaxHeight, so a
/// dialog taller than the screen kept a top edge above it: the title bar was off the screen or on the monitor above.
/// </remarks>
internal static class WindowPlacer
{
    private const int WmShowWindow = 0x0018;
    private const int WmSettingChange = 0x001A;
    private const int WmDisplayChange = 0x007E;
    private const int WmEnterSizeMove = 0x0231;
    private const int WmExitSizeMove = 0x0232;
    private const int SpiSetWorkArea = 0x002F;
    private const int GwlStyle = -16;
    private const int WsMinimizeBox = 0x00020000;
    private const int WsMaximizeBox = 0x00010000;

    /// <summary>
    /// The position that centres a window of <paramref name="size"/> over <paramref name="over"/> without any part of it
    /// leaving <paramref name="workArea"/>. A window larger than the work area starts at its top left corner, so its title
    /// bar can always be reached. All values are physical pixels.
    /// </summary>
    internal static Point CentreInside(Rectangle over, Rectangle workArea, Size size) => Inside(
        new Point(over.Left + (over.Width - size.Width) / 2, over.Top + (over.Height - size.Height) / 2), workArea, size);

    /// <summary>The nearest position that keeps the window inside the work area.</summary>
    internal static Point Inside(Point position, Rectangle workArea, Size size) => new(
        Math.Clamp(position.X, workArea.Left, Math.Max(workArea.Left, workArea.Right - size.Width)),
        Math.Clamp(position.Y, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - size.Height)));

    /// <summary>
    /// Places a dialog or message. Call it from the window's constructor; the owner is read when the window opens.
    /// Dialogs have no minimise or maximise button: they belong to the window behind them.
    /// </summary>
    public static void TrackDialog(Window window) => new Tracker(window, null, dialog: true);

    /// <summary>
    /// Places a window that isn't a dialog. <paramref name="position"/> gives its first position from its size, in physical
    /// pixels, and again after each change with <paramref name="keepPosition"/>. Without one the window sets its own first
    /// position (the main window restores its saved one).
    /// </summary>
    public static void Track(Window window, Func<Size, Point>? position = null, bool keepPosition = false) =>
        new Tracker(window, position, dialog: false, keepPosition);

    private sealed class Tracker
    {
        private readonly Window _window;
        private readonly Func<Size, Point>? _position;
        private readonly bool _dialog;
        private readonly bool _keepPosition;
        private readonly (double MinWidth, double MinHeight) _minimum;
        private IntPtr _handle;
        private bool _shown;
        private bool _userMoves;
        private bool _scaleChanged;
        private bool _fitOnReturn;

        public Tracker(Window window, Func<Size, Point>? position, bool dialog, bool keepPosition = false)
        {
            if (dialog) FitText(window);
            (_window, _position, _dialog, _keepPosition, _minimum) = (window, position, dialog, keepPosition, (window.MinWidth, window.MinHeight));
            if (dialog || position is not null) window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.SourceInitialized += (_, _) => Attach();
            // The content can grow after the window opens: details unfold, a message appears. Windows that aren't dialogs
            // are only resized by the user or by snapping, and stay where that puts them. The window itself is resized after
            // this event, so its new position waits for that.
            window.SizeChanged += (_, _) =>
            {
                if (_shown && !_userMoves && (_dialog || _keepPosition)) Later();
            };
            // A maximised or minimised window is left alone. When a monitor changed meanwhile, its normal size may no longer
            // fit when it comes back; otherwise it comes back exactly where the user had it.
            window.StateChanged += (_, _) =>
            {
                if (_fitOnReturn && !_userMoves && window.WindowState == WindowState.Normal) Later();
            };
            window.DpiChanged += (_, _) =>
            {
                _scaleChanged = true;
                if (!_userMoves) Later();
            };
        }

        /// <summary>A dialog grows with Windows' text size, so the text in it keeps its room. The work area still limits it.</summary>
        private static void FitText(Window window)
        {
            var factor = TextScale.WindowFactor;
            if (factor <= 1) return;
            window.Width *= factor;
            window.Height *= factor;
            window.MinWidth *= factor;
            window.MinHeight *= factor;
        }

        private bool PlacesItself => _dialog || _position is not null;

        private void Attach()
        {
            _handle = new WindowInteropHelper(_window).Handle;
            if (_dialog) SetWindowLong(_handle, GwlStyle, GetWindowLong(_handle, GwlStyle) & ~(WsMinimizeBox | WsMaximizeBox));
            HwndSource.FromHwnd(_handle)?.AddHook(Hook);
            if (!PlacesItself) return;
            // Onto its monitor first, so Windows gives it that monitor's scale before it is measured.
            var area = Home().Monitor.WorkArea;
            var first = _position?.Invoke(Bounds().Size) ?? area.Location;
            MonitorLayout.Move(_handle, Inside(first, MonitorFor(new Rectangle(first, new Size(1, 1)))?.WorkArea ?? area, new Size(1, 1)));
            Limit();
        }

        private IntPtr Hook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            switch (message)
            {
                case WmShowWindow when wParam != IntPtr.Zero && !_shown:
                    // The window has its size now and isn't on screen yet, so it never jumps.
                    if (PlacesItself) PlaceFirst();
                    _shown = true;
                    break;
                case WmEnterSizeMove:
                    _userMoves = true;
                    break;
                case WmExitSizeMove:
                    _userMoves = false;
                    // Dragged to a monitor with another scale: it has a new size there, and has to fit.
                    if (_scaleChanged || _fitOnReturn) Later();
                    break;
                case WmDisplayChange:
                case WmSettingChange when wParam == SpiSetWorkArea:
                    Later();
                    break;
            }
            return IntPtr.Zero;
        }

        /// <summary>After Windows has finished moving windows for the change that was announced.</summary>
        private void Later() => _window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _scaleChanged = false;
            _fitOnReturn = _window.WindowState != WindowState.Normal;
            Limit();
            if (_keepPosition) PlaceFirst();
            else PutInside();
        });

        private void PlaceFirst()
        {
            var size = Bounds().Size;
            if (_position is not null)
            {
                var wanted = _position(size);
                if (MonitorFor(new Rectangle(wanted, size)) is { } monitor) MonitorLayout.Move(_handle, Inside(wanted, monitor.WorkArea, size));
                return;
            }
            var (over, home) = Home();
            MonitorLayout.Move(_handle, CentreInside(over, home.WorkArea, size));
        }

        private void PutInside()
        {
            if (_window.WindowState != WindowState.Normal || !_window.IsVisible) return;
            var bounds = Bounds();
            var seen = _dialog ? bounds : MonitorLayout.GetVisibleBounds(_handle);
            if (MonitorLayout.MonitorNearest(seen) is not { } monitor) return;
            var inside = Inside(seen.Location, monitor.WorkArea, seen.Size);
            if (inside != seen.Location) MonitorLayout.Move(_handle, new Point(bounds.X + inside.X - seen.X, bounds.Y + inside.Y - seen.Y));
        }

        /// <summary>No larger than the work area; the content scrolls and the buttons stay in view.</summary>
        private void Limit()
        {
            if (_handle == IntPtr.Zero || MonitorFor(Bounds()) is not { } monitor) return;
            var scale = VisualTreeHelper.GetDpi(_window);
            var (width, height) = (monitor.WorkArea.Width / scale.DpiScaleX, monitor.WorkArea.Height / scale.DpiScaleY);
            _window.MinWidth = Math.Min(_minimum.MinWidth, width);
            _window.MinHeight = Math.Min(_minimum.MinHeight, height);
            if (_dialog)
            {
                DialogSpacing.Fit(_window, height);
                _window.MaxWidth = width;
                _window.MaxHeight = height;
            }
            else if (!_keepPosition && _window.WindowState == WindowState.Normal)
            {
                // Its bounds include Windows' invisible resize border, which may hang over the edge, as when it is snapped.
                var border = _shown ? InvisibleBorder() : default;
                width += border.Width / scale.DpiScaleX;
                height += border.Height / scale.DpiScaleY;
                if ((_shown ? _window.ActualWidth : _window.Width) > width) _window.Width = width;
                if ((_shown ? _window.ActualHeight : _window.Height) > height) _window.Height = height;
            }
        }

        /// <summary>
        /// A window kept at its place over the owner belongs to the owner's monitor. Choosing by its own bounds would let its
        /// size, which changes with each monitor's scale, move it back and forth between two monitors.
        /// </summary>
        private MonitorDescription? MonitorFor(Rectangle bounds) => _keepPosition ? Home().Monitor : MonitorLayout.MonitorNearest(bounds);

        private Size InvisibleBorder()
        {
            var (bounds, visible) = (Bounds(), MonitorLayout.GetVisibleBounds(_handle));
            return new Size(Math.Max(0, bounds.Width - visible.Width), Math.Max(0, bounds.Height - visible.Height));
        }

        /// <summary>What the window is centred over, and on which monitor: its owner, or the monitor with the mouse pointer.</summary>
        private (Rectangle Over, MonitorDescription Monitor) Home()
        {
            var owner = new WindowInteropHelper(_window).Owner;
            if (owner != IntPtr.Zero && IsWindowVisible(owner) && !IsIconic(owner))
            {
                var over = MonitorLayout.GetBounds(owner);
                if (MonitorLayout.MonitorNearest(over) is { } monitor) return (over, monitor);
            }
            var fallback = MonitorLayout.GetMonitorAtCursor() ?? MonitorLayout.GetMonitors()[0];
            return (fallback.WorkArea, fallback);
        }

        private Rectangle Bounds() => MonitorLayout.GetBounds(_handle);
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);
}
