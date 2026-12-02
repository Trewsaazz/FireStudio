using FireStudio.App.Connections;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.ObjectEditor;

public class DomainEditorViewModelTests
{
    private static readonly string Gap = Environment.NewLine + Environment.NewLine;
    private readonly FakeSession _session = new();
    private readonly ActiveConnection _connection;

    public DomainEditorViewModelTests()
    {
        _connection = new ActiveConnection(_session, null);
        _session.Definitions["PRICE"] = new DomainDefinition
        {
            Name = "PRICE",
            Description = string.Empty,
            DataType = "NUMERIC(10,2)",
            Collation = string.Empty,
            NotNull = false,
            DefaultValue = "0",
            Check = "VALUE >= 0",
        };
    }

    private async Task<DomainEditorViewModel> Existing()
    {
        var editor = new DomainEditorViewModel(_connection, "employee.fdb", "PRICE");
        await editor.LoadAsync();
        return editor;
    }

    [Fact]
    public async Task New_NeedsANameAndAType_ThenWritesEveryClauseInOrder()
    {
        var editor = new DomainEditorViewModel(_connection, "employee.fdb", name: null);
        await editor.LoadAsync();
        editor.NewName = "code";
        Assert.False(editor.HasChanges);

        editor.DataType = "varchar(10)";
        editor.DefaultValue = "'X'";
        editor.NotNull = true;
        editor.Check = "value <> ''";
        editor.Collation = "UNICODE_CI";

        Assert.Equal(
            "create domain \"CODE\" as varchar(10) default 'X' not null check (value <> '') collate UNICODE_CI;",
            editor.Script);
    }

    [Fact]
    public async Task Existing_LoadsWithNothingToRun()
    {
        var editor = await Existing();

        Assert.Equal("NUMERIC(10,2)", editor.DataType);
        Assert.Equal("0", editor.DefaultValue);
        Assert.Equal("VALUE >= 0", editor.Check);
        Assert.False(editor.HasChanges);
    }

    [Fact]
    public async Task Existing_ChangesEachClauseWithItsOwnStatement()
    {
        var editor = await Existing();

        editor.DataType = "NUMERIC(12,2)";
        editor.DefaultValue = string.Empty;
        editor.NotNull = true;
        editor.Check = "VALUE > 0";

        Assert.Equal(
            "alter domain \"PRICE\" type NUMERIC(12,2);" + Gap
            + "alter domain \"PRICE\" drop default;" + Gap
            + "alter domain \"PRICE\" set not null;" + Gap
            + "alter domain \"PRICE\" drop constraint;" + Gap
            + "alter domain \"PRICE\" add check (VALUE > 0);",
            editor.Script);
    }

    [Fact]
    public async Task Existing_RemovingTheCheckOnlyDropsIt()
    {
        var editor = await Existing();

        editor.Check = " ";
        editor.DefaultValue = "1";

        Assert.Equal(
            "alter domain \"PRICE\" set default 1;" + Gap + "alter domain \"PRICE\" drop constraint;",
            editor.Script);
    }
}
