using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.DatabaseDesigner;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.App.Tests.Snapshots;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.DatabaseDesigner;

[Collection(nameof(MotionSettings))]
public sealed class DatabaseDesignerTests
{
    internal static SchemaOutline Fixture()
    {
        static OutlineRelation Table(string name, string[] primary, params string[] other) => new()
        {
            Name = name, PrimaryKey = primary,
            Columns = primary.Concat(other).Select(column => new OutlineItem { Name = column, DataType = "INTEGER" }).ToArray()
        };
        return new SchemaOutline
        {
            Relations =
            [
                Table("ACCOUNTS", ["ACCOUNT_ID"], "REGION_ID", "MANAGER_ID"),
                Table("INVOICES", ["INVOICE_ID", "YEAR_ID"], "ACCOUNT_ID", "TOTAL", "PAID"),
                Table("INVOICE_LINES", ["LINE_ID"], "INVOICE_ID", "YEAR_ID", "AMOUNT"),
                Table("REGIONS", ["REGION_ID"], "CODE"),
                Table("SETTINGS", ["SETTING_ID"], "FLAGS")
            ],
            Routines = [], Packages = [],
            ForeignKeys =
            [
                new() { Name = "FK_ACCOUNT_REGION", Table = "ACCOUNTS", Columns = ["REGION_ID"],
                    ReferencedTable = "REGIONS", ReferencedColumns = ["REGION_ID"] },
                new() { Name = "FK_ACCOUNT_MANAGER", Table = "ACCOUNTS", Columns = ["MANAGER_ID"],
                    ReferencedTable = "ACCOUNTS", ReferencedColumns = ["ACCOUNT_ID"] },
                new() { Name = "FK_INVOICE_ACCOUNT", Table = "INVOICES", Columns = ["ACCOUNT_ID"],
                    ReferencedTable = "ACCOUNTS", ReferencedColumns = ["ACCOUNT_ID"] },
                new() { Name = "FK_LINE_INVOICE", Table = "INVOICE_LINES", Columns = ["INVOICE_ID", "YEAR_ID"],
                    ReferencedTable = "INVOICES", ReferencedColumns = ["INVOICE_ID", "YEAR_ID"] }
            ]
        };
    }

    [Fact]
    public void ReverseEngineeringKeepsCompositeColumnsAndDistinctSelfReferenceEndpoints()
    {
        var diagram = new SchemaDiagram(Fixture());
        Assert.Equal(5, diagram.Tables.Count);
        Assert.Equal(4, diagram.Relationships.Count);
        Assert.Equal(diagram.Tables.Count, diagram.Tables.Select(table => (table.X, table.Y)).Distinct().Count());
        var loop = Assert.Single(diagram.Relationships, edge => edge.Source == edge.Target);
        Assert.NotEqual(loop.Curve().Start, loop.Curve().End);
        var composite = Assert.Single(diagram.Relationships, edge => edge.Key.Columns.Count > 1);
        Assert.Equal("INVOICE_ID → INVOICE_ID, YEAR_ID → YEAR_ID", composite.Mapping);
        Assert.Null(SchemaDiagram.AddForeignKey(composite.Source, composite.Target, "trial", ["YEAR_ID", "YEAR_ID"]));
    }

    [Fact]
    public async Task ForeignKeyUsesATransactionAndRefreshRetainsDraggedPositions()
    {
        var fake = new FakeSession { Outline = Fixture() };
        var connection = new ActiveConnection(fake, null);
        string? editor = null;
        using var vm = new DatabaseDesignerViewModel(connection, "Invoices", new FakeDialogService(), name => editor = name);
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectedTable = Assert.Single(vm.Diagram!.Tables, table => table.Name == "INVOICE_LINES");
        vm.SelectedTable.X = 182;
        vm.EditTableCommand.Execute(null);
        Assert.Equal("INVOICE_LINES", editor);
        vm.Target = Assert.Single(vm.Diagram.Tables, table => table.Name == "INVOICES");
        vm.ConstraintName = "\"FK \"\"Draft\"\"\"";
        Assert.Equal("alter table \"INVOICE_LINES\" add constraint \"FK \"\"Draft\"\"\" foreign key (\"INVOICE_ID\", \"YEAR_ID\") references \"INVOICES\" (\"INVOICE_ID\", \"YEAR_ID\")", vm.PreviewSql);
        await vm.ApplyRelationshipCommand.ExecuteAsync(null);
        Assert.True(fake.LastTransaction!.Committed);
        Assert.Equal(182, vm.SelectedTable!.X);
        Assert.Empty(vm.Pairs);
    }

