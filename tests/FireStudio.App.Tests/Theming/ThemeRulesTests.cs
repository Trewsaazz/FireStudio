using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Xml;
using System.Xml.Linq;

namespace FireStudio.App.Tests.Theming;

// Keeps the look in one place. Views and code outside src/FireStudio.App/Theming must take colours and
// fonts from the theme, so the visual redesign (and light/dark switching) reaches every screen.
// These read the source files, so a rule broken anywhere fails here with the file and line.
public partial class ThemeRulesTests
{
    private static readonly string AppDirectory = Path.Combine(FindRepositoryRoot(), "src", "FireStudio.App");
    private static readonly string ThemeDirectory = Path.Combine(AppDirectory, "Theming");

    // Properties that take a colour: Foreground, Background, BorderBrush, Fill, Stroke, Color and
    // anything ending in Brush (VerticalGridLinesBrush, CaretBrush, ...).
    private static bool IsColourProperty(string name) =>
        Last(name) is var n && (n.EndsWith("Foreground") || n.EndsWith("Background") || n.EndsWith("Brush")
            || n is "Fill" or "Stroke" or "Color");

    private static bool IsFontProperty(string name) => Last(name) is "FontFamily" or "FontSize" or "FontWeight";

    // "TextElement.Foreground" -> "Foreground".
    private static string Last(string name) => name[(name.LastIndexOf('.') + 1)..];

    private static bool IsMarkupExtension(string value) => value.TrimStart().StartsWith('{');

    [Fact]
    public void Views_UseNoColourLiterals() =>
        AssertNoViolations(PropertyLiterals(IsColourProperty));

    [Fact]
    public void Views_UseNoFontLiterals() =>
        AssertNoViolations(PropertyLiterals(IsFontProperty));

    [Fact]
    public void Views_UseNoSpacingLiteralsExceptZero()
    {
        var violations =
            from file in SourceFiles("*.xaml")
            where IsUnder(file, "Features") || IsUnder(file, "Shell") || Relative(file) == "MainWindow.xaml"
            from element in Load(file).Descendants()
            from violation in ElementLiterals(element, IsSpacingProperty, IsNonZeroLiteral)
                .Concat(SpacingPropertyElementLiterals(element))
            select $"{Relative(file)}({Line(element)}): {violation}";

        AssertNoViolations(violations);
    }

    [Fact]
    public void Code_UsesNoColourOrFontLiterals()
    {
        var violations =
            from file in SourceFiles("*.cs")
            from line in File.ReadLines(file).Select((text, index) => (text, number: index + 1))
            where CodeLiteral().IsMatch(line.text) && !line.text.TrimStart().StartsWith("//")
            select $"{Relative(file)}({line.number}): {line.text.Trim()}";

        AssertNoViolations(violations);
    }

    // DynamicResource never fails: a mistyped key just leaves the default look. This catches it.
    [Fact]
    public void Views_UseOnlyResourceKeysThatExist()
    {
        var themeKeys = SourceFiles("*.xaml", includeTheme: true)
            .Where(file => file.StartsWith(ThemeDirectory, StringComparison.OrdinalIgnoreCase))
            .SelectMany(KeysDefinedIn)
            .ToHashSet();

        var violations =
            from file in SourceFiles("*.xaml").Concat(SourceFiles("*.cs"))
            let localKeys = file.EndsWith(".xaml") ? KeysDefinedIn(file).ToHashSet() : []
            from line in File.ReadLines(file).Select((text, index) => (text, number: index + 1))
            from Match match in ResourceReference().Matches(line.text)
            let key = match.Groups["key"].Value
            where !themeKeys.Contains(key) && !localKeys.Contains(key)
            select $"{Relative(file)}({line.number}): unknown resource key '{key}'";

        AssertNoViolations(violations);
    }

    // Every file in Palettes/ is a theme, defines the same keys as the others, and is generated from
    // design-tokens.json (edit that, run eng/generate-tokens.ps1).
    [Fact]
    public void Palettes_DefineTheSameKeys_AndAreGenerated()
    {
        var files = Directory.GetFiles(Path.Combine(ThemeDirectory, "Palettes"), "*.xaml");
        Assert.True(files.Length >= 2);

        var expected = KeysDefinedIn(files[0]).ToHashSet();
        foreach (var file in files)
        {
            var keys = KeysDefinedIn(file).ToHashSet();
            Assert.True(expected.SetEquals(keys),
                $"{Path.GetFileName(file)} differs from {Path.GetFileName(files[0])}: missing {string.Join(", ", expected.Except(keys))}; extra {string.Join(", ", keys.Except(expected))}");
            Assert.Contains("GENERATED from Theming/design-tokens.json", File.ReadAllText(file));
        }

        Assert.Contains("GENERATED from Theming/design-tokens.json", File.ReadAllText(Path.Combine(ThemeDirectory, "Metrics.xaml")));
    }

