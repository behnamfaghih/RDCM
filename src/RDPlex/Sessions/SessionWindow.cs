using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;

namespace RDCM;

/// <summary>
/// B16: a window of its own for one session's view (toolbar, environment label and remote desktop). The session isn't
/// touched: its view moves here from its tab and back, as unselected tabs already move it out of the window and in again
/// (the spike kept the same control connected through every move). Closing this window, or Ctrl+W in it, asks for the
/// session's tab to close with the tab's rules; only <see cref="Release"/> closes it and leaves the session as it is.
/// </summary>
internal sealed class SessionWindow : Window
{
    private bool _released;

    public SessionWindow(FrameworkElement view, string label, ImageSource? icon)
    {
        if (System.Windows.Application.Current?.TryFindResource("AppWindowStyle") is Style style)
        {
            Style = style;
        }
        // The toolbar with its icons, and what a failed session needs to say, still fit.
        // Half of a small screen, so it can be snapped beside another window; the toolbar drops what its menu also has.
        MinWidth = 420 * TextScale.WindowFactor;
        MinHeight = 240;
        Icon = icon;
        Content = view;
        SetLabel(label);
        ThemeManager.TrackWindow(this);
        WindowFocus.Track(this, () => Content as SessionView, () => (Content as SessionView)?.FocusTargetWhenSessionHides);
    }

    /// <summary>The user closed the window: the main window closes the session's tab, after asking when it's active.</summary>
    public event Action? CloseRequested;

    /// <summary>The tab's label (a Quick Connect tab's private one), never its address.</summary>
    public void SetLabel(string label)
    {
        Title = $"{label} - RDPlex";
        AutomationProperties.SetName(this, Title);
    }

    /// <summary>Takes the session's view out and closes the window, leaving the session as it is.</summary>
    public void Release()
    {
        _released = true;
        Content = null;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!_released && !e.Cancel)
        {
            // The tab decides (it may ask first); a window can't be closed again from inside its own Closing.
            e.Cancel = true;
            Dispatcher.BeginInvoke(() => CloseRequested?.Invoke());
        }
    }

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        // As in the main window: keys typed into the remote desktop are the remote computer's, and an open dropdown keeps its keys.
        if (e.Key is Key.W or Key.F4 && Keyboard.Modifiers == ModifierKeys.Control && !IsForRemoteOrPopup(e.OriginalSource as DependencyObject))
        {
            e.Handled = true;
            CloseRequested?.Invoke();
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    private bool IsForRemoteOrPopup(DependencyObject? source)
    {
        if (SessionKeyRouting.IsFromSessionHost(source) ||
            (source is Visual visual && PresentationSource.FromVisual(visual)?.RootVisual is { } root && !ReferenceEquals(root, this)))
        {
            return true;
        }
        for (; source is not null; source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source))
        {
            if (source is System.Windows.Controls.ComboBox { IsDropDownOpen: true })
            {
                return true;
            }
        }
        return false;
    }
}
