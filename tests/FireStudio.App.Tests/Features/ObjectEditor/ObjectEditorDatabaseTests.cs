using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.ObjectEditor;

// Applies the editors' DDL to a real database through the embedded engine and reads the objects
// back, so what the form shows is what Firebird stores.
[Collection(nameof(CoreRuntimeTests))]
public sealed class ObjectEditorDatabaseTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"firestudio-editor-test-{Guid.NewGuid():N}.fdb");
    private readonly IDatabaseSession _session;
    private readonly ActiveConnection _connection;

    public ObjectEditorDatabaseTests()
    {
        CoreRuntime.Initialize((_, _, _) => { });
        var settings = new ConnectionSettings { Database = _path, User = "SYSDBA" };
        DatabaseConnection.Create(settings).Dispose();
        _session = new FirebirdConnector().ConnectAsync(settings).GetAwaiter().GetResult();
        _connection = new ActiveConnection(_session, null);
    }

    public void Dispose()
    {
        _session.Dispose();
        CoreRuntime.Shutdown();
        File.Delete(_path);
    }

    private async Task<long> NextValue(string generator)
    {
        var result = await _session.ExecuteAsync($"select next value for {Ddl.Quote(generator)} from rdb$database", cancellationToken: TestContext.Current.CancellationToken);
        return (long)result.Rows[0][0]!;
    }

    [Fact]
    public async Task Generator_CreateThenChange_StoresWhatTheFormShows()
    {
        var editor = new GeneratorEditorViewModel(_connection, "test.fdb", name: null);
        await editor.LoadAsync();
        editor.NewName = "order_numbers";
        editor.CurrentValue = 100;
        editor.Increment = 5;
        editor.Description = "Order numbers";

        await editor.ApplyCommand.ExecuteAsync(null);

        Assert.Null(editor.ErrorMessage);
        Assert.Equal("ORDER_NUMBERS", editor.Name);
        var created = await _session.DescribeGeneratorAsync("ORDER_NUMBERS", TestContext.Current.CancellationToken);
        Assert.Equal(100, created.CurrentValue);
        Assert.Equal(5, created.Increment);
        Assert.Equal("Order numbers", created.Description);
        Assert.False(editor.HasChanges);

        editor.CurrentValue = 500;
        editor.Increment = 10;
        editor.Description = string.Empty;
        await editor.ApplyCommand.ExecuteAsync(null);

        Assert.Null(editor.ErrorMessage);
        var changed = await _session.DescribeGeneratorAsync("ORDER_NUMBERS", TestContext.Current.CancellationToken);
        Assert.Equal(500, changed.CurrentValue);
        Assert.Equal(10, changed.Increment);
        Assert.True(string.IsNullOrEmpty(changed.Description));
        Assert.Equal(510, await NextValue("ORDER_NUMBERS"));
    }

    [Fact]
    public async Task Apply_RejectedDdl_ShowsTheErrorAndKeepsTheForm()
    {
        await _session.ExecuteAsync("create sequence taken", cancellationToken: TestContext.Current.CancellationToken);
        var editor = new GeneratorEditorViewModel(_connection, "test.fdb", name: null);
        await editor.LoadAsync();
        editor.NewName = "taken";

        await editor.ApplyCommand.ExecuteAsync(null);

        Assert.NotNull(editor.ErrorMessage);
        Assert.True(editor.IsNew);
        Assert.True(editor.HasChanges);
    }

    [Fact]
    public async Task Exception_CreateThenChange_StoresWhatTheFormShows()
    {
        var editor = new ExceptionEditorViewModel(_connection, "test.fdb", name: null);
        await editor.LoadAsync();
        editor.NewName = "\"Out of stock\"";
        editor.Message = "Item @1 isn't in stock";
        editor.Description = "Raised by orders";

        await editor.ApplyCommand.ExecuteAsync(null);

        Assert.Null(editor.ErrorMessage);
        Assert.Equal("Out of stock", editor.Name);
        var created = await _session.DescribeExceptionAsync("Out of stock", TestContext.Current.CancellationToken);
        Assert.Equal("Item @1 isn't in stock", created.Message);
        Assert.Equal("Raised by orders", created.Description);

        editor.Message = "Nothing left";
        editor.Description = string.Empty;
        await editor.ApplyCommand.ExecuteAsync(null);

        Assert.Null(editor.ErrorMessage);
        var changed = await _session.DescribeExceptionAsync("Out of stock", TestContext.Current.CancellationToken);
        Assert.Equal("Nothing left", changed.Message);
        Assert.True(string.IsNullOrEmpty(changed.Description));
    }

    [Fact]
    public async Task Domain_CreateThenChange_StoresWhatTheFormShows()
    {
        var editor = new DomainEditorViewModel(_connection, "test.fdb", name: null);
        await editor.LoadAsync();
        editor.NewName = "price";
        editor.DataType = "numeric(10, 2)";
        editor.DefaultValue = "0";
        editor.Check = "value >= 0";
        editor.Description = "Money";

        await editor.ApplyCommand.ExecuteAsync(null);

        Assert.Null(editor.ErrorMessage);
        var created = await _session.DescribeDomainAsync("PRICE", TestContext.Current.CancellationToken);
        Assert.Equal("NUMERIC(10,2)", created.DataType);
        Assert.Equal("0", created.DefaultValue);
        Assert.Equal("value >= 0", created.Check);
        Assert.False(created.NotNull);
        Assert.Equal("Money", created.Description);
        Assert.False(editor.HasChanges); // What was read back matches the form.

        editor.DefaultValue = string.Empty;
        editor.NotNull = true;
        editor.Check = "value > 0";
        await editor.ApplyCommand.ExecuteAsync(null);

        Assert.Null(editor.ErrorMessage);
        var changed = await _session.DescribeDomainAsync("PRICE", TestContext.Current.CancellationToken);
        Assert.Equal(string.Empty, changed.DefaultValue);
        Assert.True(changed.NotNull);
        Assert.Equal("value > 0", changed.Check);
    }
}
