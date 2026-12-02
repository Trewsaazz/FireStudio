using System.Windows.Controls;
using FireStudio.App.Connections;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.ObjectEditor;

// Builds the real editor view for each kind of object in each theme, with an unapplied change.
// Fails on binding errors; the images go to gallery/<theme>-editor-<kind>.png for review.
public class ObjectEditorRenderTests
{
    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void GeneratorEditor_RendersWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        var session = new FakeSession();
        session.Definitions["ORDER_NUMBERS"] = new GeneratorDefinition
        {
            Name = "ORDER_NUMBERS", Description = "Order numbers", CurrentValue = 1042, InitialValue = 1, Increment = 1,
        };
        var editor = new GeneratorEditorViewModel(new ActiveConnection(session, null), "employee.fdb", "ORDER_NUMBERS");
        editor.LoadAsync().GetAwaiter().GetResult(); // The fake completes synchronously.
        editor.CurrentValue = 2000;
        editor.Increment = 10;

        Render(editor, theme, "generator");
    });

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void ExceptionEditor_RendersWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        var editor = new ExceptionEditorViewModel(new ActiveConnection(new FakeSession(), null), "employee.fdb", name: null);
        editor.LoadAsync().GetAwaiter().GetResult();
        editor.NewName = "out_of_stock";
        editor.Message = "Item @1 is not in stock";

        Render(editor, theme, "exception");
    });

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void DomainEditor_RendersWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        var session = new FakeSession();
        session.Definitions["PRICE"] = new DomainDefinition
        {
            Name = "PRICE", Description = "Money", DataType = "NUMERIC(10,2)", Collation = string.Empty,
            NotNull = false, DefaultValue = "0", Check = "VALUE >= 0",
        };
        var editor = new DomainEditorViewModel(new ActiveConnection(session, null), "employee.fdb", "PRICE");
        editor.LoadAsync().GetAwaiter().GetResult();
        editor.NotNull = true;
        editor.Check = "VALUE > 0";

        Render(editor, theme, "domain");
    });

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void IndexEditor_RendersWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        var session = new FakeSession().WithObjects(DatabaseObjectType.Table, "SALES");
        session.Definitions["SALES"] = new TableDefinition
        {
            Name = "SALES", Description = string.Empty, PrimaryKeyName = string.Empty, PrimaryKey = [],
            Columns = new[] { "PO_NUMBER", "CUST_NO", "ORDER_DATE", "TOTAL_VALUE" }
                .Select(c => new FireStudio.Bridge.ColumnDefinition { Name = c, DataType = "INTEGER" }).ToList(),
        };
        var editor = new IndexEditorViewModel(new ActiveConnection(session, null), "employee.fdb", name: null);
        editor.LoadAsync().GetAwaiter().GetResult();
        editor.NewName = "sales_by_customer";
        editor.Table = "SALES";
        editor.Columns[2].IsSelected = true;
        editor.Columns[1].IsSelected = true;
        editor.Descending = true;

        Render(editor, theme, "index");
    });

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void ViewEditor_RendersWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        var session = new FakeSession();
        session.Definitions["PHONE_LIST"] = new ViewDefinition
        {
            Name = "PHONE_LIST", Description = string.Empty, Columns = ["EMP_NO", "FIRST_NAME", "LAST_NAME", "PHONE_EXT"],
            Source = "SELECT\n    emp_no, first_name, last_name, phone_ext\nFROM employee\nWHERE phone_ext IS NOT NULL",
        };
        var editor = new ViewEditorViewModel(new ActiveConnection(session, null), "employee.fdb", "PHONE_LIST");
        editor.LoadAsync().GetAwaiter().GetResult();
        editor.Select += "\nORDER BY last_name";

        Render(editor, theme, "view");
    });

    private static void Render(ObjectEditorViewModel editor, AppTheme theme, string kind)
    {
        using var errors = new BindingErrors();
        var view = new ObjectEditorView { Width = 900, Height = 620 };
        var panel = new Border { Child = view };
        panel.SetResourceReference(Border.BackgroundProperty, "Brush.Surface.Panel");
        panel.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "Font.UI");
        panel.SetResourceReference(System.Windows.Documents.TextElement.FontSizeProperty, "FontSize.Body");
        panel.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.Text.Primary");
        ControlGalleryTests.ApplyTheme(panel.Resources, theme);
        view.DataContext = editor;

        ControlGalleryTests.Save(panel, $"{theme}-editor-{kind}.png");

        Assert.Empty(errors.Messages);
    }
}