    // Brush.Accent is the accent as a fill. A thin mark (a tab line, a focus border, a progress bar) uses
    // Brush.Accent.Indicator, which is the accent itself unless it is too faint on the surfaces, and text uses
    // Brush.Accent.Text. A border or stroke may be Brush.Accent only as the edge of an accent fill: the line
    // before or after it sets the same element's Background or Fill to Brush.Accent (a checked box, a toggle).
    [Fact]
    public void Accent_IsOnlyUsedAsAFill_MarksUseTheIndicator()
    {
        var mark = new Regex(@"(BorderBrush|Stroke|Foreground|Color)\s*=\s*""\{DynamicResource Brush\.Accent\}""|Property=""(BorderBrush|Stroke|Foreground)""\s+Value=""\{DynamicResource Brush\.Accent\}""");
        var fill = new Regex(@"Property=""(Background|Fill)""\s+Value=""\{DynamicResource Brush\.Accent\}""");

        var violations =
            from file in SourceFiles("*.xaml", includeTheme: true)
            where !file.Contains($"{Path.DirectorySeparatorChar}Palettes{Path.DirectorySeparatorChar}")
            let lines = File.ReadAllLines(file)
            from index in Enumerable.Range(0, lines.Length)
            where mark.IsMatch(lines[index])
            where !((index > 0 && fill.IsMatch(lines[index - 1])) || (index + 1 < lines.Length && fill.IsMatch(lines[index + 1])))
            select $"{Relative(file)}({index + 1}): use Brush.Accent.Indicator for a mark";

        AssertNoViolations(violations);
    }

    // A view's own implicit or keyed style for a control replaces the theme's base style unless
    // it is based on it, which would silently drop that control out of the redesign.
    [Fact]
    public void Views_BaseControlStylesOnTheThemeStyle()
    {
        var violations =
            from file in SourceFiles("*.xaml")
            from style in Load(file).Descendants().Where(e => e.Name.LocalName == "Style")
            let targetType = TargetTypeOf(style)
            where targetType is not null && typeof(Control).IsAssignableFrom(targetType)
                && style.Attribute("BasedOn") is null
            select $"{Relative(file)}({Line(style)}): Style for {targetType.Name} needs BasedOn=\"{{StaticResource {{x:Type {targetType.Name}}}}}\"";

        AssertNoViolations(violations);
    }

    // Windows' standard title bar stays light in a dark theme (known-bugs #9). Window.Dialog draws the
    // title bar in the palette, so every window but the main one, which draws its own, must use it.
    [Fact]
    public void Windows_ExceptTheMainOne_UseTheDialogStyle()
    {
        var violations =
            from file in SourceFiles("*.xaml")
            where Path.GetFileName(file) != "MainWindow.xaml"
            let root = Load(file).Root!
            where root.Name.LocalName == "Window"
                && root.Attribute("Style")?.Value != "{DynamicResource Window.Dialog}"
            select $"{Relative(file)}({Line(root)}): a window needs Style=\"{{DynamicResource Window.Dialog}}\" for the themed title bar";

        AssertNoViolations(violations);
    }

    // Known bug #5: a splitter that cannot be seen leaves an area with no visible edge. Every splitter
    // in a view uses GridSplitter.Pane, whose handle is always drawn, and sets which way it resizes.
    [Fact]
    public void GridSplitters_InViews_UseThePaneStyle()
    {
        var violations =
            from file in SourceFiles("*.xaml")
            from splitter in Load(file).Descendants().Where(e => e.Name.LocalName == "GridSplitter")
            let style = splitter.Attribute("Style")?.Value
            let direction = splitter.Attribute("ResizeDirection")?.Value
            where style != "{DynamicResource GridSplitter.Pane}" || direction is not ("Rows" or "Columns")
            select $"{Relative(file)}({Line(splitter)}): a GridSplitter needs Style=\"{{DynamicResource GridSplitter.Pane}}\" and ResizeDirection=\"Rows\" or \"Columns\"";

        AssertNoViolations(violations);
    }

    // Known bug #10: WPF scales a corner radius larger than the element down to an ellipse's arc, so a
    // wide, short border with Radius.Pill is drawn as a lens, not a pill. The app has no pills (docs/theme.md,
    // section 6): chips, toggles and buttons use Radius.Control. Radius.Pill stays a token for the website.
    [Fact]
    public void Xaml_UsesNoPillRadius()
    {
        var violations =
            from file in SourceFiles("*.xaml", includeTheme: true)
            from line in File.ReadLines(file).Select((text, index) => (text, number: index + 1))
            from Match match in ResourceReference().Matches(line.text)
            where match.Groups["key"].Value == "Radius.Pill"
            select $"{Relative(file)}({line.number}): Radius.Pill draws a wide, short border as an ellipse; use Radius.Control (or Radius.Small)";

        var list = violations.ToList();
        Assert.True(list.Count == 0, string.Join(Environment.NewLine, list));
    }

    // Setting MarkerCornerRadius in an implicit SearchPanel style crashes AvalonEdit during
    // SearchPanel.Install before its internal renderer is constructed.
    [Fact]
    public void SearchPanelStyle_DoesNotSetMarkerCornerRadius()
    {
        var sqlEditorStyle = Path.Combine(ThemeDirectory, "Controls", "SqlEditor.xaml");
        var searchPanelStyle = Load(sqlEditorStyle)
            .Descendants()
            .Where(e => e.Name.LocalName == "Style" && e.Attribute("TargetType")?.Value == "search:SearchPanel");

        var setters = searchPanelStyle
            .Descendants()
            .Where(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "MarkerCornerRadius");

        Assert.Empty(setters);
    }

