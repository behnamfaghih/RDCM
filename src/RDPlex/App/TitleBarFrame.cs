using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;

namespace RDCM;

/// <summary>
/// Lets a window's content start in its title bar, for the session tabs. Windows keeps everything it does there: the
/// window is an ordinary one, its left, right and bottom borders are Windows' own, and Windows draws and handles the
/// minimise, maximise and close buttons (with the snap menu), dragging, double-click, the system menu and each monitor's
/// scale. Only the top of the content moves up, and empty space there counts as title bar.
/// Used on Windows 11, whose title bar takes RDPlex's colour. On Windows 10, and in High Contrast, whose title bar has
/// colours of its own, the standard title bar stays and the tabs sit directly below it.
/// </summary>
internal sealed class TitleBarFrame
{
    private const int WmNcCalcSize = 0x0083;
    private const int WmNcHitTest = 0x0084;
    private const int HtClient = 1;
    private const int HtCaption = 2;
    private const int HtSysMenu = 3;
    private const int HtTop = 12;
    private const int SmCySizeFrame = 33;
    private const int SmCxPaddedBorder = 92;
    private const int DwmwaCaptionButtonBounds = 5;
    private const uint SwpFrameChanged = 0x0020 | 0x0001 | 0x0002 | 0x0004 | 0x0010; // and no size, move, z-order or activation
    private const int Windows11Build = 22000;
    private const int AbmGetState = 4, AbmGetAutoHideBarEx = 11, AbsAutoHide = 1;
    private const int EdgeLeft = 0, EdgeTop = 1, EdgeRight = 2, EdgeBottom = 3;
    private const int RevealSize = 2;

    private readonly Window _window;
    private readonly Func<double> _height;
    private IntPtr _handle;

    /// <param name="height">The height of the content that is title bar, in DIPs.</param>
    public TitleBarFrame(Window window, Func<double> height)
    {
        (_window, _height) = (window, height);
        window.SourceInitialized += (_, _) => Attach();
        window.DpiChanged += (_, _) => Update();
        window.StateChanged += (_, _) => Changed?.Invoke();
    }

    /// <summary>The content is in the title bar now.</summary>
    public bool IsActive { get; private set; }

    /// <summary>Whether the title bar is used, or the room its buttons need, may have changed.</summary>
    public event Action? Changed;

    /// <summary>For checks and captures: the standard title bar, as on Windows 10.</summary>
    internal static bool Disabled { get; set; }

    private static bool IsWanted => !Disabled && Environment.OSVersion.Version.Build >= Windows11Build && !SystemParameters.HighContrast;

    /// <summary>The width that Windows' minimise, maximise and close buttons take at the right, in DIPs; 0 when it has a title bar of its own.</summary>
    public double ButtonsWidth => IsActive ? Buttons() is { } bounds ? bounds.Right - bounds.Left : 3 * SystemParameters.WindowCaptionButtonWidth : 0;

    /// <summary>Their height, in DIPs; 0 when Windows has a title bar of its own.</summary>
    public double ButtonsHeight => IsActive ? Buttons() is { } bounds ? bounds.Bottom - bounds.Top : SystemParameters.WindowCaptionButtonHeight : 0;

    private System.Windows.Rect? Buttons()
    {
        if (DwmGetWindowAttribute(_handle, DwmwaCaptionButtonBounds, out Rect bounds, Marshal.SizeOf<Rect>()) != 0 || bounds.Right <= bounds.Left) return null;
        var dpi = VisualTreeHelper.GetDpi(_window);
        return new(bounds.Left / dpi.DpiScaleX, bounds.Top / dpi.DpiScaleY, (bounds.Right - bounds.Left) / dpi.DpiScaleX, (bounds.Bottom - bounds.Top) / dpi.DpiScaleY);
    }

    /// <summary>Follows a change to or from High Contrast, another scale or another text size.</summary>
    public void Update()
    {
        if (_handle == IntPtr.Zero) return;
        IsActive = IsWanted;
        if (HwndSource.FromHwnd(_handle)?.CompositionTarget is { } target)
            target.BackgroundColor = IsActive ? Colors.Transparent : System.Windows.SystemColors.WindowColor;
        var margins = new Margins { Top = IsActive ? (int)Math.Ceiling(_height() * VisualTreeHelper.GetDpi(_window).DpiScaleY) : 0 };
        DwmExtendFrameIntoClientArea(_handle, ref margins);
        SetWindowPos(_handle, IntPtr.Zero, 0, 0, 0, 0, SwpFrameChanged);
        Changed?.Invoke();
    }

