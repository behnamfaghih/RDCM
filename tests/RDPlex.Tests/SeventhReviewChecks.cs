using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using RDCM;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBox = System.Windows.Controls.TextBox;

/// <summary>What the seventh independent review of the interface's pictures found, each kept right by a check. Fictional data only.</summary>
internal static class SeventhReviewChecks
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out NativeRect rect);

    /// <summary>What an empty or closed part of a dialog says about itself.</summary>
    public static void Words()
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        ConnectionProfile[] two =
        [
            new() { Name = "SQL 01", Host = "sql01.example.test", Username = "FABRIKAM\\operator", Group = "Sydney/Production" },
            new() { Name = "SQL 02", Host = "sql02.example.test", Group = "Sydney/Production" }
        ];

        With(new BulkEditDialog(two, ["Sydney"]), dialog =>
        {
            var (change, box) = ((CheckBox)dialog.FindName("ChangeUsername"), (TextBox)dialog.FindName("UsernameBox"));
            Expect(UiAssist.GetPlaceholder(box) == "Keep current", $"a username that isn't changed says so ({UiAssist.GetPlaceholder(box)})");
            change.IsChecked = true;
            Expect(UiAssist.GetPlaceholder(box) == "Empty removes the username", $"a username that is changed says what empty does ({UiAssist.GetPlaceholder(box)})");
            change.IsChecked = false;
            Expect(UiAssist.GetPlaceholder(box) == "Keep current", "and keeps it again when the box is cleared");
        });

        With(new TemplateEditorDialog("New template", [], null, two), dialog =>
        {
            var words = Shown(dialog);
            Expect(words.Contains("An empty username or Not set keeps each connection's own value. Tags are added to the ones it has.", StringComparison.Ordinal), $"a template says what empty fields do ({words})");
        });

        With(new MoveToGroupDialog(two, []), dialog =>
        {
            var box = (System.Windows.Controls.ComboBox)dialog.FindName("GroupBox");
            var now = ((TextBlock)dialog.FindName("GroupCurrent")).Text;
            Expect(now == "Now in “Sydney / Production”.", $"help under the field is one short line, with the group as it's read elsewhere ({now})");
            Expect(box.ToolTip is string tip && tip.Contains("such as Production/Web", StringComparison.Ordinal) && AutomationProperties.GetHelpText(box).Contains(tip, StringComparison.Ordinal), "the rest is its tooltip and is read out");
        });

        With(ChoiceDialog.CreateMessage("Couldn't save connections", "The file is in use.", ChoiceDialogKind.Warning, "connections.json is open in another program."), dialog =>
        {
            var toggle = HomeChecks.Descendants<Button>(dialog).Single(button => button.Content as string == "Show details");
            Expect(UiAssist.GetIcon(toggle) == "\uE76C", "closed details have an arrow to the right, as everywhere else");
            toggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, toggle));
            Expect(UiAssist.GetIcon(toggle) == "\uE70D" && toggle.Content as string == "Hide details", "open details have an arrow down");
        });
        Report(failed);
    }

    /// <summary>A card keeps its room around what it holds, and a dialog as tall as its content has no empty line under it.</summary>
    public static void Room()
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        var folder = Directory.CreateTempSubdirectory("rdplex-seventh-").FullName;
        try
        {
            var dialogs = SurfaceCaptures.AllDialogs(folder);
            With(dialogs.Single(item => item.Name == "Workspace backup - with a passphrase").Create(), dialog =>
            {
                var card = (Border)dialog.FindName("PassphraseFields");
                SurfaceCaptures.Prepare(dialog);
                LayoutAuditWindows.Idle(dialog);
                var field = (FrameworkElement)dialog.FindName("Passphrase");
                var label = HomeChecks.Descendants<Label>(card).First();
                var above = label.TranslatePoint(new System.Windows.Point(), card).Y;
                var below = card.ActualHeight - field.TranslatePoint(new System.Windows.Point(0, field.ActualHeight), card).Y;
                Expect(above >= 15.5 && below >= 15.5, $"the passphrase card has {above:0.#} above its fields and {below:0.#} below");
                Expect(!((TextBlock)dialog.FindName("PlaintextWarning")).IsVisible, "an encrypted backup has no note that anyone can read it");
            });
            foreach (var (name, create) in dialogs)
            {
                foreach (var scale in new[] { 100, 125, 150, 175, 200, 225 })
                {
                    var dialog = create();
                    LayoutAuditWindows.AllowAnySize(dialog);
                    dialog.ShowActivated = false;
                    try
                    {
                        dialog.Show();
                        LayoutAuditWindows.SetDpi(dialog, 96 * scale / 100);
                        LiveLabChecks.Pump(TimeSpan.FromMilliseconds(60));
                        LayoutAuditWindows.Idle(dialog);
                        GetClientRect(new WindowInteropHelper(dialog).Handle, out var client);
                        var content = (FrameworkElement)VisualTreeHelper.GetChild(dialog, 0);
                        var empty = client.Bottom - content.ActualHeight * VisualTreeHelper.GetDpi(dialog).DpiScaleY;
                        var under = HwndSource.FromHwnd(new WindowInteropHelper(dialog).Handle)!.CompositionTarget!.BackgroundColor;
                        // Sizes are rounded, so a line can be left over. It has the footer's colour then.
                        Expect(empty < 1 || empty < 3 && under == ((SolidColorBrush)dialog.FindResource("HeaderBackground")).Color, $"{name} at {scale}%: {empty:0.##} pixels under the content are {under}");
                    }
                    finally { dialog.Close(); }
                }
            }
        }
        finally { Directory.Delete(folder, true); }
        Report(failed);
    }

    private static string Shown(Window dialog) =>
        string.Join(" | ", HomeChecks.Descendants<TextBlock>(dialog).Where(text => text.IsVisible && text.Text.Length > 0).Select(text => text.Text));

    private static void With(Window dialog, Action<Window> check)
    {
        LayoutAuditWindows.AllowAnySize(dialog);
        dialog.ShowActivated = false;
        try
        {
            dialog.Show();
            LayoutAuditWindows.Idle(dialog);
            check(dialog);
        }
        finally { dialog.Close(); }
    }

    private static void Report(List<string> failed)
    {
        if (failed.Count > 0) throw new InvalidOperationException("Seventh review check failed: " + string.Join(". ", failed) + ".");
    }
}
