using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ListBox = System.Windows.Controls.ListBox;

namespace RDCM;

/// <summary>One page in a dialog's navigation: its icon and name, and marks for settings in use and for a problem.</summary>
public sealed class PageItem : ListBoxItem
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(string), typeof(PageItem), new PropertyMetadata(null));
    public static readonly DependencyProperty IsInUseProperty = DependencyProperty.Register(
        nameof(IsInUse), typeof(bool), typeof(PageItem), new PropertyMetadata(false, (item, _) => ((PageItem)item).UpdateName()));
    public static readonly DependencyProperty HasProblemProperty = DependencyProperty.Register(
        nameof(HasProblem), typeof(bool), typeof(PageItem), new PropertyMetadata(false, (item, _) => ((PageItem)item).UpdateName()));

    public string? Icon { get => (string?)GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public FrameworkElement? Page { get; internal set; }

    /// <summary>The page holds a setting other than the default.</summary>
    public bool IsInUse { get => (bool)GetValue(IsInUseProperty); set => SetValue(IsInUseProperty, value); }

    /// <summary>The page holds a field that has to be corrected before saving.</summary>
    public bool HasProblem { get => (bool)GetValue(HasProblemProperty); set => SetValue(HasProblemProperty, value); }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        UpdateName();
    }

    private void UpdateName() => AutomationProperties.SetName(this,
        $"{Content}{(HasProblem ? ", needs attention" : IsInUse ? ", settings changed" : "")}");
}

/// <summary>
/// A dialog in pages: the list on the left shows one page at a time. The arrow keys change page in the list, Enter goes
/// to the page's first field, and Ctrl+Tab and Ctrl+Page Down change page from anywhere. An access key for a field on
/// another page opens that page first, so every access key in the dialog works from everywhere.
/// </summary>
internal sealed class PageNavigator
{
    private readonly ListBox _list;
    private readonly ScrollViewer _scroller;
    private readonly Window _window;
    private int _shown;

    /// <param name="pages">The pages, in the order of the list's items.</param>
    public PageNavigator(Window window, ListBox list, ScrollViewer scroller, params FrameworkElement[] pages)
    {
        (_window, _list, _scroller) = (window, list, scroller);
        Pages = list.Items.OfType<PageItem>().ToArray();
        for (var index = 0; index < pages.Length; index++) Pages[index].Page = pages[index];
        list.SelectionChanged += (_, e) => { if (ReferenceEquals(e.OriginalSource, list)) Show(); };
        list.PreviewKeyDown += List_PreviewKeyDown;
        window.PreviewKeyDown += Window_PreviewKeyDown;
        list.SelectedIndex = 0;
    }

    public IReadOnlyList<PageItem> Pages { get; }

    public PageItem Current => (PageItem)_list.SelectedItem;

    /// <summary>Shows the page that holds <paramref name="element"/> and moves focus to it.</summary>
    public void GoTo(UIElement element)
    {
        if (PageOf(element) is { } page) _list.SelectedItem = page;
        _scroller.UpdateLayout();
        // A field that is off now can't take focus; the page's first field is the way to turn it on.
        if (element.IsEnabled) element.Focus();
        else FocusFirstField();
    }

    public PageItem? PageOf(UIElement element) => Pages.FirstOrDefault(item => Contains(item.Page, element));

    private void Show()
    {
        // A list always has a page: Ctrl+click would otherwise clear the selection.
        if (_list.SelectedIndex < 0)
        {
            _list.SelectedIndex = _shown;
            return;
        }
        _shown = _list.SelectedIndex;
        foreach (var item in Pages)
            if (item.Page is { } page) page.Visibility = item.IsSelected ? Visibility.Visible : Visibility.Collapsed;
        _scroller.ScrollToTop();
    }

    private void List_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        // Enter here goes to the page; it doesn't press the default button.
        FocusFirstField();
        e.Handled = true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleKey(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers)) e.Handled = true;
    }

    internal bool HandleKey(Key key, ModifierKeys modifiers)
    {
        var step = (key, modifiers) switch
        {
            (Key.Tab or Key.PageDown, ModifierKeys.Control) => 1,
            (Key.Tab, ModifierKeys.Control | ModifierKeys.Shift) or (Key.PageUp, ModifierKeys.Control) => -1,
            _ => 0
        };
        if (step != 0)
        {
            var inList = _list.IsKeyboardFocusWithin;
            _list.SelectedIndex = (_list.SelectedIndex + step + Pages.Count) % Pages.Count;
            if (inList) Current.Focus();
            else FocusFirstField();
            // The field that takes focus names itself; this names the page it's on.
            UIElementAutomationPeer.CreatePeerForElement(_list)?.RaiseNotificationEvent(AutomationNotificationKind.Other,
                AutomationNotificationProcessing.ImportantMostRecent, $"{Current.Content} page", "RDPlexPage");
            return true;
        }
        return modifiers == ModifierKeys.Alt && key is >= Key.A and <= Key.Z && OpenAccessKey((char)('A' + (key - Key.A)));
    }

    private bool OpenAccessKey(char letter)
    {
        if (Current.Page is { } shown && AccessKeyTarget(shown, letter) is { } here)
        {
            if (here.IsEnabled || IsHidden(here, shown)) return false;
            GoTo(here);
            return true;
        }
        foreach (var item in Pages)
        {
            if (item.Page is null || AccessKeyTarget(item.Page, letter) is not { } target || IsHidden(target, item.Page)) continue;
            GoTo(target);
            if (!target.IsEnabled) return true;
            // The key now does what it does on its own page: a switch switches and a button opens.
            if (PresentationSource.FromVisual(_window) is { } keys) AccessKeyManager.ProcessKey(keys, letter.ToString(), false);
            return true;
        }
        return false;
    }

    /// <summary>The field that <paramref name="letter"/> goes to on a page, whether or not the page is shown.</summary>
    internal static UIElement? AccessKeyTarget(DependencyObject root, char letter)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            var target = child switch
            {
                SettingRow row when Has(row.Title, letter) => row.Content as UIElement,
                System.Windows.Controls.Label label when Has(label.Content as string, letter) => label.Target,
                System.Windows.Controls.Primitives.ButtonBase button when Has(button.Content as string, letter) => button,
                _ => null
            };
            if ((target ?? AccessKeyTarget(child, letter)) is { } found) return found;
        }
        return null;

        static bool Has(string? text, char letter)
        {
            var at = text?.IndexOf('_') ?? -1;
            return at >= 0 && at + 1 < text!.Length && char.ToUpperInvariant(text[at + 1]) == letter;
        }
    }

    /// <summary>The page hides it, such as a button for a warning that isn't there.</summary>
    private static bool IsHidden(DependencyObject element, FrameworkElement page)
    {
        for (var current = element; current is not null && !ReferenceEquals(current, page); current = LogicalTreeHelper.GetParent(current))
            if (current is UIElement { Visibility: not Visibility.Visible }) return true;
        return false;
    }

    private void FocusFirstField()
    {
        _scroller.UpdateLayout();
        Current.Page?.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private static bool Contains(FrameworkElement? page, DependencyObject element)
    {
        for (DependencyObject? parent = element; parent is not null; parent = LogicalTreeHelper.GetParent(parent))
            if (ReferenceEquals(parent, page)) return true;
        return false;
    }
}
