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
