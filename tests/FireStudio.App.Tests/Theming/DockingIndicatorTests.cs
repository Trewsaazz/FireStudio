using System.Windows;
using System.Windows.Controls;
using AvalonDock.Controls;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;
using Xunit;

namespace FireStudio.App.Tests.Theming;

public sealed class DockingIndicatorTests
{
    // Every part AvalonDock's OverlayWindow looks up in its template (OverlayWindow.OnApplyTemplate).
    private static readonly string[] RequiredParts =
    [
        "PART_DropTargetsContainer", "PART_PreviewBox",
        "PART_DockingManagerDropTargets", "PART_AnchorablePaneDropTargets", "PART_DocumentPaneDropTargets", "PART_DocumentPaneFullDropTargets",
        "PART_DockingManagerDropTargetLeft", "PART_DockingManagerDropTargetRight", "PART_DockingManagerDropTargetTop", "PART_DockingManagerDropTargetBottom",
        "PART_AnchorablePaneDropTargetLeft", "PART_AnchorablePaneDropTargetRight", "PART_AnchorablePaneDropTargetTop",
        "PART_AnchorablePaneDropTargetBottom", "PART_AnchorablePaneDropTargetInto",
        "PART_DocumentPaneDropTargetLeft", "PART_DocumentPaneDropTargetRight", "PART_DocumentPaneDropTargetTop",
        "PART_DocumentPaneDropTargetBottom", "PART_DocumentPaneDropTargetInto",
        "PART_DocumentPaneDropTargetLeftAsAnchorablePane", "PART_DocumentPaneDropTargetRightAsAnchorablePane",
        "PART_DocumentPaneDropTargetTopAsAnchorablePane", "PART_DocumentPaneDropTargetBottomAsAnchorablePane",
        "PART_DocumentPaneFullDropTargetLeft", "PART_DocumentPaneFullDropTargetRight", "PART_DocumentPaneFullDropTargetTop",
        "PART_DocumentPaneFullDropTargetBottom", "PART_DocumentPaneFullDropTargetInto",
    ];

    [Fact]
    public void OverlayWindowTemplate_KeepsEveryPartAndUsesOurRoundedGlyphs() => Sta.Run(() =>
    {
        var dict = DockTheme.Create(AppTheme.Forge, ThemePalettes.Load(AppTheme.Forge)).ThemeResourceDictionary;

        var style = Assert.IsType<Style>(dict[typeof(OverlayWindow)]);
        var template = Assert.IsType<ControlTemplate>(Assert.Single(style.Setters.OfType<Setter>(), s => s.Property == Control.TemplateProperty).Value);
        var root = Assert.IsAssignableFrom<DependencyObject>(template.LoadContent());

        var names = Descendants(root).OfType<FrameworkElement>().Where(e => !string.IsNullOrEmpty(e.Name)).Select(e => e.Name).ToHashSet();
        var missing = RequiredParts.Where(part => !names.Contains(part)).ToList();
        Assert.True(missing.Count == 0, "Missing template parts: " + string.Join(", ", missing));

        // The buttons are our rounded cards (a Border drawn with a glyph canvas), not the VS2013 boxes and arrows.
        foreach (var key in new[] { "DockAnchorableLeft", "DockDocumentTop", "DockDocumentAsAnchorableRight", "DockDocumentInside" })
        {
            var glyph = Assert.IsType<Viewbox>(dict[key]);
            var card = Assert.IsType<Border>(glyph.Child);
            Assert.Equal(new CornerRadius(8), card.CornerRadius);
            Assert.IsType<Canvas>(card.Child);
        }
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var nested in Descendants(child))
                yield return nested;
    }
}
