using System.IO;
using System.Reflection;
using System.Windows;
using System.Xaml;
using System.Xml.Linq;
using RDCM;

/// <summary>
/// Compiled XAML matches its source. WPF's incremental markup compile skips a page whose source file is older than the
/// last compile, so a page restored with an earlier timestamp keeps generated code (and BAML) from a different version:
/// an extra named element, a handler the code-behind no longer has, or a missing named element. Each root page's
/// x:Name elements must have a compiled field of the right type, each compiled field must still be named in the source,
/// and each event handler named in the source must exist on the class. No windows are opened.
/// </summary>
internal static class CompiledXamlChecks
{
    private const string Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Language = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>Elements whose named content is created per use, so the markup compiler generates no field for it.</summary>
    private static readonly HashSet<string> TemplateScopes =
        ["ControlTemplate", "DataTemplate", "HierarchicalDataTemplate", "ItemsPanelTemplate", "Style", "ResourceDictionary"];

    private const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    /// <summary>Every root page (x:Class) in the repository matches the classes compiled into the RDCM assembly.</summary>
    public static void SourceMatchesCompiledClasses()
    {
        var root = SourceFolder();
        var assembly = typeof(ThemeManager).Assembly;
        var findings = new List<string>();
        var pages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.GetFiles(root, "*.xaml", SearchOption.AllDirectories)
                     .Where(file => !IsBuildOutput(root, file)).Order(StringComparer.OrdinalIgnoreCase))
        {
            var document = XDocument.Load(file);
            if (document.Root?.Attribute(Language + "Class")?.Value is not { } className) continue;
            var name = Path.GetFileName(file);
            if (assembly.GetType(className) is not { } type)
            {
                findings.Add($"{name}: x:Class {className} isn't compiled into RDPlex");
                continue;
            }
            findings.AddRange(Compare(document, type).Select(finding => $"{name}: {finding}"));
            pages.Add(name);
        }
        foreach (var expected in new[] { "MainWindow.xaml", "SettingsDialog.xaml", "TemplateEditorDialog.xaml", "TemplateManagerDialog.xaml" })
            Require(pages.Contains(expected), $"{expected} wasn't compared with its compiled class");
        Require(findings.Count == 0,
            "compiled XAML is out of date with its source (rebuild the page): " + string.Join("; ", findings));
    }

    /// <summary>The comparison reports synthetic stale markup: an extra element and handler, a missing one and a changed type.</summary>
    public static void DetectsStaleMarkup()
    {
        const string stale = $"""
            <Window x:Class="RDCM.SettingsDialog" xmlns="{Presentation}" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <StackPanel>
                <TextBox x:Name="ThemeBox" />
                <CheckBox x:Name="SyntheticConfirmBox" Checked="SyntheticConfirm_Changed" Unchecked="SyntheticConfirm_Changed" />
                <Button x:Name="ShortcutsButton" Click="Shortcuts_Click" AutomationProperties.Name="Synthetic" />
                <ListBox>
                  <ListBox.ItemTemplate>
                    <DataTemplate><TextBlock x:Name="SyntheticTemplatePart" /></DataTemplate>
                  </ListBox.ItemTemplate>
                </ListBox>
              </StackPanel>
            </Window>
            """;
        var findings = Compare(XDocument.Parse(stale), typeof(SettingsDialog));
        Require(findings.Any(f => f.Contains("x:Name SyntheticConfirmBox")), "an element named only in the markup wasn't reported");
        Require(findings.Count(f => f.Contains("SyntheticConfirm_Changed")) == 2, "both missing handlers weren't reported");
        Require(findings.Any(f => f.Contains("x:Name ThemeBox") && f.Contains("SegmentedList")), "a changed element type wasn't reported");
        Require(findings.Any(f => f.Contains("field DensityBox")), "a compiled field missing from the markup wasn't reported");
        Require(!findings.Any(f => f.Contains("ShortcutsButton") || f.Contains("Shortcuts_Click")), "a matching element or handler was reported");
        Require(!findings.Any(f => f.Contains("SyntheticTemplatePart")), "a template part, which has no field, was reported");
        Require(!findings.Any(f => f.Contains("AutomationProperties")), "an attached property was treated as an event");

        var current = XDocument.Load(Path.Combine(SourceFolder(), "Dialogs", "SettingsDialog.xaml"));
        var clean = Compare(current, typeof(SettingsDialog));
        Require(clean.Count == 0, "the current Settings page was reported: " + string.Join("; ", clean));
    }

    internal static List<string> Compare(XDocument document, Type type)
    {
        var context = System.Windows.Markup.XamlReader.GetWpfSchemaContext();
        var findings = new List<string>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        Visit(document.Root ?? throw new InvalidOperationException("The markup has no root element."), false, true);

        foreach (var field in type.GetFields(Declared))
        {
            if (field.IsAssembly && !field.IsInitOnly && typeof(DependencyObject).IsAssignableFrom(field.FieldType) &&
                !names.Contains(field.Name))
            {
                findings.Add($"compiled field {field.Name} has no x:Name in the source");
            }
        }
        return findings;

        void Visit(XElement element, bool inScope, bool isRoot)
        {
            var local = element.Name.LocalName;
            var isPropertyElement = local.Contains('.');
            var scope = inScope ||
                (isPropertyElement ? local.EndsWith(".Resources", StringComparison.Ordinal) : TemplateScopes.Contains(local));
            if (!isPropertyElement && element.Name.Namespace != Language)
            {
                if (Resolve(context, element.Name) is not { } elementType)
                {
                    findings.Add($"element {element.Name} doesn't resolve to a type");
                }
                else
                {
                    if (element.Attribute(Language + "Name")?.Value is { } name)
                    {
                        names.Add(name);
                        if (!isRoot && !scope)
                        {
                            var field = type.GetField(name, Declared);
                            if (field is null) findings.Add($"x:Name {name} has no compiled field");
                            else if (elementType.UnderlyingType is { } elementClass && !field.FieldType.IsAssignableFrom(elementClass))
                                findings.Add($"x:Name {name} is a {elementClass.Name} but compiled as {field.FieldType.Name}");
                        }
                    }
                    foreach (var attribute in element.Attributes())
                    {
                        if (attribute.IsNamespaceDeclaration || attribute.Name.Namespace != XNamespace.None) continue;
                        var member = attribute.Name.LocalName;
                        var isHandler = (local == "EventSetter" && member == "Handler") || IsEvent(context, elementType, member);
                        if (isHandler && !HasMethod(type, attribute.Value))
                            findings.Add($"{local}.{member} handler {attribute.Value} isn't defined on {type.Name}");
                    }
                }
            }
            foreach (var child in element.Elements()) Visit(child, scope, false);
        }
    }

    private static XamlType? Resolve(XamlSchemaContext context, XName name)
    {
        var ns = name.NamespaceName;
        if (ns.StartsWith("clr-namespace:", StringComparison.Ordinal) && !ns.Contains(";assembly=", StringComparison.Ordinal))
            ns += ";assembly=" + typeof(ThemeManager).Assembly.GetName().Name;
        var resolved = context.GetXamlType(new System.Xaml.Schema.XamlTypeName(ns, name.LocalName));
        return resolved is null || resolved.IsUnknown || resolved.UnderlyingType is null ? null : resolved;
    }

    /// <summary>A CLR event of the element, or an attached routed event written Owner.Event in the default namespace.</summary>
    private static bool IsEvent(XamlSchemaContext context, XamlType elementType, string member)
    {
        var dot = member.IndexOf('.');
        if (dot < 0) return elementType.GetMember(member) is { IsEvent: true };
        if (Resolve(context, XName.Get(member[..dot], Presentation))?.UnderlyingType is not { } owner) return false;
        return owner.GetField(member[(dot + 1)..] + "Event", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            ?.FieldType == typeof(RoutedEvent);
    }

    private static bool HasMethod(Type type, string name)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.GetMethods(Declared).Any(method => method.Name == name)) return true;
        }
        return false;
    }

    private static bool IsBuildOutput(string root, string file) =>
        Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar)[0] is "bin" or "obj";

    /// <summary>The application's source folder, src/RDPlex beside RDPlex.sln above the test runner.</summary>
    private static string SourceFolder()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var source = Path.Combine(directory.FullName, "src", "RDPlex");
            if (File.Exists(Path.Combine(directory.FullName, "RDPlex.sln")) &&
                File.Exists(Path.Combine(source, "Dialogs", "SettingsDialog.xaml")))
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