    [Fact]
    public async Task RemoveRelationship_OnProduction_AsksSecondProductionConfirmation()
    {
        var fake = new FakeSession { Outline = Fixture() };
        var dialogs = new FakeDialogService();
        using var vm = new DatabaseDesignerViewModel(new ActiveConnection(fake, null, isProduction: true), "Prod", dialogs, _ => { });
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectedTable = Assert.Single(vm.Diagram!.Tables, t => t.Name == "INVOICES");
        vm.SelectedRelationship = Assert.Single(vm.Relationships, r => r.Name == "FK_INVOICE_ACCOUNT");

        dialogs.ConfirmAnswers.Enqueue(true);
        dialogs.ConfirmAnswers.Enqueue(false);
        await vm.RemoveRelationshipCommand.ExecuteAsync(null);

        Assert.Equal(2, dialogs.ConfirmMessages.Count);
        Assert.Equal(FireStudio.App.Resources.Strings.Designer_ProductionRemove, dialogs.ConfirmMessages[1]);
        Assert.Empty(fake.Transactions);

        dialogs.ConfirmMessages.Clear();
        dialogs.ConfirmAnswers.Enqueue(true);
        dialogs.ConfirmAnswers.Enqueue(true);
        await vm.RemoveRelationshipCommand.ExecuteAsync(null);

        Assert.Equal(2, dialogs.ConfirmMessages.Count);
        Assert.True(fake.LastTransaction!.Committed);
    }

    [Theory]
    [InlineData(AppTheme.Forge)]
    [InlineData(AppTheme.Ignition)]
    [Trait("Category", "Snapshots")]
    public void DesignerRendersRelationshipsAndInspector(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var fake = new FakeSession { Outline = Fixture() };
        using var vm = new DatabaseDesignerViewModel(new ActiveConnection(fake, null), "Billing", new FakeDialogService(), _ => { });
        vm.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        var view = new DatabaseDesignerView { DataContext = vm };
        vm.SelectedTable = vm.Diagram!.Tables[0];
        view.SetZoom(0.75);
        var file = Snapshot.Render(view, theme, "database-designer");
        Assert.True(File.Exists(file));
        Assert.Empty(errors.Messages);
        view.DataContext = null;
    });
}

[Collection(nameof(CoreRuntimeTests))]
public sealed class DatabaseDesignerDatabaseTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("firestudio-designer-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public DatabaseDesignerDatabaseTests() => CoreRuntime.Initialize((_, _, _) => { });

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        _root.Delete(recursive: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AppliesAndReverseEngineersCompositeKeyOnBothEngines(bool legacy)
    {
        var path = Path.Combine(_root.FullName, "design.fdb");
        var settings = new ConnectionSettings { Database = path, User = "SYSDBA" };
        var connector = new FirebirdConnector();
        if (legacy)
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), path);
        using var session = legacy ? await connector.ConnectAsync(settings, Token)
            : await connector.CreateDatabaseAsync(settings, 8192, "UTF8", Token);
        await session.ExecuteAsync("create table ER_PARENT (A int not null, B int not null, primary key (A, B))", cancellationToken: Token);
        await session.ExecuteAsync("create table ER_CHILD (A int, B int)", cancellationToken: Token);

        using var vm = new DatabaseDesignerViewModel(new ActiveConnection(session, null), "Database", new FakeDialogService(), _ => { });
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectedTable = Assert.Single(vm.Diagram!.Tables, table => table.Name == "ER_CHILD");
        vm.Target = Assert.Single(vm.Targets, table => table.Name == "ER_PARENT");
        vm.ConstraintName = "ER_CHILD_PARENT";
        await vm.ApplyRelationshipCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        var link = Assert.Single(vm.Relationships);
        Assert.Equal("ER_CHILD_PARENT", link.Name);
        Assert.Equal("A → A, B → B", link.Mapping);
    }
}