    // Attribute and Setter values for the matching properties that are literals instead of
    // resource references.
    private static IEnumerable<string> PropertyLiterals(Func<string, bool> isProperty) =>
        from file in SourceFiles("*.xaml")
        from element in Load(file).Descendants()
        from violation in ElementLiterals(element, isProperty)
        select $"{Relative(file)}({Line(element)}): {violation}";

    private static IEnumerable<string> ElementLiterals(
        XElement element, Func<string, bool> isProperty, Func<string, bool>? isLiteral = null)
    {
        isLiteral ??= value => !IsMarkupExtension(value);
        foreach (var attribute in element.Attributes())
        {
            if (!attribute.IsNamespaceDeclaration && isProperty(attribute.Name.LocalName) && isLiteral(attribute.Value))
                yield return $"{attribute.Name.LocalName}=\"{attribute.Value}\"";
        }

        if (element.Name.LocalName == "Setter"
            && element.Attribute("Property")?.Value is { } property && isProperty(property)
            && element.Attribute("Value")?.Value is { } value && isLiteral(value))
        {
            yield return $"Setter {property} = \"{value}\"";
        }
    }

    private static bool IsSpacingProperty(string name) => Last(name) is "Margin" or "Padding";

    private static bool IsNonZeroLiteral(string value)
    {
        var trimmed = value.Trim();
        return trimmed.StartsWith("{}", StringComparison.Ordinal)
            ? trimmed[2..].Trim() != "0"
            : trimmed != "0" && !IsMarkupExtension(trimmed);
    }

    private static IEnumerable<string> SpacingPropertyElementLiterals(XElement element)
    {
        var name = element.Name.LocalName;
        var property = name == "Setter.Value" && element.Parent?.Name.LocalName == "Setter"
            ? element.Parent.Attribute("Property")?.Value
            : name.Contains('.') ? name : null;
        if (property is null || !IsSpacingProperty(property))
            yield break;

        if (!element.HasElements && IsNonZeroLiteral(element.Value))
            yield return $"{property}=\"{element.Value.Trim()}\"";

        foreach (var thickness in element.Elements().Where(child => child.Name.LocalName == "Thickness"))
        {
            if (thickness.HasElements || thickness.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration)
                || IsNonZeroLiteral(thickness.Value))
                yield return $"{property}={thickness.ToString(SaveOptions.DisableFormatting)}";
        }
    }

    // The type a Style targets, if it is a WPF control written without a namespace prefix.
    private static Type? TargetTypeOf(XElement style)
    {
        var name = style.Attribute("TargetType")?.Value;
        if (name is null)
            return null;

        name = name.Replace("{x:Type", "").Trim(' ', '{', '}');
        return name.Contains(':') ? null : typeof(Control).Assembly.GetType($"System.Windows.Controls.{name}");
    }

    private static IEnumerable<string> KeysDefinedIn(string file) =>
        Load(file).Descendants()
            .Select(e => e.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value)
            .OfType<string>();

    private static IEnumerable<string> SourceFiles(string pattern, bool includeTheme = false) =>
        Directory.EnumerateFiles(AppDirectory, pattern, SearchOption.AllDirectories)
            .Where(file => !IsUnder(file, "bin") && !IsUnder(file, "obj"))
            .Where(file => includeTheme || !file.StartsWith(ThemeDirectory, StringComparison.OrdinalIgnoreCase));

    private static bool IsUnder(string file, string folder) =>
        Path.GetRelativePath(AppDirectory, file).StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static XDocument Load(string file) => XDocument.Load(file, LoadOptions.SetLineInfo);

    private static int Line(XElement element) => ((IXmlLineInfo)element).LineNumber;

    private static string Relative(string file) => Path.GetRelativePath(AppDirectory, file);

    private static void AssertNoViolations(IEnumerable<string> violations)
    {
        var list = violations.ToList();
        Assert.True(list.Count == 0, "Use the theme's resources instead:" + Environment.NewLine + string.Join(Environment.NewLine, list));
    }

    internal static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "FireStudio.sln")))
                return directory.FullName;
        }

        throw new InvalidOperationException("Could not find FireStudio.sln above " + AppContext.BaseDirectory);
    }

    [GeneratedRegex(@"\bBrushes\.\w|\bColors\.\w|\bColor\.From(Rgb|Argb|ScRgb)\b|new\s+FontFamily\s*\(")]
    private static partial Regex CodeLiteral();

    // {DynamicResource Key}, {StaticResource Key} and DynamicResourceExtension("Key"), for plain keys.
    [GeneratedRegex(@"\{(?:Dynamic|Static)Resource\s+(?<key>[\w.]+)\s*\}|DynamicResourceExtension\(""(?<key>[\w.]+)""\)")]
    private static partial Regex ResourceReference();
}
