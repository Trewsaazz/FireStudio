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
    public void ExpressionIndexEditor_RendersWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        var session = new FakeSession().WithObjects(DatabaseObjectType.Table, "EMPLOYEE");
        session.Definitions["EMPLOYEE"] = new TableDefinition
        {
            Name = "EMPLOYEE", Description = string.Empty, PrimaryKeyName = string.Empty, PrimaryKey = [],
            Columns = [new FireStudio.Bridge.ColumnDefinition { Name = "LAST_NAME", DataType = "VARCHAR(20)" }],
        };
        var editor = new IndexEditorViewModel(new ActiveConnection(session, null), "employee.fdb", name: null);
        editor.LoadAsync().GetAwaiter().GetResult();
        editor.NewName = "employee_by_name";
        editor.Table = "EMPLOYEE";
        editor.OnExpression = true;
        editor.Expression = "upper(last_name)";

        Render(editor, theme, "index-expression");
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

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void TableEditor_RendersWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        var session = new FakeSession();
        session.Definitions["CUSTOMER"] = new TableDefinition
        {
            Name = "CUSTOMER", Description = string.Empty, PrimaryKeyName = "PK_CUSTOMER", PrimaryKey = ["CUST_NO"],
            Columns =
            [
                new FireStudio.Bridge.ColumnDefinition { Name = "CUST_NO", DataType = "INTEGER", NotNull = true },
                new FireStudio.Bridge.ColumnDefinition
                {
                    Name = "CUSTOMER", DataType = "VARCHAR(25)", NotNull = true, Collation = "UNICODE_CI", Description = "Who buys",
                },
                new FireStudio.Bridge.ColumnDefinition { Name = "COUNTRY", DataType = "VARCHAR(15)", Domain = "COUNTRYNAME" },
                new FireStudio.Bridge.ColumnDefinition { Name = "ON_HOLD", DataType = "CHAR(1)", DefaultValue = "NULL" },
                new FireStudio.Bridge.ColumnDefinition { Name = "LABEL", DataType = "VARCHAR(60)", ComputedBy = "customer || ' (' || country || ')'" },
            ],
            Checks = [new CheckConstraint { Name = "INTEG_61", Condition = "on_hold is null or on_hold = '*'" }],
            UniqueKeys = [new UniqueConstraint { Name = "UQ_CUSTOMER", Columns = ["CUSTOMER", "COUNTRY"] }],
            ForeignKeys =
            [
                new ForeignKeyConstraint
                {
                    Name = "INTEG_60", Columns = ["COUNTRY"], ReferencedTable = "COUNTRY", ReferencedColumns = ["COUNTRY"],
                    OnUpdate = "CASCADE", OnDelete = "NO ACTION",
                },
            ],
        };
        session.WithObjects(DatabaseObjectType.Table, "COUNTRY", "CUSTOMER");
        var editor = new TableEditorViewModel(new ActiveConnection(session, null), "employee.fdb", "CUSTOMER");
        editor.LoadAsync().GetAwaiter().GetResult();
        editor.AddColumnCommand.Execute(null);
        editor.Columns[^1].Name = "phone_no";
        editor.Columns[^1].DataType = "varchar(20)";
        editor.Columns[^1].Description = "With the country code";
        editor.ForeignKeys[0].OnDelete = "SET NULL";

        // Tall enough to show the column details and every constraint section.
        Render(editor, theme, "table", height: 1180);
    });

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void ProcedureEditor_RendersWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        var session = new FakeSession();
        session.Definitions["CUSTOMER_TOTAL"] = new ProcedureDefinition
        {
            Name = "CUSTOMER_TOTAL",
            Description = "Computes customer total",
            Inputs = [new ProcedureParameter { Name = "CUSTOMER_ID", DataType = "INTEGER" }],
            Outputs = [new ProcedureParameter { Name = "TOTAL", DataType = "NUMERIC(18,2)" }],
            Source = "begin\n    select coalesce(sum(amount), 0) from orders where customer_id = :customer_id into :total;\n    suspend;\nend",
            EngineName = string.Empty,
            Entrypoint = string.Empty,
            SqlSecurity = string.Empty,
        };
        var editor = new ProcedureEditorViewModel(new ActiveConnection(session, null), "employee.fdb", "CUSTOMER_TOTAL");
        editor.LoadAsync().GetAwaiter().GetResult();
        editor.Body += "\n/* edited */";

        Render(editor, theme, "procedure", height: 700);
    });

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void TriggerEditor_RendersWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        var session = new FakeSession();
        session.Definitions["ORDERS_BI"] = new TriggerDefinition
        {
            Name = "ORDERS_BI",
            Description = string.Empty,
            Kind = TriggerKind.Dml,
            Table = "ORDERS",
            Timing = TriggerTiming.Before,
            OnInsert = true,
            OnUpdate = false,
            OnDelete = false,
            DatabaseEvent = string.Empty,
            DdlEvents = string.Empty,
            Active = true,
            Position = 0,
            Source = "begin\n    if (new.id is null) then\n        new.id = next value for seq_order;\nend",
            EngineName = string.Empty,
            Entrypoint = string.Empty,
            SqlSecurity = string.Empty,
            IsSystem = false,
        };
        var editor = new TriggerEditorViewModel(new ActiveConnection(session, null), "employee.fdb", "ORDERS_BI");
        editor.LoadAsync().GetAwaiter().GetResult();
        editor.PositionText = "5";

        Render(editor, theme, "trigger", height: 700);
    });

    private static void Render(ObjectEditorViewModel editor, AppTheme theme, string kind, double height = 620)
    {
        using var errors = new BindingErrors();
        var view = new ObjectEditorView { Width = 900, Height = height };
        var panel = new Border { Child = view };
        panel.SetResourceReference(Border.BackgroundProperty, "Brush.Surface.Panel");
        panel.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "Font.UI");
        panel.SetResourceReference(System.Windows.Documents.TextElement.FontSizeProperty, "FontSize.Body");
        panel.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.Text.Primary");
        ControlGalleryTests.ApplyTheme(panel.Resources, theme);
        view.DataContext = editor;

        ControlGalleryTests.Save(panel, $"{theme}-editor-{kind}.png");

        // The DDL preview is a framed card under a splitter with a visible grip (docs/theme.md, section 9).
        PaneAssert.IsFramedCard((Border)view.FindName("DdlPane"));
        PaneAssert.HasAVisibleGrip((System.Windows.Controls.GridSplitter)view.FindName("DdlSplitter"));
        PaneAssert.IsInside((Border)view.FindName("DdlPane"), view, left: 16, right: 16, bottom: 12);

        Assert.Empty(errors.Messages);
    }
}
