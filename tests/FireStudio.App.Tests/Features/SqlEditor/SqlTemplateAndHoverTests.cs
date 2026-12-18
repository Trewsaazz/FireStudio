using FireStudio.App.Connections;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class SqlTemplateAndHoverTests
{
    private static SchemaOutline SampleOutline() => new()
    {
        Relations =
        [
            new()
            {
                Name = "CUSTOMERS",
                IsView = false,
                IsSystem = false,
                Columns =
                [
                    new() { Name = "ID", DataType = "INTEGER" },
                    new() { Name = "NAME", DataType = "VARCHAR(60)" },
                ],
                PrimaryKey = ["ID"],
            },
        ],
        Routines =
        [
            new()
            {
                Kind = OutlineRoutineKind.Procedure,
                Package = "",
                Name = "ADD_CUSTOMER",
                Selectable = false,
                IsSystem = false,
                Inputs = [new() { Name = "P_NAME", DataType = "VARCHAR(60)" }],
                Outputs = [new() { Name = "OUT_ID", DataType = "INTEGER" }],
            },
            new()
            {
                Kind = OutlineRoutineKind.Function,
                Package = "",
                Name = "FORMAT_TAX",
                IsSystem = false,
                Inputs = [new() { Name = "AMOUNT", DataType = "NUMERIC(15,2)" }],
                Outputs = [],
                ReturnType = "VARCHAR(20)",
            },
        ],
        Packages = [],
        ForeignKeys = [],
    };

    [Fact]
    public void SqlTemplateGenerator_GeneratesSelectInsertUpdateDeleteAndExecute()
    {
        var outline = SampleOutline();

        var select = SqlTemplateGenerator.Generate(DatabaseObjectType.Table, "CUSTOMERS", SqlTemplateKind.Select, outline);
        Assert.Contains("\"ID\"", select);
        Assert.Contains("\"NAME\"", select);

        var insert = SqlTemplateGenerator.Generate(DatabaseObjectType.Table, "CUSTOMERS", SqlTemplateKind.Insert, outline);
        Assert.Contains("insert into \"CUSTOMERS\" (\"ID\", \"NAME\")", insert);
        Assert.Contains("values (:ID, :NAME);", insert);

        var update = SqlTemplateGenerator.Generate(DatabaseObjectType.Table, "CUSTOMERS", SqlTemplateKind.Update, outline);
        Assert.Contains("set \"NAME\" = :NAME", update);
        Assert.Contains("where \"ID\" = :ID;", update);

        var delete = SqlTemplateGenerator.Generate(DatabaseObjectType.Table, "CUSTOMERS", SqlTemplateKind.Delete, outline);
        Assert.Contains("delete from \"CUSTOMERS\"", delete);
        Assert.Contains("where \"ID\" = :ID;", delete);

        var exec = SqlTemplateGenerator.Generate(DatabaseObjectType.Procedure, "ADD_CUSTOMER", SqlTemplateKind.ExecuteProcedure, outline);
        Assert.Equal("execute procedure \"ADD_CUSTOMER\"(:P_NAME);", exec);
    }

    [Fact]
    public void SqlHoverInfo_DescribesTablesAndRoutines()
    {
        var outline = SampleOutline();
        var sql = "select * from customers; select format_tax(10) from rdb$database";

        var tableHover = SqlHoverInfo.Describe(sql, sql.IndexOf("customers", StringComparison.Ordinal) + 2, outline);
        Assert.NotNull(tableHover);
        Assert.Contains("TABLE CUSTOMERS", tableHover);
        Assert.Contains("ID: INTEGER (PK)", tableHover);

        var funcHover = SqlHoverInfo.Describe(sql, sql.IndexOf("format_tax", StringComparison.Ordinal) + 2, outline);
        Assert.NotNull(funcHover);
        Assert.Contains("FUNCTION FORMAT_TAX(AMOUNT: NUMERIC(15,2)) RETURNS VARCHAR(20)", funcHover);
    }

    [Fact]
    public async Task ExplorerViewModel_FilterText_NarrowsLoadedObjectsAndExpandsParents()
    {
        using var temp = new TempSavedConnections();
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var coordinator = TestData.Coordinator(new FakeDialogService(), connections, temp.Saved);
        var explorer = new ExplorerViewModel(connections, temp.Saved, coordinator);

        var session = new FakeSession("C:/data/sales.fdb");
        session.Objects[DatabaseObjectType.Table] =
        [
            new() { Type = DatabaseObjectType.Table, Name = "CUSTOMERS" },
            new() { Type = DatabaseObjectType.Table, Name = "INVOICES" },
        ];
        connections.Add(session);

        var db = Assert.Single(explorer.Databases);
        var tablesFolder = db.Children.OfType<ObjectFolderNode>().Single(f => f.Type == DatabaseObjectType.Table);
        await tablesFolder.LoadCommand.ExecuteAsync(null);

        explorer.FilterText = "cust";
        var cust = tablesFolder.Children.OfType<ObjectNode>().Single(o => o.Name == "CUSTOMERS");
        var inv = tablesFolder.Children.OfType<ObjectNode>().Single(o => o.Name == "INVOICES");
        Assert.True(cust.IsVisible);
        Assert.False(inv.IsVisible);
        Assert.True(tablesFolder.IsVisible);
        Assert.True(tablesFolder.IsExpanded);

        explorer.FilterText = string.Empty;
        Assert.True(inv.IsVisible);
    }
}
