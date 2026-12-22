using System.Collections;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Resources;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Linq;
using RDCM;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using Rectangle = System.Windows.Shapes.Rectangle;
using SystemColors = System.Windows.SystemColors;

/// <summary>
/// S10 (C6 design tokens, C10 motion): palettes and tokens, calculated WCAG contrast of real inputs, colour literals in
/// compiled application XAML, the dialog type ramp, readable editor section headings, the reduced-motion policy and
/// the session activity bar. No RDP host is used; stores live in a temporary folder.
/// </summary>
internal static class DesignTokenChecks
{
    private static readonly string[] Surfaces =
        ["WindowBackground", "CardBackground", "HeaderBackground", "ControlBackground", "PopupBackground"];

    private static readonly string[] Environments = ["Production", "Staging", "Test", "Development"];

    private static readonly (double Size, FontWeight Weight)[] TypeRamp =
    [
        (12, FontWeights.Normal), (14, FontWeights.Normal), (14, FontWeights.SemiBold),
        (18, FontWeights.SemiBold), (22, FontWeights.SemiBold), (28, FontWeights.SemiBold)
    ];

    private static readonly HashSet<string> ColourProperties = new(StringComparer.Ordinal)
    {
        "Background", "Foreground", "BorderBrush", "Fill", "Stroke", "Color", "CaretBrush", "SelectionBrush",
        "SelectionTextBrush", "OpacityMask"
    };

