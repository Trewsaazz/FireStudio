using FireStudio.App.Connections;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.ObjectEditor;

public class ViewEditorViewModelTests
{
    private static readonly string NewLine = Environment.NewLine;
    private readonly FakeSession _session = new();
    private readonly ActiveConnection _connection;

    public ViewEditorViewModelTests()
    {
        _connection = new ActiveConnection(_session, null);
        _session.Definitions["PHONE_LIST"] = new ViewDefinition
        {
            Name = "PHONE_LIST",
            Description = string.Empty,
            Columns = ["EMP_NO", "Phone"],
            Source = "select emp_no, phone_ext from employee",
        };
    }

    private async Task<ViewEditorViewModel> Existing()
    {
        var editor = new ViewEditorViewModel(_connection, "employee.fdb", "PHONE_LIST");
        await editor.LoadAsync();
        return editor;
    }

    [Fact]
    public async Task New_CreatesTheViewWithoutAColumnListUnlessOneIsTyped()
    {
        var editor = new ViewEditorViewModel(_connection, "employee.fdb", name: null);
        await editor.LoadAsync();
        editor.NewName = "cities";
        Assert.False(editor.HasChanges);

        editor.Select = "select city from customer;  ";

        Assert.Equal($"create view \"CITIES\" as{NewLine}select city from customer;", editor.Script);

        editor.ColumnNames = "town";

        Assert.Equal($"create view \"CITIES\" (\"TOWN\") as{NewLine}select city from customer;", editor.Script);
    }

    [Fact]
    public async Task Existing_LoadsTheColumnsAsTheyWouldBeTyped()
    {
        var editor = await Existing();

        Assert.Equal("EMP_NO, \"Phone\"", editor.ColumnNames);
        Assert.False(editor.HasChanges);
    }

    [Fact]
    public async Task Existing_ChangingTheSelect_RecreatesItWithItsColumns()
    {
        var editor = await Existing();

        editor.Select = "select emp_no, phone_ext from employee where phone_ext is not null";

        Assert.Equal(
            $"create or alter view \"PHONE_LIST\" (\"EMP_NO\", \"Phone\") as{NewLine}select emp_no, phone_ext from employee where phone_ext is not null;",
            editor.Script);
    }

    [Fact]
    public async Task Existing_OnlyTheDescription_IsJustAComment()
    {
        var editor = await Existing();

        editor.Description = "Extensions";

        Assert.Equal("comment on view \"PHONE_LIST\" is 'Extensions';", editor.Script);
    }
}
