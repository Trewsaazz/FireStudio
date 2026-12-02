using System.Windows;
using System.Windows.Controls;
using FireStudio.App.Connections;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.ObjectEditor;

// Builds the real editor view for an edited generator in each theme. Fails on binding errors; the
// images go to gallery/<theme>-editor-generator.png for review.
public class ObjectEditorRenderTests
{
    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void GeneratorEditor_RendersWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var session = new FakeSession();
        session.Definitions["ORDER_NUMBERS"] = new GeneratorDefinition
        {
            Name = "ORDER_NUMBERS", Description = "Order numbers", CurrentValue = 1042, InitialValue = 1, Increment = 1,
        };
        var editor = new GeneratorEditorViewModel(new ActiveConnection(session, null), "employee.fdb", "ORDER_NUMBERS");
        editor.LoadAsync().GetAwaiter().GetResult(); // The fake completes synchronously.
        editor.CurrentValue = 2000;
        editor.Increment = 10;

        var view = new ObjectEditorView { Width = 900, Height = 620 };
        var panel = new Border { Child = view };
        panel.SetResourceReference(Border.BackgroundProperty, "Brush.Surface.Panel");
        panel.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "Font.UI");
        panel.SetResourceReference(System.Windows.Documents.TextElement.FontSizeProperty, "FontSize.Body");
        panel.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.Text.Primary");
        ControlGalleryTests.ApplyTheme(panel.Resources, theme);
        view.DataContext = editor;

        ControlGalleryTests.Save(panel, $"{theme}-editor-generator.png");

        Assert.Empty(errors.Messages);
    });
}
