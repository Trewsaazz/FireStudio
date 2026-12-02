using FireStudio.App.Connections;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.ObjectEditor;

public class TableEditorViewModelTests
{
    private static readonly string NewLine = Environment.NewLine;
    private static readonly string Gap = NewLine + NewLine;
    private readonly FakeSession _session = new();
    private readonly ActiveConnection _connection;

    public TableEditorViewModelTests()
    {
        _connection = new ActiveConnection(_session, null);
        _session.Definitions["CUSTOMER"] = new TableDefinition
        {
            Name = "CUSTOMER",
            Description = string.Empty,
            Columns =
            [
                new ColumnDefinition { Name = "CUST_NO", DataType = "INTEGER", NotNull = true },
                new ColumnDefinition { Name = "NAME", DataType = "VARCHAR(40)", DefaultValue = "''" },
                new ColumnDefinition { Name = "Country", DataType = "VARCHAR(15)", Domain = "COUNTRYNAME" },
                new ColumnDefinition { Name = "LABEL", DataType = "VARCHAR(60)", ComputedBy = "name || ' ' || cust_no" },
            ],
            PrimaryKeyName = "PK_CUSTOMER",
            PrimaryKey = ["CUST_NO"],
        };
    }

    private async Task<TableEditorViewModel> Existing()
    {
        var editor = new TableEditorViewModel(_connection, "employee.fdb", "CUSTOMER");
        await editor.LoadAsync();
        return editor;
    }

    private static TableColumnRow Row(TableEditorViewModel editor, string name) => editor.Columns.Single(c => c.Name == name);

    [Fact]
    public async Task New_StartsWithOneEmptyColumn_AndWritesTheWholeTable()
    {
        var editor = new TableEditorViewModel(_connection, "employee.fdb", name: null);
        await editor.LoadAsync();
        Assert.Single(editor.Columns);
        Assert.False(editor.HasChanges);

        editor.NewName = "country";
        editor.Columns[0].Name = "code";
        editor.Columns[0].DataType = "char(3)";
        editor.Columns[0].IsPrimaryKey = true;
        editor.AddColumnCommand.Execute(null);
        editor.Columns[1].Name = "name";
        editor.Columns[1].DataType = "varchar(40)";
        editor.Columns[1].DefaultValue = "''";
        editor.AddColumnCommand.Execute(null); // Left empty: not part of the table.

        Assert.True(editor.Columns[0].NotNull); // A key column is NOT NULL.
        Assert.Equal(
            $"create table \"COUNTRY\" ({NewLine}    \"CODE\" char(3) not null,{NewLine}    \"NAME\" varchar(40) default '',{NewLine}"
            + $"    primary key (\"CODE\"){NewLine});",
            editor.Script);
    }

    [Fact]
    public async Task Existing_LoadsEveryColumnWithNothingToRun()
    {
        var editor = await Existing();

        Assert.Equal(["CUST_NO", "NAME", "\"Country\"", "LABEL"], editor.Columns.Select(c => c.Name));
        Assert.Equal("COUNTRYNAME", Row(editor, "\"Country\"").DataType); // The domain, not its type.
        Assert.True(Row(editor, "CUST_NO").IsPrimaryKey);
        Assert.True(Row(editor, "LABEL").IsFixed);
        Assert.False(editor.HasChanges);
    }

    [Fact]
    public async Task Existing_ChangingAColumn_RenamesFirstThenAltersIt()
    {
        var editor = await Existing();
        var name = Row(editor, "NAME");

        name.Name = "full_name";
        name.DataType = "VARCHAR(80)";
        name.DefaultValue = string.Empty;
        name.NotNull = true;

        Assert.Equal(
            "alter table \"CUSTOMER\" alter column \"NAME\" to \"FULL_NAME\";" + Gap
            + "alter table \"CUSTOMER\" alter column \"FULL_NAME\" type VARCHAR(80);" + Gap
            + "alter table \"CUSTOMER\" alter column \"FULL_NAME\" drop default;" + Gap
            + "alter table \"CUSTOMER\" alter column \"FULL_NAME\" set not null;",
            editor.Script);
    }

    [Fact]
    public async Task Existing_AddsAndDropsColumns()
    {
        var editor = await Existing();

        editor.RemoveColumnCommand.Execute(Row(editor, "LABEL"));
        editor.AddColumnCommand.Execute(null);
        editor.Columns[^1].Name = "phone";
        editor.Columns[^1].DataType = "varchar(20)";

        Assert.Equal(
            "alter table \"CUSTOMER\" drop \"LABEL\";" + Gap + "alter table \"CUSTOMER\" add \"PHONE\" varchar(20);",
            editor.Script);
    }

    [Fact]
    public async Task Existing_ChangingTheKey_DropsTheOldOneFirstAndAddsTheNewOneLast()
    {
        var editor = await Existing();

        Row(editor, "NAME").IsPrimaryKey = true;

        Assert.Equal(
            "alter table \"CUSTOMER\" drop constraint \"PK_CUSTOMER\";" + Gap
            + "alter table \"CUSTOMER\" alter column \"NAME\" set not null;" + Gap
            + "alter table \"CUSTOMER\" add primary key (\"CUST_NO\", \"NAME\");",
            editor.Script);

        Row(editor, "NAME").IsPrimaryKey = false;

        Assert.Equal("alter table \"CUSTOMER\" alter column \"NAME\" set not null;", editor.Script); // NOT NULL stays ticked.
    }

    [Fact]
    public async Task Existing_RenamingAKeyColumn_KeepsTheKey()
    {
        var editor = await Existing();

        Row(editor, "CUST_NO").Name = "id";

        Assert.Equal("alter table \"CUSTOMER\" alter column \"CUST_NO\" to \"ID\";", editor.Script);
    }

    [Fact]
    public async Task Revert_BringsBackRemovedColumns()
    {
        var editor = await Existing();
        editor.RemoveColumnCommand.Execute(Row(editor, "NAME"));

        await editor.RevertCommand.ExecuteAsync(null);

        Assert.Equal(4, editor.Columns.Count);
        Assert.False(editor.HasChanges);
    }
}
