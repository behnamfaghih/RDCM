using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Panel = System.Windows.Controls.Panel;
using Size = System.Windows.Size;

namespace RDCM;

/// <summary>
/// A connection's tags as chips inside one field. Type and press Enter to add; press a chip, or Backspace in the empty
/// field, to remove. The Left arrow key goes from the text to the chips, so they aren't extra Tab stops.
/// </summary>
public sealed class TagField : StackPanel
{
    private readonly ChipPanel _chips = new();
    private readonly TextBlock _error = new();

    public TagField()
    {
        Input = new ComboBox { IsEditable = true, IsTextSearchEnabled = true, MaxDropDownHeight = 240 };
        Input.SetResourceReference(StyleProperty, "TagInput");
        Input.SetValue(UiAssist.PlaceholderProperty, "Add a tag");
        AutomationProperties.SetName(Input, "Tags");
        AutomationProperties.SetHelpText(Input, "Type a tag and press Enter. Backspace removes the last tag; the Left arrow key goes to the tags.");
        Input.PreviewKeyDown += Input_PreviewKeyDown;
        Input.PreviewMouseLeftButtonUp += Input_PreviewMouseLeftButtonUp;
        Input.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => _error.Text = ""));

        var scroller = new ScrollViewer
        {
            Content = _chips, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            // Two rows of chips; more scroll inside the field, so the page keeps its height. With large text the page
            // scrolls anyway, so there the field shows them all.
            MaxHeight = TextScale.IsLarge ? double.PositiveInfinity : 64 * TextScale.Factor
        };
        var chrome = new ContentControl { Content = scroller, Focusable = false };
        chrome.SetResourceReference(StyleProperty, "TagFieldChrome");
        _error.SetResourceReference(StyleProperty, "FieldErrorText");
        Children.Add(chrome);
        Children.Add(_error);
        Tags.CollectionChanged += (_, _) => { _error.Text = ""; Rebuild(); Changed?.Invoke(this, EventArgs.Empty); };
        Rebuild();
    }

    public ObservableCollection<string> Tags { get; } = [];

    /// <summary>The text field, with the tags in use elsewhere as suggestions.</summary>
    public ComboBox Input { get; }

    /// <summary>Commas and semicolons separate tags, for a list typed or pasted at once.</summary>
    public bool SplitsLists { get; set; }

    /// <summary>The most tags the field takes: what a connection can have, unless it lists tags to take away.</summary>
    public int MaxTags { get; set; } = ProfileTags.MaxCount;

    public event EventHandler? Changed;

    internal string Error => _error.Text;

    internal TextBlock ErrorText => _error;

    internal IEnumerable<Button> Chips => _chips.Children.OfType<Button>();

    /// <summary>Adds what is typed. False when it can't be a tag; the field then says why and has focus.</summary>
    public bool Commit()
    {
        if (string.IsNullOrWhiteSpace(Input.Text)) return true;
        var typed = SplitsLists ? BulkEditDialog.SplitTags(Input.Text) : [Input.Text];
        var tags = new List<string>();
        foreach (var text in typed)
        {
            if (ProfileTags.TryNormalizeName(text, out var tag))
            {
                if (!Tags.Contains(tag, ProfileTags.Comparer) && !tags.Contains(tag, ProfileTags.Comparer)) tags.Add(tag);
                continue;
            }
            return Refuse();
        }
        if (Tags.Count + tags.Count > MaxTags) return Refuse();
        foreach (var tag in tags) Insert(tag);
        Input.SelectedItem = null;
        Input.Text = "";
        Announce(tags.Count == 0 ? $"{string.Join(", ", typed)} is already added." : $"Added {string.Join(", ", tags)}. {Count()}");
        return true;

        bool Refuse()
        {
            _error.Text = ProfileTags.Limits;
            Input.Focus();
            // Later, so a dialog that opens the field's page first has it on screen when it's read out.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () => UIElementAutomationPeer.CreatePeerForElement(_error)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged));
            return false;
        }
    }

    /// <summary>Adds a valid tag in order. False when it's already there or the limit is reached.</summary>
    public bool Insert(string tag)
    {
        if (Tags.Count >= MaxTags || Tags.Contains(tag, ProfileTags.Comparer)) return false;
        var index = 0;
        while (index < Tags.Count && ProfileTags.Comparer.Compare(Tags[index], tag) < 0) index++;
        Tags.Insert(index, tag);
        return true;
    }

    private void Remove(string tag, bool focusChips)
    {
        var index = Tags.IndexOf(tag);
        if (index < 0) return;
        Tags.RemoveAt(index);
        UpdateLayout();
        if (focusChips && Chips.ElementAtOrDefault(Math.Min(index, Tags.Count - 1)) is { } next) next.Focus();
        else Input.Focus();
        Announce($"Removed {tag}. {Count()}");
    }

    private string Count() => Tags.Count switch { 0 => "No tags.", 1 => "1 tag.", var count => $"{count} tags." };

    private void Announce(string text) => UIElementAutomationPeer.CreatePeerForElement(Input)?.RaiseNotificationEvent(
        AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.ImportantMostRecent, text, "RDPlexTags");

    private void Rebuild()
    {
        _chips.Children.Clear();
        foreach (var tag in Tags)
        {
            var chip = new Button { Content = tag, IsTabStop = false, ToolTip = $"Remove {tag}" };
            chip.SetResourceReference(StyleProperty, "TagChip");
            AutomationProperties.SetName(chip, $"Remove tag {tag}");
            chip.Click += (_, _) => Remove(tag, chip.IsKeyboardFocused);
            chip.PreviewKeyDown += Chip_PreviewKeyDown;
            _chips.Children.Add(chip);
        }
        _chips.Children.Add(Input);
    }

    private void Chip_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var chip = (Button)sender;
        var index = _chips.Children.IndexOf(chip);
        switch (e.Key)
        {
            case Key.Delete or Key.Back when e.IsRepeat:
                break;
            case Key.Delete or Key.Back:
                Remove((string)chip.Content, focusChips: true);
                break;
            case Key.Left when index > 0:
                _chips.Children[index - 1].Focus();
                break;
            case Key.Right:
                _chips.Children[index + 1].Focus();
                break;
            case Key.Left or Key.Up or Key.Down:
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>A key held down to clear the text stops there; each tag takes a press of its own.</summary>
    private void Input_PreviewKeyDown(object sender, KeyEventArgs e) =>
        e.Handled = e.IsRepeat && e.Key == Key.Back && Input.Text.Length == 0 || HandleInputKey(e.Key, Keyboard.Modifiers);

    internal bool HandleInputKey(Key key, ModifierKeys modifiers)
    {
        if (modifiers != ModifierKeys.None) return false;
        if (key == Key.Enter)
        {
            if (Input.IsDropDownOpen)
            {
                // The list takes Enter to choose the suggestion; adding it follows.
                Dispatcher.BeginInvoke(() => { Commit(); Input.Focus(); }, DispatcherPriority.Input);
                return false;
            }
            if (string.IsNullOrWhiteSpace(Input.Text)) return false;
            Commit();
            Input.Focus();
            return true;
        }
        if (Input.IsDropDownOpen || Tags.Count == 0) return false;
        if (key == Key.Back && Input.Text.Length == 0)
        {
            Remove(Tags[^1], focusChips: false);
            return true;
        }
        if (key == Key.Left && Input.Text.Length == 0)
        {
            Chips.Last().Focus();
            return true;
        }
        return false;
    }

    private void Input_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(Input, source) is ComboBoxItem)
            Dispatcher.BeginInvoke(() => { Commit(); Input.Focus(); }, DispatcherPriority.Input);
    }

    /// <summary>Chips in rows, with the text field filling the rest of the last row.</summary>
    private sealed class ChipPanel : Panel
    {
        private const double Gap = 4;
        private static double SmallestInput => 96 * TextScale.Factor;
        private double _measuredWidth;

        protected override Size MeasureOverride(Size available)
        {
            var width = double.IsInfinity(available.Width) ? 320 : available.Width;
            _measuredWidth = width;
            foreach (UIElement child in InternalChildren) child.Measure(new Size(width, double.PositiveInfinity));
            // It takes the width it's given. Asking for all of it would round up, and the field's right edge would be cut.
            return new Size(Math.Min(SmallestInput, width), Place(width, width, arrange: false));
        }

        protected override Size ArrangeOverride(Size final)
        {
            // The place can be a little wider than it was measured. The rows stay as they were counted, or one could be left empty.
            Place(Math.Min(_measuredWidth, final.Width), final.Width, arrange: true);
            return final;
        }

        private double Place(double width, double end, bool arrange)
        {
            double x = 0, y = 0;
            var row = InternalChildren.Count == 0 ? 0 : InternalChildren.OfType<UIElement>().Max(child => child.DesiredSize.Height);
            for (var index = 0; index < InternalChildren.Count; index++)
            {
                var child = InternalChildren[index];
                var last = index == InternalChildren.Count - 1;
                var needed = last ? SmallestInput : Math.Min(child.DesiredSize.Width, width);
                if (x > 0 && x + needed > width)
                {
                    x = 0;
                    y += row + Gap;
                }
                // The text scrolls inside the rest of its row. Asking for its whole length would cut off the field's arrow.
                var given = last ? Math.Max(0, end - x) : needed;
                if (arrange) child.Arrange(new Rect(x, y, given, row));
                else if (last) child.Measure(new Size(Math.Max(0, given - 1), double.PositiveInfinity));
                x += needed + Gap;
            }
            return y + row;
        }
    }
}
