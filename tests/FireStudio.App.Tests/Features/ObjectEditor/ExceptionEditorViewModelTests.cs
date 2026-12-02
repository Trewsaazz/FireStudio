using FireStudio.App.Connections;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.ObjectEditor;

public class ExceptionEditorViewModelTests
{
    private readonly FakeSession _session = new();
    private readonly ActiveConnection _connection;

    public ExceptionEditorViewModelTests()
    {
        _connection = new ActiveConnection(_session, null);
        _session.Definitions["OUT_OF_STOCK"] = new ExceptionDefinition
        {
            Name = "OUT_OF_STOCK",
            Description = "Raised by orders",
            Message = "Item is not in stock",
        };
    }

    [Fact]
    public async Task New_CreatesTheExceptionWithItsMessage()
    {
        var editor = new ExceptionEditorViewModel(_connection, "employee.fdb", name: null);
        await editor.LoadAsync();
        Assert.False(editor.HasChanges);

        editor.NewName = "bad_input";
        editor.Message = "Can't use @1";

        Assert.Equal("create exception \"BAD_INPUT\" 'Can''t use @1';", editor.Script);
        Assert.Equal("New exception", editor.HeaderName);
    }

    [Fact]
    public async Task Existing_RunsOnlyWhatChanged()
    {
        var editor = new ExceptionEditorViewModel(_connection, "employee.fdb", "OUT_OF_STOCK");
        await editor.LoadAsync();
        Assert.Equal("Item is not in stock", editor.Message);
        Assert.False(editor.HasChanges);

        editor.Message = "Sold out";

        Assert.Equal("alter exception \"OUT_OF_STOCK\" 'Sold out';", editor.Script);

        editor.Message = "Item is not in stock";
        editor.Description = "Orders";

        Assert.Equal("comment on exception \"OUT_OF_STOCK\" is 'Orders';", editor.Script);
    }

    [Fact]
    public void Exceptions_HaveAnEditor()
    {
        Assert.True(ObjectEditors.Supports(DatabaseObjectType.Exception));
        Assert.IsType<ExceptionEditorViewModel>(ObjectEditors.Create(_connection, "employee.fdb", DatabaseObjectType.Exception, null));
    }
}
