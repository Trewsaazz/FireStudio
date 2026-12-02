using FireStudio.App.Connections;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.ObjectEditor;

public class IndexEditorViewModelTests
{
    private static readonly string Gap = Environment.NewLine + Environment.NewLine;
    private readonly FakeSession _session = new FakeSession().WithObjects(DatabaseObjectType.Table, "CUSTOMER", "SALES");
    private readonly ActiveConnection _connection;

    public IndexEditorViewModelTests()
    {
        _connection = new ActiveConnection(_session, null);
        _session.Definitions["SALES"] = Table("SALES", "PO_NUMBER", "CUST_NO", "ORDER_DATE");
        _session.Definitions["CUSTOMER"] = Table("CUSTOMER", "CUST_NO", "CUSTOMER");
        _session.Definitions["SALES_BY_DATE"] = new IndexDefinition
        {
            Name = "SALES_BY_DATE",
            Table = "SALES",
            Description = string.Empty,
            Columns = ["ORDER_DATE", "CUST_NO"],
            Expression = string.Empty,
            Unique = false,
            Descending = true,
            Active = true,
        };
    }

    private static TableDefinition Table(string name, params string[] columns) => new()
    {
        Name = name,
        Description = string.Empty,
        Columns = columns.Select(c => new ColumnDefinition { Name = c, DataType = "INTEGER" }).ToList(),
        PrimaryKeyName = string.Empty,
        PrimaryKey = [],
    };

    private async Task<IndexEditorViewModel> New()
    {
        var editor = new IndexEditorViewModel(_connection, "employee.fdb", name: null);
        await editor.LoadAsync();
        return editor;
    }

    [Fact]
    public async Task New_OffersTheTablesAndTheChosenTablesColumns()
    {
        var editor = await New();

        Assert.Equal(["CUSTOMER", "SALES"], editor.Tables);
        Assert.Empty(editor.Columns);

        editor.Table = "SALES";

        Assert.Equal(["PO_NUMBER", "CUST_NO", "ORDER_DATE"], editor.Columns.Select(c => c.Name));
        Assert.False(editor.HasChanges);
    }

    [Fact]
    public async Task New_KeyFollowsTheOrderColumnsWereTicked()
    {
        var editor = await New();
        editor.NewName = "sales_by_customer";
        editor.Table = "SALES";
        editor.Unique = true;
        editor.Descending = true;

        editor.Columns.Single(c => c.Name == "ORDER_DATE").IsSelected = true;
        editor.Columns.Single(c => c.Name == "CUST_NO").IsSelected = true;

        Assert.Equal("Key: ORDER_DATE, CUST_NO", editor.KeyText);
        Assert.Equal(
            "create unique descending index \"SALES_BY_CUSTOMER\" on \"SALES\" (\"ORDER_DATE\", \"CUST_NO\");",
            editor.Script);

        editor.Columns.Single(c => c.Name == "ORDER_DATE").IsSelected = false;

        Assert.Equal("Key: CUST_NO", editor.KeyText);
    }

    [Fact]
    public async Task New_ChangingTheTable_ClearsTheKey()
    {
        var editor = await New();
        editor.NewName = "ix";
        editor.Table = "SALES";
        editor.Columns[0].IsSelected = true;
        Assert.True(editor.HasChanges);

        editor.Table = "CUSTOMER";

        Assert.False(editor.HasChanges);
        Assert.Equal("Key: no columns yet", editor.KeyText);
    }

    [Fact]
    public async Task Existing_OnlyActivatesAndDescribes()
    {
        var editor = new IndexEditorViewModel(_connection, "employee.fdb", "SALES_BY_DATE");
        await editor.LoadAsync();

        Assert.Equal("SALES", editor.Table);
        Assert.Equal("Key: ORDER_DATE, CUST_NO", editor.KeyText);
        Assert.True(editor.Descending);
        Assert.False(editor.HasChanges);

        editor.Active = false;
        editor.Description = "By date";

        Assert.Equal(
            "alter index \"SALES_BY_DATE\" inactive;" + Gap + "comment on index \"SALES_BY_DATE\" is 'By date';",
            editor.Script);
    }

    [Fact]
    public async Task New_OnAnExpression_IsComputedByIt()
    {
        var editor = await New();
        editor.NewName = "customer_by_name";
        editor.Table = "CUSTOMER";
        editor.Columns[0].IsSelected = true; // Ignored once the index is on an expression.

        editor.OnExpression = true;
        Assert.False(editor.OnColumns);
        Assert.False(editor.HasChanges);

        editor.Expression = "upper(customer)";

        Assert.Equal("create index \"CUSTOMER_BY_NAME\" on \"CUSTOMER\" computed by (upper(customer));", editor.Script);
    }
}
