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
                new ColumnDefinition
                {
                    Name = "NAME", DataType = "VARCHAR(40)", DefaultValue = "''", Collation = "UNICODE_CI", Description = "Full name",
                },
                new ColumnDefinition { Name = "Country", DataType = "VARCHAR(15)", Domain = "COUNTRYNAME" },
                new ColumnDefinition { Name = "LABEL", DataType = "VARCHAR(60)", ComputedBy = "name || ' ' || cust_no" },
            ],
            PrimaryKeyName = "PK_CUSTOMER",
            PrimaryKey = ["CUST_NO"],
            Checks = [new CheckConstraint { Name = "CHK_NAME", Condition = "name <> ''" }],
            UniqueKeys = [new UniqueConstraint { Name = "UQ_NAME", Columns = ["NAME", "Country"] }],
            ForeignKeys =
            [
                new ForeignKeyConstraint
                {
                    Name = "FK_COUNTRY", Columns = ["Country"], ReferencedTable = "COUNTRY", ReferencedColumns = ["COUNTRY"],
                    OnUpdate = "CASCADE", OnDelete = "NO ACTION",
                },
            ],
        };
        _session.WithObjects(DatabaseObjectType.Table, "COUNTRY", "CUSTOMER");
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

    [Fact]
    public async Task New_WritesCollationsInTheTableAndDescriptionsAfterIt()
    {
        var editor = new TableEditorViewModel(_connection, "employee.fdb", name: null);
        await editor.LoadAsync();
        editor.NewName = "country";
        editor.Columns[0].Name = "code";
        editor.Columns[0].DataType = "char(3)";
        editor.Columns[0].IsPrimaryKey = true;
        editor.Columns[0].Description = "ISO code";
        editor.AddColumnCommand.Execute(null);
        editor.Columns[1].Name = "name";
        editor.Columns[1].DataType = "varchar(40)";
        editor.Columns[1].Collation = "unicode_ci";

        Assert.True(editor.Columns[1].CanEditCollation);
        Assert.Equal(
            $"create table \"COUNTRY\" ({NewLine}    \"CODE\" char(3) not null,{NewLine}    \"NAME\" varchar(40) collate unicode_ci,{NewLine}"
            + $"    primary key (\"CODE\"){NewLine});" + Gap
            + "comment on column \"COUNTRY\".\"CODE\" is 'ISO code';",
            editor.Script);
    }

    [Fact]
    public async Task Existing_SelectsTheFirstColumn_AndShowsEachColumnsDetails()
    {
        var editor = await Existing();

        Assert.Same(Row(editor, "CUST_NO"), editor.SelectedColumn);
        Assert.True(Row(editor, "CUST_NO").IsSelected);
        Assert.False(editor.MoveColumnUpCommand.CanExecute(null));
        Assert.True(editor.MoveColumnDownCommand.CanExecute(null));

        var name = Row(editor, "NAME");
        editor.SelectedColumn = name;
        Assert.False(Row(editor, "CUST_NO").IsSelected);
        Assert.True(name.IsSelected);
        Assert.Equal("Full name", name.Description);
        Assert.Equal("UNICODE_CI", name.Collation);
        Assert.False(name.CanEditCollation); // Firebird cannot change it.
        Assert.False(editor.HasChanges);
    }

    [Fact]
    public async Task Existing_ChangingDescriptions_CommentsOnTheColumns()
    {
        var editor = await Existing();

        Row(editor, "CUST_NO").Description = "Key";
        Row(editor, "NAME").Description = string.Empty;

        Assert.Equal(
            "comment on column \"CUSTOMER\".\"CUST_NO\" is 'Key';" + Gap + "comment on column \"CUSTOMER\".\"NAME\" is null;",
            editor.Script);
    }

    [Fact]
    public async Task Existing_MovingAColumn_SetsItsPosition_AndMovingItBackChangesNothing()
    {
        var editor = await Existing();
        editor.SelectedColumn = Row(editor, "NAME");

        editor.MoveColumnUpCommand.Execute(null);

        Assert.Equal(["NAME", "CUST_NO", "\"Country\"", "LABEL"], editor.Columns.Select(c => c.Name));
        Assert.Equal("alter table \"CUSTOMER\" alter column \"NAME\" position 1;", editor.Script);
        Assert.False(editor.MoveColumnUpCommand.CanExecute(null));

        editor.MoveColumnDownCommand.Execute(null);

        Assert.False(editor.HasChanges);
    }

    [Fact]
    public async Task Existing_AddedColumnMovedToTheTop_IsAddedThenPositioned()
    {
        var editor = await Existing();
        editor.AddColumnCommand.Execute(null);
        editor.Columns[^1].Name = "phone";
        editor.Columns[^1].DataType = "varchar(20)";
        Assert.Same(editor.Columns[^1], editor.SelectedColumn); // A new column is selected.

        while (editor.MoveColumnUpCommand.CanExecute(null))
            editor.MoveColumnUpCommand.Execute(null);

        Assert.Equal(
            "alter table \"CUSTOMER\" add \"PHONE\" varchar(20);" + Gap
            + "alter table \"CUSTOMER\" alter column \"PHONE\" position 1;",
            editor.Script);
    }

    [Fact]
    public async Task RemovingTheSelectedColumn_SelectsTheNextOne()
    {
        var editor = await Existing();
        editor.SelectedColumn = Row(editor, "NAME");

        editor.RemoveColumnCommand.Execute(Row(editor, "NAME"));

        Assert.Same(Row(editor, "\"Country\""), editor.SelectedColumn);
    }

    [Fact]
    public async Task Existing_LoadsConstraintsWithNothingToRun()
    {
        var editor = await Existing();

        var check = Assert.Single(editor.Checks);
        Assert.Equal("CHK_NAME", check.Name);
        Assert.Equal("name <> ''", check.Condition);
        var unique = Assert.Single(editor.UniqueKeys);
        Assert.Equal("NAME, \"Country\"", unique.Columns);
        var foreign = Assert.Single(editor.ForeignKeys);
        Assert.Equal("\"Country\"", foreign.Columns);
        Assert.Equal("COUNTRY", foreign.ReferencedTable);
        Assert.Equal("COUNTRY", foreign.ReferencedColumns);
        Assert.Equal("CASCADE", foreign.OnUpdate);
        Assert.Equal("NO ACTION", foreign.OnDelete);
        Assert.Equal(new[] { "COUNTRY", "CUSTOMER" }, editor.Tables);
        Assert.False(editor.HasChanges);
    }

    [Fact]
    public async Task Existing_ChangedAndRemovedConstraints_AreDroppedFirstAndAddedLast()
    {
        var editor = await Existing();

        editor.Checks[0].Condition = "name <> '' and name <> 'x'";
        editor.RemoveConstraintCommand.Execute(editor.UniqueKeys[0]);
        editor.ForeignKeys[0].OnDelete = "SET NULL";
        editor.RemoveColumnCommand.Execute(Row(editor, "LABEL"));

        Assert.Equal(
            "alter table \"CUSTOMER\" drop constraint \"FK_COUNTRY\";" + Gap // Foreign keys first.
            + "alter table \"CUSTOMER\" drop constraint \"UQ_NAME\";" + Gap
            + "alter table \"CUSTOMER\" drop constraint \"CHK_NAME\";" + Gap
            + "alter table \"CUSTOMER\" drop \"LABEL\";" + Gap
            + "alter table \"CUSTOMER\" add constraint \"CHK_NAME\" check (name <> '' and name <> 'x');" + Gap
            + "alter table \"CUSTOMER\" add constraint \"FK_COUNTRY\" foreign key (\"Country\") references \"COUNTRY\" (\"COUNTRY\")"
            + " on update cascade on delete set null;",
            editor.Script);
    }

    [Fact]
    public async Task Existing_AddedConstraints_AreAdded_UnlessLeftIncomplete()
    {
        var editor = await Existing();

        editor.AddCheckCommand.Execute(null);
        editor.Checks[^1].Condition = "cust_no > 0"; // No name: Firebird picks one.
        editor.AddUniqueKeyCommand.Execute(null);
        editor.UniqueKeys[^1].Name = "uq_label";
        editor.UniqueKeys[^1].Columns = "label";
        editor.AddForeignKeyCommand.Execute(null);
        editor.ForeignKeys[^1].Columns = "cust_no"; // No table yet.

        Assert.Equal(
            "alter table \"CUSTOMER\" add check (cust_no > 0);" + Gap
            + "alter table \"CUSTOMER\" add constraint \"UQ_LABEL\" unique (\"LABEL\");",
            editor.Script);
    }

    [Fact]
    public async Task New_WritesConstraintsInTheTable()
    {
        var editor = new TableEditorViewModel(_connection, "employee.fdb", name: null);
        await editor.LoadAsync();
        Assert.Contains("COUNTRY", editor.Tables);
        editor.NewName = "orders";
        editor.Columns[0].Name = "id";
        editor.Columns[0].DataType = "integer";
        editor.Columns[0].IsPrimaryKey = true;
        editor.AddColumnCommand.Execute(null);
        editor.Columns[1].Name = "country";
        editor.Columns[1].DataType = "char(3)";
        editor.AddCheckCommand.Execute(null);
        editor.Checks[0].Condition = "id > 0";
        editor.AddForeignKeyCommand.Execute(null);
        editor.ForeignKeys[0].Name = "fk_orders_country";
        editor.ForeignKeys[0].Columns = "country";
        editor.ForeignKeys[0].ReferencedTable = "COUNTRY";
        editor.ForeignKeys[0].OnDelete = "CASCADE";

        Assert.Equal(
            $"create table \"ORDERS\" ({NewLine}    \"ID\" integer not null,{NewLine}    \"COUNTRY\" char(3),{NewLine}"
            + $"    primary key (\"ID\"),{NewLine}    check (id > 0),{NewLine}"
            + $"    constraint \"FK_ORDERS_COUNTRY\" foreign key (\"COUNTRY\") references \"COUNTRY\" on delete cascade{NewLine});",
            editor.Script);
    }

    [Fact]
    public async Task Revert_BringsBackRemovedConstraints()
    {
        var editor = await Existing();
        editor.RemoveConstraintCommand.Execute(editor.Checks[0]);
        Assert.True(editor.HasChanges);

        await editor.RevertCommand.ExecuteAsync(null);

        Assert.Single(editor.Checks);
        Assert.False(editor.HasChanges);
    }
}