    private static readonly HashSet<string> NamedColours = typeof(System.Windows.Media.Colors)
        .GetProperties(BindingFlags.Public | BindingFlags.Static)
        .Select(property => property.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static readonly Regex ColourLiteral = new(@"^\s*(#[0-9A-Fa-f]{3,8}|sc#.*)\s*$", RegexOptions.CultureInvariant);

    public static void Tokens()
    {
        var app = Application.Current;
        var dark = ThemeManager.GetPalette("Dark");
        var roles = dark.Keys.ToHashSet(StringComparer.Ordinal);
        foreach (var theme in new[] { "Light", "HighContrast" })
        {
            Require(ThemeManager.GetPalette(theme).Keys.ToHashSet(StringComparer.Ordinal).SetEquals(roles),
                $"the {theme} palette defines a different set of colour roles from Dark");
        }
        string[] required =
        [
            "InputStrokeBrush", "FocusStrokeBrush",
            .. Environments.Select(name => $"Environment{name}Brush"),
            .. Environments.Select(name => $"Environment{name}TextBrush")
        ];
        foreach (var role in required)
        {
            Require(roles.Contains(role), $"colour role {role} is missing");
        }

        var defaults = new ResourceDictionary { Source = new Uri("pack://application:,,,/RDPlex;component/Themes/Colors.xaml") };
        foreach (var role in roles)
        {
            Require(defaults[role] is SolidColorBrush fallback && fallback.Color == dark[role],
                $"Themes/Colors.xaml has no default for {role} matching the Dark palette");
        }

        var systemColours = typeof(SystemColors).GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(property => property.PropertyType == typeof(Color))
            .Select(property => (Color)property.GetValue(null)!)
            .ToHashSet();
        foreach (var (role, colour) in ThemeManager.GetPalette("HighContrast"))
        {
            Require(systemColours.Contains(colour), $"High Contrast maps {role} to a colour that isn't a Windows system colour");
        }

        (string Key, object Value)[] tokens =
        [
            ("Space1", 4d), ("Space2", 8d), ("Space3", 12d), ("Space4", 16d), ("Space5", 24d), ("Space6", 32d),
            ("ControlHeight", 36d), ("ControlHeightCompact", 32d), ("CommandBarHeight", 48d), ("TabHeight", 38d),
            ("StatusBarHeight", 28d), ("RowHeight", 52d), ("RowHeightCompact", 32d), ("DialogMinButtonWidth", 96d),
            ("FontSizeCaption", 12d), ("FontSizeBody", 14d), ("FontSizeSubtitle", 18d), ("FontSizeTitle", 22d),
            ("FontSizeDisplay", 28d), ("FocusStrokeThickness", 2d),
            ("ControlCornerRadius", new CornerRadius(6)), ("OverlayCornerRadius", new CornerRadius(8)),
            ("ElevationStrokeThickness", new Thickness(1))
        ];
        foreach (var (key, value) in tokens)
        {
            Require(Equals(defaults[key], value), $"token {key} should be {value}");
        }
        Require(defaults["UiFont"] is FontFamily { Source: "Segoe UI Variable Text, Segoe UI" },
            "UiFont should be Segoe UI Variable Text with the Segoe UI fallback");
        Require(defaults["DisplayFont"] is FontFamily { Source: "Segoe UI Variable Display, Segoe UI" },
            "DisplayFont should be Segoe UI Variable Display with the Segoe UI fallback");
        Require(defaults["TransparentBrush"] is SolidColorBrush { Color.A: 0 }, "TransparentBrush should be fully transparent");
        foreach (var key in new[] { "MotionDurationNone", "MotionDurationFast", "MotionDurationNormal" })
        {
            Require(defaults[key] is Duration, $"motion token {key} is missing");
        }
        Require(defaults["MotionPopupAnimation"] is PopupAnimation.None, "popups should not animate by default");

        (string Key, double Size, FontWeight Weight, string Font)[] ramp =
        [
            ("CaptionText", 12, FontWeights.Normal, "UiFont"), ("BodyText", 14, FontWeights.Normal, "UiFont"),
            ("BodyStrongText", 14, FontWeights.SemiBold, "UiFont"), ("SubtitleText", 18, FontWeights.SemiBold, "UiFont"),
            ("TitleText", 22, FontWeights.SemiBold, "DisplayFont"), ("DisplayText", 28, FontWeights.SemiBold, "DisplayFont")
        ];
        foreach (var (key, size, weight, font) in ramp)
        {
            var text = new TextBlock { Style = (Style)app.FindResource(key) };
            var family = ((FontFamily)app.FindResource(font)).Source;
            Require(text.FontSize == size && text.FontWeight == weight && text.FontFamily.Source == family,
                $"{key} should be {size} px {weight} in {font}");
        }

        try
        {
            foreach (var theme in new[] { "Light", "Dark" })
            {
                ThemeManager.Apply(theme);
                foreach (var (role, colour) in ActivePalette(theme))
                {
                    Require(app.Resources[role] is SolidColorBrush applied && applied.Color == colour,
                        $"{theme}: {role} isn't applied at runtime");
                }
            }
        }
        finally
        {
            ThemeManager.Apply("System");
        }
    }

    /// <summary>
    /// C14: a theme change sends an active window one inactive and one active WM_NCACTIVATE, which repaints a caption
    /// Windows left in the old theme, and only when the dark mode value changes. The pixels were measured on a hosted
    /// Server 2022 runner; the screenshot tour checks them there.
    /// </summary>
    public static void CaptionRepaint()
    {
        const int WmNcActivate = 0x0086;
        var window = new Window { Width = 320, Height = 200, Title = "C14 caption", ShowInTaskbar = false };
        var messages = new List<IntPtr>();
        try
        {
            ThemeManager.Apply("Light");
            window.Show();
            var source = (System.Windows.Interop.HwndSource)PresentationSource.FromVisual(window)!;
            source.AddHook((IntPtr _, int message, IntPtr wParam, IntPtr _, ref bool _) =>
            {
                if (message == WmNcActivate) messages.Add(wParam);
                return IntPtr.Zero;
            });
            window.Activate();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            // With High Contrast on, every theme is light, so nothing changes and nothing is sent.
            var active = window.IsActive && !SystemParameters.HighContrast;
            Require(window.IsActive || Environment.GetEnvironmentVariable("CI") != "true", "On a hosted runner the check window should be active.");
            var foreground = GetForegroundWindow();
            var focused = Keyboard.FocusedElement;

            messages.Clear();
            ThemeManager.Apply("Light");
            Require(messages.Count == 0, "An unchanged theme must not touch the caption.");
            ThemeManager.Apply("Dark");
            Require(active ? messages.SequenceEqual([IntPtr.Zero, new IntPtr(1)]) && window.IsActive : messages.Count == 0,
                $"Light to Dark should {(active ? "repaint the active caption once and keep the window active" : "leave an inactive window alone")}, " +
                $"not send [{string.Join(", ", messages)}].");
            messages.Clear();
            ThemeManager.Apply("Dark");
            Require(messages.Count == 0, "Applying Dark again must not touch the caption.");
            ThemeManager.Apply("Light");
            Require(active ? messages.SequenceEqual([IntPtr.Zero, new IntPtr(1)]) : messages.Count == 0, "Dark to Light repaints an active caption too.");
            Require(GetForegroundWindow() == foreground && Equals(Keyboard.FocusedElement, focused),
                "Repainting the caption must not move activation or keyboard focus.");
        }
        finally
        {
            window.Close();
            ThemeManager.Apply("System");
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    public static void Contrast()
    {
        foreach (var theme in new[] { "Light", "Dark" })
        {
            var palette = ThemeManager.GetPalette(theme);
            foreach (var surface in Surfaces.Append("SurfaceBackground"))
            {
                RequireContrast(palette, "PrimaryText", surface, 4.5, theme);
                RequireContrast(palette, "SecondaryText", surface, 4.5, theme);
                RequireContrast(palette, "InputStrokeBrush", surface, 3, theme);
                RequireContrast(palette, "StrongBorderBrush", surface, 3, theme);
                RequireContrast(palette, "FocusStrokeBrush", surface, 3, theme);
            }
            foreach (var surface in Surfaces)
            {
                RequireContrast(palette, "TertiaryText", surface, 4.5, theme);
            }
            foreach (var surface in new[] { "WindowBackground", "CardBackground", "SurfaceBackground" })
            {
                foreach (var text in new[] { "AccentText", "ErrorBrush", "WarningBrush", "SuccessBrush" })
                {
                    RequireContrast(palette, text, surface, 4.5, theme);
                }
                // The environment is a dot and its name, beside other text on any of these surfaces.
                foreach (var environment in Environments)
                {
                    RequireContrast(palette, $"Environment{environment}Brush", surface, 3, theme);
                    RequireContrast(palette, $"Environment{environment}TextBrush", surface, 4.5, theme);
                }
            }
            RequireContrast(palette, "AccentForeground", "AccentButtonBackground", 4.5, theme);
            RequireContrast(palette, "SelectedText", "SelectedBackground", 4.5, theme);
            // A19: a search match is bold text on its own background.
            RequireContrast(palette, "SearchMatchText", "SearchMatchBackground", 4.5, theme);
            RequireContrast(palette, "SecondaryText", "TrackBackground", 4.5, theme);
            RequireContrast(palette, "SegmentText", "SegmentBackground", 4.5, theme);
            RequireContrast(palette, "ChipText", "ChipBackground", 4.5, theme);
            RequireContrast(palette, "SelectedText", "PanelHover", 4.5, theme);
        }

        var contrast = ThemeManager.GetPalette("HighContrast");
        Require(contrast["InputStrokeBrush"] == SystemColors.WindowTextColor && contrast["FocusStrokeBrush"] == SystemColors.WindowTextColor,
            "High Contrast input and focus strokes should use WindowText");
        Require(contrast["SearchMatchBackground"] == SystemColors.HighlightColor && contrast["SearchMatchText"] == SystemColors.HighlightTextColor,
            "High Contrast search matches should use Highlight and HighlightText");
        foreach (var environment in Environments)
        {
            Require(contrast[$"Environment{environment}Brush"] == SystemColors.WindowTextColor &&
                contrast[$"Environment{environment}TextBrush"] == SystemColors.WindowTextColor,
                $"High Contrast {environment} dots and names should be WindowText");
        }
    }

    public static void InputStrokes()
    {
        var window = Place(new Window { Style = (Style)Application.Current.FindResource("AppWindowStyle"), Width = 480, Height = 360 });
        var text = new TextBox();
        var choice = new ComboBox { ItemsSource = new[] { "One", "Two" }, SelectedIndex = 0 };
        var editable = new ComboBox { IsEditable = true, ItemsSource = new[] { "One" } };
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(text);
        panel.Children.Add(choice);
        panel.Children.Add(editable);
        window.Content = panel;
        var strokes = new Dictionary<string, Color>();
        try
        {
            window.Show();
            foreach (var theme in new[] { "Light", "Dark" })
            {
                ThemeManager.Apply(theme);
                Pump(window);
                var palette = ActivePalette(theme);
                foreach (var (name, control) in new (string, Control)[] { ("TextBox", text), ("ComboBox", choice), ("editable ComboBox", editable) })
                {
                    Require(control.MinHeight == 36, $"{name} should use the 36 px ControlHeight token");
                    RequireBoundary(control, palette, $"{theme} {name}");
                    strokes[theme] = ((SolidColorBrush)((Border)control.Template.FindName("Chrome", control)).BorderBrush).Color;
                }
            }
            Require(SystemParameters.HighContrast || strokes["Light"] != strokes["Dark"],
                "input strokes didn't follow the runtime theme change");
        }
        finally
        {
            window.Close();
            ThemeManager.Apply("System");
        }
    }

    /// <summary>The real connection search (sidebar) and Go to… search (palette window) in Light and Dark.</summary>
    public static void SearchFields()
    {
        var directory = Directory.CreateTempSubdirectory("rdcm-tokens-");
        var store = new ProfileStore(Path.Combine(directory.FullName, "connections.json"));
        store.Save([new ConnectionProfile { Name = "Token profile", Host = "tokens.example.invalid" }]);
        var preferences = new AppSettingsStore(Path.Combine(directory.FullName, "settings.json"));
        preferences.Save(new() { Appearance = "Light" });
        var owner = new MainWindow(store, preferences) { ShowInTaskbar = false, ShowActivated = false };
        try
        {
            owner.Show();
            foreach (var theme in new[] { "Light", "Dark" })
            {
                ThemeManager.Apply(theme);
                Pump(owner);
                var colours = ActivePalette(theme);
                RequireBoundary((TextBox)owner.FindName("SearchBox"), colours, $"{theme} connection search");
                // The palette closes when deactivated, so each theme gets a fresh, unactivated instance.
                var palette = Place(new CommandPalette([], 0) { Owner = owner });
                try
                {
                    palette.Show();
                    Pump(palette);
                    RequireBoundary((TextBox)palette.FindName("QueryBox"), colours, $"{theme} Go to… search");
                }
                finally
                {
                    palette.Close();
                }
            }
        }
        finally
        {
            owner.Close();
            ThemeManager.Apply("System");
            try
            {
                directory.Delete(recursive: true);
            }
            catch (IOException)
            {
                // A leftover temporary folder doesn't affect the result.
            }
        }
    }

    /// <summary>The scanner itself: hex and named colours in colour properties are flagged; other values aren't.</summary>
    public static void ColourLiteralScanner()
    {
        var flagged = XDocument.Parse("""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <Border Background="#FFF" TextElement.Foreground="Red" />
                <Style><Setter Property="BorderBrush" Value="White" /></Style>
                <Color>#12345678</Color>
                <SolidColorBrush>Transparent</SolidColorBrush>
                <Trigger Property="Tag" Value="Busy" />
                <TextBlock Text="&#xE711;" Tag="Red" />
                <Border><Border.Background> Red </Border.Background></Border>
                <Style><Setter Property="Fill"><Setter.Value>Blue</Setter.Value></Setter></Style>
            </ResourceDictionary>
            """, LoadOptions.SetLineInfo);
        var findings = ColourLiterals(flagged, "synthetic.xaml");
        Require(findings.Count == 7, $"the scanner should flag 7 synthetic literals, found {findings.Count}: {string.Join("; ", findings)}");
        Require(findings.Any(finding => finding.EndsWith("<Border.Background>Red", StringComparison.Ordinal)) &&
            findings.Any(finding => finding.EndsWith("<Setter.Value>Blue", StringComparison.Ordinal)),
            "the scanner missed a named colour written as a colour property element");
        var clean = XDocument.Parse("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  Background="{DynamicResource CardBackground}" Tag="Gold Coast">
                <TextBlock Foreground="{StaticResource TransparentBrush}" Text="#1 result" />
                <TextBlock><TextBlock.Text>Red</TextBlock.Text></TextBlock>
                <Border><Border.Tag>Green</Border.Tag></Border>
                <Style><Setter Property="Tag"><Setter.Value>Blue</Setter.Value></Setter></Style>
            </Grid>
            """, LoadOptions.SetLineInfo);
        Require(ColourLiterals(clean, "clean.xaml").Count == 0, "the scanner flagged token references or ordinary text");
    }

    /// <summary>Scans every compiled application page (BAML in the RDCM assembly) mapped back to its source; only Themes/Colors.xaml is exempt.</summary>
    public static void NoColourLiterals()
    {
        var root = SourceFolder();
        var files = ApplicationXaml(root);
        var exempt = Path.GetFullPath(Path.Combine(root, "Themes", "Colors.xaml"));
        Require(files.Count >= 15 && files.Contains(exempt) &&
            files.Contains(Path.GetFullPath(Path.Combine(root, "Themes", "Controls.xaml"))) &&
            files.Contains(Path.GetFullPath(Path.Combine(root, "MainWindow", "MainWindow.xaml"))),
            $"compiled application XAML wasn't mapped to source ({files.Count} files)");
        var findings = files.Where(file => !string.Equals(file, exempt, StringComparison.OrdinalIgnoreCase))
            .SelectMany(file => ColourLiterals(XDocument.Load(file, LoadOptions.SetLineInfo), Path.GetRelativePath(root, file)))
            .ToList();
        Require(findings.Count == 0, "colour literals outside Themes/Colors.xaml: " + string.Join("; ", findings));
    }

    public static void XamlDialogTypography()
    {
        var root = SourceFolder();
        var dialogs = ApplicationXaml(root)
            .Where(file => file.EndsWith("Dialog.xaml", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFileName(file), "CommandPalette.xaml", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Require(dialogs.Length >= 12, $"dialog XAML wasn't found ({dialogs.Length})");
        var findings = new List<string>();
        foreach (var file in dialogs)
        {
            var name = Path.GetFileName(file);
            var document = XDocument.Load(file, LoadOptions.SetLineInfo);
            if ((string?)document.Root!.Attribute("Style") != "{StaticResource AppWindowStyle}") findings.Add($"{name}: not AppWindowStyle");
            // Compiled resource keys are lower-case, so names are compared without case.
            if (!string.Equals(name, "CommandPalette.xaml", StringComparison.OrdinalIgnoreCase) &&
                !document.Descendants().Any(element => (string?)element.Attribute("Style") == "{StaticResource TitleText}"))
            {
                findings.Add($"{name}: no TitleText heading");
            }
            foreach (var element in document.Descendants().Where(element => element.Name.LocalName != "Glyph"))
            {
                var line = ((IXmlLineInfo)element).LineNumber;
                var size = (string?)element.Attribute("FontSize");
                if (size is not null && !size.StartsWith("{StaticResource FontSize", StringComparison.Ordinal)) findings.Add($"{name}:{line} FontSize={size}");
                if (element.Attribute("FontWeight") is not null) findings.Add($"{name}:{line} FontWeight instead of a ramp style");
            }
        }
        Require(findings.Count == 0, "dialogs bypass the type ramp: " + string.Join("; ", findings));
    }

    public static void EditorTypography()
    {
        var display = ((FontFamily)Application.Current.FindResource("DisplayFont")).Source;
        try
        {
            foreach (var theme in new[] { "Dark", "Light" })
            {
                ThemeManager.Apply(theme);
                var palette = ActivePalette(theme);
                // With a gateway: without one its settings are off, and faint.
                var editor = Place(new ProfileDialog(new ConnectionProfile { Name = "Synthetic", Host = "server.example.test", Gateway = new() { Host = "gateway.example.test" } }));
                try
                {
                    editor.Show();
                    Pump(editor);
                    var heading = (TextBlock)editor.FindName("HeadingText");
                    Require(heading.FontSize == 22 && heading.FontWeight == FontWeights.SemiBold && heading.FontFamily.Source == display,
                        "the editor heading should use TitleText");
                    // Every page, with each setting's title readable on its card.
                    var pages = (ListBox)editor.FindName("PageList");
                    for (var page = 0; page < pages.Items.Count; page++)
                    {
                        pages.SelectedIndex = page;
                        Pump(editor);
                        foreach (var row in Descendants(editor).OfType<SettingRow>().Where(row => row.IsVisible))
                        {
                            var title = Descendants(row).OfType<AccessText>().Concat<FrameworkElement>(Descendants(row).OfType<TextBlock>()).First(item => item.IsVisible);
                            var colour = ((SolidColorBrush)System.Windows.Documents.TextElement.GetForeground(title)).Color;
                            Require(colour == palette["PrimaryText"] && Ratio(colour, palette["CardBackground"]) >= 4.5,
                                $"{theme}: the title of {row.Title} isn't PrimaryText at 4.5:1 or more");
                        }
                        RequireRamp(editor, $"{theme} connection editor, page {page + 1}");
                    }
                }
                finally
                {
                    editor.Close();
                }
            }
        }
        finally
        {
            ThemeManager.Apply("System");
        }
    }

    /// <summary>
    /// Real Export and Filters dialogs: each option's and check box caption's rendered text takes PrimaryText (4.5:1 or more on the
    /// surface behind it) rather than the Windows ControlText default, follows a theme change while the dialog is open,
    /// and still shows DisabledText when the option is unavailable.
    /// </summary>
    public static void CheckBoxCaptions()
    {
        // The caption comparison below must discount only the single access-key marker; prove that first.
        AccessKeyCaptionParser();
        var filters = Place(new SearchFiltersDialog(["Synthetic"], ["web"]));
        var synthetic = new ConnectionProfile { Name = "Synthetic", Host = "synthetic.example.test", Group = "Synthetic" };
        var export = Place(new ExportDialog([synthetic], [synthetic]));
        var boxes = new (Window Dialog, string Name, string Caption)[]
        {
            (export, "SelectedOption", "Selected connections (1)"),
            (export, "CsvOption", "Spreadsheet inventory (.csv)"),
            (filters, "FilterFavourites", "Favourites only"),
            (filters, "FilterRecent", "Recently connected only")
        };
        try
        {
            ThemeManager.Apply("Light");
            filters.Show();
            export.Show();
            // Dark, then Light and Dark again, all while both dialogs stay open.
            foreach (var theme in new[] { "Dark", "Light", "Dark" })
            {
                ThemeManager.Apply(theme);
                Pump(filters);
                Pump(export);
                var palette = ActivePalette(theme);
                foreach (var (dialog, name, caption) in boxes)
                {
                    var box = (ToggleButton)dialog.FindName(name);
                    var colour = CaptionColour(box, caption, $"{theme} {caption}");
                    var surface = SurfaceBehind(box);
                    Require(colour == palette["PrimaryText"] && Ratio(colour, surface) >= 4.5,
                        $"{theme}: the '{caption}' caption is drawn in {colour} at {Ratio(colour, surface):0.00}:1, not PrimaryText at 4.5:1 or more");

                    box.IsEnabled = false;
                    Pump(dialog);
                    Require(CaptionColour(box, caption, $"{theme} disabled {caption}") == palette["DisabledText"],
                        $"{theme}: the unavailable '{caption}' caption isn't DisabledText");
                    box.IsEnabled = true;
                    Pump(dialog);
                }
            }
        }
        finally
        {
            filters.Close();
            export.Close();
            ThemeManager.Apply("System");
        }
    }

    /// <summary>
    /// The colour the check box's content presenter actually draws its access-key caption in. A caption with an access
    /// key ("_Ask…") is rendered by an AccessText whose inner TextBlock holds Runs in Inlines and leaves TextBlock.Text
    /// empty, so the drawn text is rebuilt from those Runs. The inner TextBlock and every Run, including the underlined
    /// access-key Run, must resolve to the same solid brush.
    /// </summary>
    private static Color CaptionColour(ToggleButton box, string caption, string name)
    {
        var access = Descendants(box).OfType<AccessText>().SingleOrDefault();
        Require(access is not null && access.IsVisible && access.ActualWidth > 0 && access.ActualHeight > 0,
            $"{name}: the caption's AccessText wasn't laid out and shown");
        Require(VisualTreeHelper.GetChildrenCount(access!) == 1 && VisualTreeHelper.GetChild(access!, 0) is TextBlock,
            $"{name}: the AccessText has no rendered TextBlock");
        // The authored content must carry exactly one access-key marker whose visible form is the expected caption, and
        // the AccessText must hold that content and expose the marked character as its access key.
        var shown = access!;
        Require(box.Content is string, $"{name}: the check box content isn't a plain string caption");
        var content = box.Content as string ?? "";
        var (visible, marker) = VisibleCaption(content, name);
        Require(visible == caption, $"{name}: the caption '{content}' shows '{visible}', not '{caption}'");
        Require(shown.Text == content, $"{name}: the AccessText holds '{shown.Text}', not '{content}'");
        Require(char.ToUpperInvariant(shown.AccessKey) == char.ToUpperInvariant(visible[marker]),
            $"{name}: the access key is '{shown.AccessKey}', not '{visible[marker]}'");
        var text = (TextBlock)VisualTreeHelper.GetChild(shown, 0);
        var runs = Runs(text.Inlines).ToArray();
        var drawn = string.Concat(runs.Select(run => run.Text));
        // WPF may keep the marker in the Runs' text representation. Only that single marker, at its exact position in
        // the visible caption, is discounted; any other underscore or text difference still fails.
        var compared = drawn.Length == visible.Length + 1 && drawn[marker] == '_'
            ? drawn.Remove(marker, 1)
            : drawn;
        Require(text.IsVisible && text.ActualWidth > 0 && compared == caption,
            $"{name}: the rendered caption is '{drawn}', not '{caption}'");
        Require(text.Foreground is SolidColorBrush, $"{name}: the caption isn't drawn with a solid brush");
        var colour = ((SolidColorBrush)text.Foreground).Color;
        Require(runs.All(run => run.Foreground is SolidColorBrush solid && solid.Color == colour),
            $"{name}: part of the caption, such as the access key, is drawn in a different colour");
        return colour;
    }

    /// <summary>
    /// The caption comparison strips exactly one access-key marker: escaped underscores stay visible, and captions with
    /// no marker, two markers or a trailing marker are rejected rather than accepted as matches.
    /// </summary>
    private static void AccessKeyCaptionParser()
    {
        Require(VisibleCaption("_Ask before connecting to Production", "t") == ("Ask before connecting to Production", 0),
            "a leading marker isn't parsed");
        Require(VisibleCaption("Keep a diagnostic _log", "t") == ("Keep a diagnostic log", 18), "an inner marker isn't parsed");
        Require(VisibleCaption("a__b _c", "t") == ("a_b c", 4), "an escaped underscore is swallowed");
        foreach (var bad in new[] { "No marker", "_Two _markers", "Trailing_", "" })
        {
            var rejected = false;
            try { VisibleCaption(bad, "t"); }
            catch (InvalidOperationException) { rejected = true; }
            Require(rejected, $"'{bad}' was accepted as an access-key caption");
        }
    }

    /// <summary>
    /// The visible caption for WPF access-key text, and the index in the visible caption where the single marker sat.
    /// "__" is a literal underscore; exactly one lone "_" followed by a character is required.
    /// </summary>
    internal static (string Visible, int Marker) VisibleCaption(string content, string name)
    {
        var visible = new System.Text.StringBuilder();
        var marker = -1;
        for (var i = 0; i < content.Length; i++)
        {
            if (content[i] != '_')
            {
                visible.Append(content[i]);
                continue;
            }
            Require(i + 1 < content.Length, $"{name}: the caption '{content}' ends with a lone access-key marker");
            if (content[i + 1] == '_')
            {
                visible.Append('_');
                i++;
                continue;
            }
            Require(marker < 0, $"{name}: the caption '{content}' has more than one access-key marker");
            marker = visible.Length;
        }
        Require(marker >= 0, $"{name}: the caption '{content}' has no access-key marker");
        return (visible.ToString(), marker);
    }

    private static IEnumerable<System.Windows.Documents.Run> Runs(System.Windows.Documents.InlineCollection inlines)
    {
        foreach (var inline in inlines)
        {
            if (inline is System.Windows.Documents.Run run) yield return run;
            else if (inline is System.Windows.Documents.Span span)
            {
                foreach (var nested in Runs(span.Inlines)) yield return nested;
            }
        }
    }

    public static void ShortcutDialogTypography()
    {
        var registry = new CommandRegistry();
        registry.Add(new AppCommand { Id = "help", Title = "Help", Category = "Test", Shortcut = new(System.Windows.Input.Key.F1) });
        RequireCodeBuiltRamp(new ShortcutReferenceDialog(registry.Commands));
    }

    public static void MessageDialogTypography() =>
        RequireCodeBuiltRamp(ChoiceDialog.CreateMessage("Typography check", "A synthetic message.",
            ChoiceDialogKind.Error, "Synthetic details"));

    public static void Motion()
    {
        var app = Application.Current;
        var resources = app.Resources;
        var window = Place(new Window { Style = (Style)app.FindResource("AppWindowStyle"), Width = 360, Height = 200 });
        var combo = new ComboBox { ItemsSource = new[] { "One" }, SelectedIndex = 0 };
        var activity = new ProgressBar { Style = (Style)app.FindResource("ActivityBar"), Width = 200 };
        var panel = new StackPanel();
        panel.Children.Add(combo);
        panel.Children.Add(activity);
        window.Content = panel;
        var notifications = 0;
        PropertyChangedEventHandler counted = (_, e) =>
        {
            if (e.PropertyName == nameof(MotionPolicy.AnimationsEnabled)) notifications++;
        };
        MotionPolicy.Current.PropertyChanged += counted;
        try
        {
            window.Show();
            Pump(window);
            var popup = (Popup)combo.Template.FindName("PART_Popup", combo);
            var bar = (Rectangle)activity.Template.FindName("Bar", activity);

            MotionPolicy.Apply(resources, animationsEnabled: false);
            Pump(window);
            RequireMotionOff(resources, popup, bar, "with Windows animation effects off");

            MotionPolicy.Apply(resources, animationsEnabled: true);
            Pump(window);
            Require(MotionPolicy.Current.AnimationsEnabled, "the policy should report animations on");
            Require(TimeOf(resources, "MotionDurationNone") == TimeSpan.Zero &&
                TimeOf(resources, "MotionDurationFast") == TimeSpan.FromMilliseconds(83) &&
                TimeOf(resources, "MotionDurationNormal") == TimeSpan.FromMilliseconds(150),
                "motion durations should be 0, 83 and 150 ms with animation effects on");
            RequireStillPopups(resources, popup, "with animation effects on");
            Require(bar.Visibility == Visibility.Visible && IsSliding(bar), "the activity bar should move with animation effects on");

            MotionPolicy.Apply(resources, animationsEnabled: false);
            Pump(window);
            RequireMotionOff(resources, popup, bar, "after animation effects are turned off while the activity bar runs");
            Require(notifications >= 2, "turning animation effects on and off should notify bound templates");

            ThemeManager.Apply("Dark");
            Require(MotionPolicy.Current.AnimationsEnabled == SystemParameters.ClientAreaAnimation,
                "applying a theme should follow the current Windows animation setting");
        }
        finally
        {
            MotionPolicy.Current.PropertyChanged -= counted;
            window.Close();
            ThemeManager.Apply("System");
        }
    }

    /// <summary>
    /// A real SessionView: busy with effects off, effects on without another snapshot, off mid-run, and leaving busy.
    /// The bar stays in the toolbar row, above the remote desktop area.
    /// </summary>
    public static void SessionActivity()
    {
        var resources = Application.Current.Resources;
        var view = new SessionView();
        var window = Place(new Window { Style = (Style)Application.Current.FindResource("AppWindowStyle"), Width = 900, Height = 500, Content = view });
        var activity = (ProgressBar)view.FindName("ActivityBar");
        var identity = SessionIdentity.Capture(new ConnectionProfile { Name = "Motion profile", Host = "motion.example.invalid" });
        var connecting = new RdpSessionSnapshot(1, RdpSessionState.Connecting, RdpEndReason.None, "Connecting…", null, identity);
        try
        {
            MotionPolicy.Apply(resources, animationsEnabled: false);
            window.Show();
            view.Apply(connecting);
            Pump(window);
            activity.ApplyTemplate();
            var bar = (Rectangle)activity.Template.FindName("Bar", activity);
            Require(activity.Visibility == Visibility.Visible && activity.IsVisible,
                "a busy session should keep the named activity bar in the toolbar with animation effects off");
            Require(bar.Visibility == Visibility.Collapsed && !IsSliding(bar), "with animation effects off the busy indicator must not show or move");

            MotionPolicy.Apply(resources, animationsEnabled: true);
            Pump(window);
            Require(bar.Visibility == Visibility.Visible && IsSliding(bar), "turning animation effects on should start the indicator without another snapshot");

            var host = (FrameworkElement)view.FindName("HostContainer");
            var barBounds = activity.TransformToAncestor(view).TransformBounds(new Rect(activity.RenderSize));
            var sessionBounds = host.TransformToAncestor(view).TransformBounds(new Rect(host.RenderSize));
            Require(Grid.GetRow(activity) == 0 && Grid.GetRow(host) == 1 && barBounds.Height > 0 && barBounds.Bottom <= sessionBounds.Top + 0.5,
                $"the activity bar ({barBounds}) must stay in the toolbar row, above the remote desktop area ({sessionBounds})");

            MotionPolicy.Apply(resources, animationsEnabled: false);
            Pump(window);
            Require(activity.IsVisible && bar.Visibility == Visibility.Collapsed && !IsSliding(bar),
                "turning animation effects off mid-run should stop and hide the indicator");

            MotionPolicy.Apply(resources, animationsEnabled: true);
            Pump(window);
            Require(IsSliding(bar), "turning animation effects back on should restart the indicator");
            view.Apply(connecting with { Sequence = 2, State = RdpSessionState.Connected, Message = "Connected" });
            Pump(window);
            Require(activity.Visibility == Visibility.Collapsed && !IsSliding(bar), "leaving the busy state should hide and stop the indicator");
        }
        finally
        {
            window.Close();
            ThemeManager.Apply("System");
        }
    }

    private static void RequireMotionOff(ResourceDictionary resources, Popup popup, Rectangle bar, string when)
    {
        Require(!MotionPolicy.Current.AnimationsEnabled, $"the policy should report animations off {when}");
        foreach (var key in new[] { "MotionDurationNone", "MotionDurationFast", "MotionDurationNormal" })
        {
            Require(TimeOf(resources, key) == TimeSpan.Zero, $"{key} should be zero {when}");
        }
        RequireStillPopups(resources, popup, when);
        Require(bar.Visibility == Visibility.Collapsed && !IsSliding(bar), $"the activity bar should stop and hide {when}");
    }

    /// <summary>Drop-downs, menus and tooltips can open over a connected session, so they never animate.</summary>
    private static void RequireStillPopups(ResourceDictionary resources, Popup popup, string when)
    {
        Require(popup.PopupAnimation == PopupAnimation.None, $"drop-downs should not animate {when}");
        foreach (var key in new ResourceKey[]
            { SystemParameters.MenuPopupAnimationKey, SystemParameters.ToolTipPopupAnimationKey, SystemParameters.ComboBoxPopupAnimationKey })
        {
            Require(resources[key] is PopupAnimation.None, $"menus, tooltips and drop-downs should not animate {when}");
        }
    }

    private static TimeSpan TimeOf(ResourceDictionary resources, string key) =>
        resources[key] is Duration { HasTimeSpan: true } duration ? duration.TimeSpan : TimeSpan.MaxValue;

    private static bool IsSliding(Rectangle bar) =>
        bar.OpacityMask?.RelativeTransform is TranslateTransform slide && slide.HasAnimatedProperties;

    private static void RequireBoundary(Control input, IReadOnlyDictionary<string, Color> palette, string name)
    {
        Require(input.IsVisible, $"{name} isn't shown");
        var resting = palette["InputStrokeBrush"];

        // The resting values the template binds to (hover and focus triggers change only the template's Chrome).
        var stroke = ((SolidColorBrush)input.BorderBrush).Color;
        var fill = ((SolidColorBrush)input.Background).Color;
        var surface = SurfaceBehind(input);
        Require(input.BorderThickness.Left >= 1 && stroke == resting && fill == palette["ControlBackground"],
            $"{name}: the resting boundary isn't InputStrokeBrush on ControlBackground");
        Require(Ratio(stroke, fill) >= 3 && Ratio(stroke, surface) >= 3,
            $"{name}: the resting boundary is {Ratio(stroke, fill):0.00}:1 on its fill and {Ratio(stroke, surface):0.00}:1 on the surface around it");

        // The rendered Chrome at rest, wherever the pointer is: hit testing is off for this read only, so the input
        // can't be hovered, and hover is never accepted in place of the resting stroke.
        var window = Window.GetWindow(input)!;
        var hitTestable = input.IsHitTestVisible;
        try
        {
            input.IsHitTestVisible = false;
            System.Windows.Input.Mouse.Synchronize();
            Pump(window);
            var chrome = (Border)input.Template.FindName("Chrome", input);
            Require(!input.IsMouseOver && chrome.BorderThickness.Left >= 1 &&
                chrome.BorderBrush is SolidColorBrush drawn && drawn.Color == resting,
                $"{name}: the rendered resting boundary isn't InputStrokeBrush");

            // The fill actually drawn inside the stroke (keyboard focus may swap ControlBackground for InputFocusBackground).
            Require(chrome.Background is SolidColorBrush { Color.A: 255 } rendered &&
                (rendered.Color == palette["ControlBackground"] || rendered.Color == palette["InputFocusBackground"]),
                $"{name}: the rendered fill isn't an opaque input background");
            var renderedFill = ((SolidColorBrush)chrome.Background).Color;
            Require(Ratio(resting, renderedFill) >= 3 && Ratio(resting, surface) >= 3,
                $"{name}: the rendered boundary is {Ratio(resting, renderedFill):0.00}:1 on its rendered fill and {Ratio(resting, surface):0.00}:1 on the surface around it");
        }
        finally
        {
            input.IsHitTestVisible = hitTestable;
            System.Windows.Input.Mouse.Synchronize();
        }
    }

    private static Color SurfaceBehind(DependencyObject element)
    {
        for (var current = VisualTreeHelper.GetParent(element); current is not null; current = VisualTreeHelper.GetParent(current))
        {
            var brush = current switch
            {
                Border border => border.Background,
                Panel panel => panel.Background,
                Control control => control.Background,
                _ => null
            };
            if (brush is SolidColorBrush { Color.A: 255 } solid) return solid.Color;
        }
        throw new InvalidOperationException("No opaque surface was found behind the input.");
    }

    private static void RequireCodeBuiltRamp(Window window)
    {
        try
        {
            Place(window);
            window.Show();
            Pump(window);
            RequireRamp(window, window.GetType().Name);
        }
        finally
        {
            window.Close();
        }
    }

    private static void RequireRamp(Window window, string name)
    {
        var app = Application.Current;
        var ui = ((FontFamily)app.FindResource("UiFont")).Source;
        var display = ((FontFamily)app.FindResource("DisplayFont")).Source;
        var icons = ((FontFamily)app.FindResource("IconFont")).Source;
        var checkedText = 0;
        foreach (var text in Descendants(window).OfType<TextBlock>())
        {
            if (text is Glyph || text.FontFamily.Source == icons) continue;
            checkedText++;
            var family = text.FontFamily.Source;
            Require(TypeRamp.Contains((text.FontSize, text.FontWeight)) && (family == ui || family == display) &&
                (text.FontSize < 20 || family == display),
                $"{name}: '{(string.IsNullOrEmpty(text.Name) ? text.Text : text.Name)}' is {text.FontSize} px {text.FontWeight} {family}, outside the type ramp");
        }
        Require(checkedText > 0, $"{name}: no text was rendered");
    }

    private static List<string> ColourLiterals(XDocument document, string name)
    {
        var findings = new List<string>();
        foreach (var element in document.Descendants())
        {
            var where = $"{name}:{((IXmlLineInfo)element).LineNumber}";
            if (!element.HasElements && (ColourLiteral.IsMatch(element.Value) ||
                (NamedColours.Contains(element.Value.Trim()) && IsColourElement(element))))
            {
                findings.Add($"{where} <{element.Name.LocalName}>{element.Value.Trim()}");
            }
            foreach (var attribute in element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration))
            {
                var value = attribute.Value.Trim();
                if (ColourLiteral.IsMatch(value) || (NamedColours.Contains(value) && IsColourProperty(element, attribute)))
                {
                    findings.Add($"{where} {attribute.Name.LocalName}=\"{value}\"");
                }
            }
        }
        return findings;
    }

    private static string Member(string name) => name[(name.LastIndexOf('.') + 1)..];

    private static bool IsColourProperty(XElement element, XAttribute attribute)
    {
        if (ColourProperties.Contains(Member(attribute.Name.LocalName))) return true;
        return attribute.Name.LocalName == "Value" && element.Attribute("Property") is { } property &&
            ColourProperties.Contains(Member(property.Value));
    }

    /// <summary>
    /// Colour objects (&lt;Color&gt;, &lt;SolidColorBrush&gt;), colour property elements such as
    /// &lt;Border.Background&gt;, and &lt;Setter.Value&gt; under a Setter for a colour property.
    /// </summary>
    private static bool IsColourElement(XElement element)
    {
        var name = element.Name.LocalName;
        if (name is "Color" or "SolidColorBrush") return true;
        if (!name.Contains('.')) return false;
        var member = Member(name);
        if (ColourProperties.Contains(member)) return true;
        return member == "Value" && element.Parent?.Attribute("Property") is { } property &&
            ColourProperties.Contains(Member(property.Value));
    }

    /// <summary>Source files of the pages compiled into the RDCM assembly (BAML), plus App.xaml. Nothing ignored or generated is included.</summary>
    private static HashSet<string> ApplicationXaml(string root)
    {
        var assembly = typeof(ThemeManager).Assembly;
        using var stream = assembly.GetManifestResourceStream($"{assembly.GetName().Name}.g.resources")
            ?? throw new InvalidOperationException("The RDPlex assembly has no compiled XAML resources.");
        using var reader = new ResourceReader(stream);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = reader.GetEnumerator();
        while (entries.MoveNext())
        {
            if (entries.Key is not string key || !key.EndsWith(".baml", StringComparison.OrdinalIgnoreCase)) continue;
            var relative = Uri.UnescapeDataString(key[..^".baml".Length]).Replace('/', Path.DirectorySeparatorChar) + ".xaml";
            var source = Path.GetFullPath(Path.Combine(root, relative));
            Require(File.Exists(source), $"compiled page {key} has no source file in the repository");
            files.Add(source);
        }
        var application = Path.GetFullPath(Path.Combine(root, "App.xaml"));
        if (File.Exists(application)) files.Add(application);
        return files;
    }

    private static IReadOnlyDictionary<string, Color> ActivePalette(string theme) =>
        ThemeManager.GetPalette(SystemParameters.HighContrast ? "HighContrast" : theme);

    private static void RequireContrast(IReadOnlyDictionary<string, Color> palette, string foreground, string background, double minimum, string theme)
    {
        var ratio = Ratio(palette[foreground], palette[background]);
        Require(ratio >= minimum, $"{theme}: {foreground} on {background} is {ratio:0.00}:1, below {minimum}:1");
    }

    /// <summary>WCAG 2.2 contrast ratio.</summary>
    internal static double Ratio(Color first, Color second)
    {
        static double Channel(byte value)
        {
            var srgb = value / 255.0;
            return srgb <= 0.04045 ? srgb / 12.92 : Math.Pow((srgb + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Color colour) => 0.2126 * Channel(colour.R) + 0.7152 * Channel(colour.G) + 0.0722 * Channel(colour.B);
        var (a, b) = (Luminance(first), Luminance(second));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static T Place<T>(T window) where T : Window
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = SystemParameters.VirtualScreenLeft - 2000;
        window.Top = SystemParameters.VirtualScreenTop - 2000;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        return window;
    }

    private static void Pump(Window window)
    {
        window.UpdateLayout();
        window.Dispatcher.Invoke(static () => { }, DispatcherPriority.Background);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    /// <summary>The application's source folder, src/RDPlex beside RDPlex.sln above the test runner.</summary>
    private static string SourceFolder()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var source = Path.Combine(directory.FullName, "src", "RDPlex");
            if (File.Exists(Path.Combine(directory.FullName, "RDPlex.sln")) &&
                File.Exists(Path.Combine(source, "Themes", "Colors.xaml")))
            {
                return source;
            }
        }
        throw new InvalidOperationException("The source folder (src/RDPlex beside RDPlex.sln) wasn't found above the test runner.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