    private void Attach()
    {
        _handle = new WindowInteropHelper(_window).Handle;
        HwndSource.FromHwnd(_handle)?.AddHook(Hook);
        Update();
    }

    private IntPtr Hook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (!IsActive) return IntPtr.Zero;
        switch (message)
        {
            case WmNcCalcSize when wParam != IntPtr.Zero:
            {
                // Windows' own answer, with the content's top edge back at the window's. A maximised window hangs over its
                // monitor by its border, so there the content starts below that.
                var top = Marshal.PtrToStructure<Rect>(lParam).Top;
                DefWindowProc(hwnd, message, wParam, lParam);
                var client = Marshal.PtrToStructure<Rect>(lParam);
                client.Top = top + (IsZoomed(hwnd) ? BorderHeight() : 0);
                if (IsZoomed(hwnd))
                {
                    foreach (var edge in AutoHideEdges(hwnd))
                    {
                        if (edge == EdgeLeft) client.Left += RevealSize;
                        else if (edge == EdgeTop) client.Top += RevealSize;
                        else if (edge == EdgeRight) client.Right -= RevealSize;
                        else client.Bottom -= RevealSize;
                    }
                }
                Marshal.StructureToPtr(client, lParam, false);
                handled = true;
                return IntPtr.Zero;
            }
            case WmNcHitTest:
            {
                handled = true;
                // Windows' buttons first: this answer is what opens the snap menu.
                if (DwmDefWindowProc(hwnd, message, wParam, lParam, out var button)) return button;
                var standard = DefWindowProc(hwnd, message, wParam, lParam);
                return standard == HtClient ? HitTest(lParam) : standard;
            }
            default:
                return IntPtr.Zero;
        }
    }

    private IntPtr HitTest(IntPtr lParam)
    {
        // The pointer can cross the window while it closes, when its content is already gone.
        if (PresentationSource.FromVisual(_window) is null) return HtClient;
        var (x, y) = ((short)(lParam.ToInt64() & 0xFFFF), (short)((lParam.ToInt64() >> 16) & 0xFFFF));
        var point = _window.PointFromScreen(new System.Windows.Point(x, y));
        if (point.Y >= _height()) return HtClient;
        var scale = VisualTreeHelper.GetDpi(_window).DpiScaleY;
        if (!IsZoomed(_handle) && point.Y * scale < BorderHeight() / 2d) return HtTop;
        var element = _window.InputHitTest(point) as DependencyObject;
        // The window's icon: click for the system menu, double-click to close.
        return element is System.Windows.Controls.Image ? HtSysMenu : IsInteractive(element) ? HtClient : HtCaption;
    }

    /// <summary>
    /// The edges of the window's monitor where a taskbar hides itself. A window whose content covers its whole monitor counts
    /// as full screen, and then the pointer can't bring that taskbar back, so a maximised window leaves it a thin line.
    /// </summary>
    internal static Func<IntPtr, int[]> AutoHideEdges { get; set; } = ReadAutoHideEdges;

    private static int[] ReadAutoHideEdges(IntPtr hwnd)
    {
        var data = new AppBarData { Size = Marshal.SizeOf<AppBarData>() };
        if ((SHAppBarMessage(AbmGetState, ref data).ToInt64() & AbsAutoHide) == 0) return [];
        var monitor = MonitorLayout.MonitorBounds(hwnd);
        data.Bounds = new Rect { Left = monitor.Left, Top = monitor.Top, Right = monitor.Right, Bottom = monitor.Bottom };
        var edges = new List<int>();
        for (var edge = EdgeLeft; edge <= EdgeBottom; edge++)
        {
            data.Edge = edge;
            if (SHAppBarMessage(AbmGetAutoHideBarEx, ref data) != IntPtr.Zero) edges.Add(edge);
        }
        return [.. edges];
    }

    private bool IsInteractive(DependencyObject? element)
    {
        for (; element is not null && !ReferenceEquals(element, _window); element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            if (element is System.Windows.Controls.Primitives.ButtonBase or TabItem or System.Windows.Controls.Primitives.ScrollBar) return true;
        }
        return false;
    }

    private int BorderHeight()
    {
        var dpi = GetDpiForWindow(_handle);
        return GetSystemMetricsForDpi(SmCySizeFrame, dpi) + GetSystemMetricsForDpi(SmCxPaddedBorder, dpi);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public int Size;
        public IntPtr Window;
        public uint Message;
        public int Edge;
        public Rect Bounds;
        public IntPtr Param;
    }

    [DllImport("shell32.dll")]
    private static extern IntPtr SHAppBarMessage(int message, ref AppBarData data);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    [DllImport("dwmapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DwmDefWindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, out IntPtr result);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Rect value, int size);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);
}
