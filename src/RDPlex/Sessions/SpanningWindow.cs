using System.Windows.Forms;

namespace RDCM;

/// <summary>
/// B3 (TD-05): full screen on all monitors. The Remote Desktop control's own full screen covers one monitor even when the
/// session has several (seen live), so a connection set to all monitors runs container-handled full screen, as Windows'
/// own client does: RDCM moves the live control into this borderless window across the virtual screen, where the control
/// draws each remote monitor at its local monitor's position, and back into its tab when full screen ends. Owned by
/// RDCM's main window, so it stays above it, minimizes with it and leaves the taskbar and Alt+Tab to it.
/// </summary>
internal sealed class SpanningWindow : Form
{
    private const int WmDpiChanged = 0x02E0;

    private readonly Action _leave;

    /// <param name="leave">Asked for instead of closing (Alt+F4, for example): RDCM takes the session out of full screen.</param>
    public SpanningWindow(string title, System.Drawing.Color background, Action leave)
    {
        _leave = leave;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        Text = title;
        BackColor = background;
        Bounds = SystemInformation.VirtualScreen;
    }

    /// <summary>Moves <paramref name="control"/> in and shows this window over every monitor, with keyboard focus in it.</summary>
    public void Present(Control control, IntPtr owner)
    {
        control.Dock = DockStyle.Fill;
        Controls.Add(control);
        if (!Visible)
        {
            Show(owner == IntPtr.Zero ? null : new OwnerWindow(owner));
        }
        // Again once shown: the virtual screen, whatever a monitor's scale did to the window while it was created.
        Bounds = SystemInformation.VirtualScreen;
        Activate();
        control.Focus();
    }

    /// <summary>
    /// Moves <paramref name="current"/> back into <paramref name="home"/> when it is still here, or was taken out when this
    /// window closed with Windows or from outside, then closes this window. Anything else in it (a released control
    /// generation) leaves without being disposed by the window; its owner does that.
    /// </summary>
    public void ReturnTo(Control home, Control? current)
    {
        if (current is { IsDisposed: false } && (current.Parent is null || ReferenceEquals(current.Parent, this)) && !home.IsDisposed)
        {
            home.Controls.Add(current);
        }
        if (!IsDisposed)
        {
            Controls.Clear();
            Dispose();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Closing would dispose the session's control with the window: RDCM leaves full screen instead. Windows shutting
        // down isn't held up: the control is only taken out, and RDCM's own close ends the session.
        if (e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing)
        {
            Controls.Clear();
        }
        else
        {
            e.Cancel = true;
        }
        _leave();
        base.OnFormClosing(e);
    }

    protected override void WndProc(ref Message m)
    {
        // It spans monitors that can have different scales: a scale change never resizes it.
        if (m.Msg == WmDpiChanged)
        {
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    /// <summary>
    /// Where the window goes once the host has laid out the session's monitors: across the virtual screen when the remote
    /// layout matches the local monitors; on one monitor when the host gave the session exactly that monitor's place; and
    /// otherwise (a host that limits monitors and keeps the tab's size, for example) on <paramref name="home"/>, the
    /// monitor RDCM is on, as full screen on one monitor would be. A desktop the size of <paramref name="home"/> stays there
    /// (after it was asked to fill it), even when another monitor of that size is at the desktop's place.
    /// </summary>
    public static System.Drawing.Rectangle BoundsFor(System.Drawing.Rectangle virtualScreen, IReadOnlyList<System.Drawing.Rectangle> monitors,
        System.Drawing.Rectangle home, bool matchesLocal, System.Drawing.Rectangle? remote) =>
        matchesLocal ? virtualScreen
        : remote is { } box && box.Size != home.Size && monitors.Contains(box) ? box
        : home;

    /// <summary>
    /// The host laid out a desktop smaller than the one monitor full screen covers (the tab's, with black bars around it),
    /// so it can be asked to fill that monitor. A larger layout (several monitors that don't match) is left as it is.
    /// </summary>
    public static bool ShowsSmallerDesktop(System.Drawing.Size remote, System.Drawing.Size covered) =>
        remote != covered && remote.Width <= covered.Width && remote.Height <= covered.Height;

    private sealed class OwnerWindow(IntPtr handle) : IWin32Window
    {
        public IntPtr Handle { get; } = handle;
    }
}
