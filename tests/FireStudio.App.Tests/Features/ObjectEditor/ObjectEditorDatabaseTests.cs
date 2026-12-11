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

    private async Task RunAsync(string sql)
    {
        using var transaction = await _session.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await transaction.ExecuteAsync(sql, cancellationToken: TestContext.Current.CancellationToken);
        await transaction.CommitAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Index_CreateThenDeactivate_StoresWhatTheFormShows()
    {
        await RunAsync("create table sales (po_number integer, cust_no integer, order_date date)");
        var editor = new IndexEditorViewModel(_connection, "test.fdb", name: null);
        await editor.LoadAsync();
        Assert.Contains("SALES", editor.Tables);
        editor.NewName = "sales_by_customer";
        editor.Table = "SALES";
        await WaitUntil(() => editor.Columns.Count == 3);
        editor.Columns.Single(c => c.Name == "CUST_NO").IsSelected = true;
        editor.Columns.Single(c => c.Name == "ORDER_DATE").IsSelected = true;
        editor.Unique = true;
        editor.Descending = true;

        await editor.ApplyCommand.ExecuteAsync(null);

        Assert.Null(editor.ErrorMessage);
        var created = await _session.DescribeIndexAsync("SALES_BY_CUSTOMER", TestContext.Current.CancellationToken);
        Assert.Equal("SALES", created.Table);
        Assert.Equal(["CUST_NO", "ORDER_DATE"], created.Columns);
        Assert.True(created.Unique);
        Assert.True(created.Descending);
        Assert.True(created.Active);

        editor.Active = false;
        await editor.ApplyCommand.ExecuteAsync(null);

        Assert.Null(editor.ErrorMessage);
        Assert.False((await _session.DescribeIndexAsync("SALES_BY_CUSTOMER", TestContext.Current.CancellationToken)).Active);
    }

    [Fact]
    public async Task Index_OnAnExpression_IsStoredWithIt()
    {
        await RunAsync("create table people (last_name varchar(30))");
        var editor = new IndexEditorViewModel(_connection, "test.fdb", name: null);
        await editor.LoadAsync();
        editor.NewName = "people_by_name";
        editor.Table = "PEOPLE";
        editor.OnExpression = true;
        editor.Expression = "upper(last_name)";

        await editor.ApplyCommand.ExecuteAsync(null);

        Assert.Null(editor.ErrorMessage);
        var created = await _session.DescribeIndexAsync("PEOPLE_BY_NAME", TestContext.Current.CancellationToken);
        Assert.Equal("upper(last_name)", created.Expression);
        Assert.Empty(created.Columns);
        Assert.Equal("Key: computed by upper(last_name)", editor.KeyText);
    }

    // The real session completes on another thread; the editor fills in after it.
    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
            await Task.Delay(25, TestContext.Current.CancellationToken);
        Assert.True(condition());
    }

    [Fact]
    public async Task View_CreateThenChange_StoresWhatTheFormShows()
    {
        await RunAsync("create table customer (cust_no integer, name varchar(40), city varchar(30))");
        var editor = new ViewEditorViewModel(_connection, "test.fdb", name: null);
        await editor.LoadAsync();
        editor.NewName = "customers";
        editor.Select = "select cust_no, name from customer;";
        editor.Description = "Everyone";

        await editor.ApplyCommand.ExecuteAsync(null);

        Assert.Null(editor.ErrorMessage);
        var created = await _session.DescribeViewAsync("CUSTOMERS", TestContext.Current.CancellationToken);
        Assert.Equal(["CUST_NO", "NAME"], created.Columns);
        Assert.Equal("select cust_no, name from customer", created.Source);
        Assert.Equal("CUST_NO, NAME", editor.ColumnNames);
        Assert.False(editor.HasChanges);

        editor.ColumnNames = "id, \"Customer name\", city";
        editor.Select = "select cust_no, name, city from customer";
        await editor.ApplyCommand.ExecuteAsync(null);

        Assert.Null(editor.ErrorMessage);
        var changed = await _session.DescribeViewAsync("CUSTOMERS", TestContext.Current.CancellationToken);
        Assert.Equal(["ID", "Customer name", "CITY"], changed.Columns);
        Assert.Equal("ID, \"Customer name\", CITY", editor.ColumnNames);
        Assert.False(editor.HasChanges);
    }

    [Fact]
    public async Task Table_CreateThenChange_StoresWhatTheFormShows()
    {
        var editor = new TableEditorViewModel(_connection, "test.fdb", name: null);
        await editor.LoadAsync();
        editor.NewName = "customer";
        editor.Columns[0].Name = "cust_no";
        editor.Columns[0].DataType = "integer";
        editor.Columns[0].IsPrimaryKey = true;
        editor.AddColumnCommand.Execute(null);
        editor.Columns[1].Name = "name";
        editor.Columns[1].DataType = "varchar(20)";
        editor.AddColumnCommand.Execute(null);
        editor.Columns[2].Name = "notes";
        editor.Columns[2].DataType = "varchar(100)";
        editor.Description = "People who buy";

        await editor.ApplyCommand.ExecuteAsync(null);

        Assert.Null(editor.ErrorMessage);
        var created = await _session.DescribeTableAsync("CUSTOMER", TestContext.Current.CancellationToken);
        Assert.Equal(["CUST_NO", "NAME", "NOTES"], created.Columns.Select(c => c.Name));
        Assert.Equal(["CUST_NO"], created.PrimaryKey);
        Assert.True(created.Columns[0].NotNull);
        Assert.Equal("People who buy", created.Description);
        Assert.False(editor.HasChanges); // What was read back matches the form.

        // Rename and widen a column, drop one, add one with a default, and widen the key.
        var name = editor.Columns.Single(c => c.Name == "NAME");
        name.Name = "full_name";
        name.DataType = "VARCHAR(40)";
        name.IsPrimaryKey = true;
        editor.RemoveColumnCommand.Execute(editor.Columns.Single(c => c.Name == "NOTES"));
        editor.AddColumnCommand.Execute(null);
        editor.Columns[^1].Name = "city";
        editor.Columns[^1].DataType = "varchar(30)";
        editor.Columns[^1].DefaultValue = "'Madrid'";
        await editor.ApplyCommand.ExecuteAsync(null);

        Assert.Null(editor.ErrorMessage);
        var changed = await _session.DescribeTableAsync("CUSTOMER", TestContext.Current.CancellationToken);
        Assert.Equal(["CUST_NO", "FULL_NAME", "CITY"], changed.Columns.Select(c => c.Name));
        Assert.Equal("VARCHAR(40)", changed.Columns[1].DataType);
        Assert.Equal("'Madrid'", changed.Columns[2].DefaultValue);
        Assert.Equal(["CUST_NO", "FULL_NAME"], changed.PrimaryKey);
        Assert.False(editor.HasChanges);
    }

    [Fact]
    public async Task Table_ColumnDetailsAndConstraints_StoreWhatTheFormShows()
    {
        await RunAsync("create table country (code char(3) not null primary key, name varchar(30))");
        var editor = new TableEditorViewModel(_connection, "test.fdb", name: null);
        await editor.LoadAsync();
        Assert.Contains("COUNTRY", editor.Tables);
        editor.NewName = "customer";
        editor.Columns[0].Name = "id";
        editor.Columns[0].DataType = "integer";
        editor.Columns[0].IsPrimaryKey = true;
        editor.AddColumnCommand.Execute(null);
        editor.Columns[1].Name = "name";
        editor.Columns[1].DataType = "varchar(40)";
        editor.Columns[1].Collation = "unicode_ci";
        editor.Columns[1].Description = "Full name";
        editor.AddColumnCommand.Execute(null);
        editor.Columns[2].Name = "country";
        editor.Columns[2].DataType = "char(3)";
        editor.AddCheckCommand.Execute(null);
        editor.Checks[0].Condition = "id > 0";
        editor.AddUniqueKeyCommand.Execute(null);
        editor.UniqueKeys[0].Columns = "name, country";
        editor.AddForeignKeyCommand.Execute(null);
        editor.ForeignKeys[0].Columns = "country";
        editor.ForeignKeys[0].ReferencedTable = "COUNTRY";
        editor.ForeignKeys[0].OnDelete = "SET NULL";

        await editor.ApplyCommand.ExecuteAsync(null);

        Assert.Null(editor.ErrorMessage);
        var created = await _session.DescribeTableAsync("CUSTOMER", TestContext.Current.CancellationToken);
        Assert.Equal("UNICODE_CI", created.Columns[1].Collation);
        Assert.Equal("Full name", created.Columns[1].Description);
        Assert.Equal("id > 0", Assert.Single(created.Checks).Condition);
        Assert.Equal(["NAME", "COUNTRY"], Assert.Single(created.UniqueKeys).Columns);
        var foreign = Assert.Single(created.ForeignKeys);
        Assert.Equal(["CODE"], foreign.ReferencedColumns); // Its primary key.
        Assert.Equal("SET NULL", foreign.OnDelete);
        Assert.False(editor.HasChanges); // What was read back matches the form.

        // Move a column, change the check (dropped and added again), drop the unique key and
        // clear a description.
        editor.SelectedColumn = editor.Columns.Single(c => c.Name == "COUNTRY");
        editor.MoveColumnUpCommand.Execute(null);
        editor.Checks[0].Condition = "id >= 0";
        editor.RemoveConstraintCommand.Execute(editor.UniqueKeys[0]);
        editor.Columns.Single(c => c.Name == "NAME").Description = string.Empty;
        await editor.ApplyCommand.ExecuteAsync(null);

        Assert.Null(editor.ErrorMessage);
        var changed = await _session.DescribeTableAsync("CUSTOMER", TestContext.Current.CancellationToken);
        Assert.Equal(["ID", "COUNTRY", "NAME"], changed.Columns.Select(c => c.Name));
        Assert.True(string.IsNullOrEmpty(changed.Columns[2].Description));
        Assert.Equal("id >= 0", Assert.Single(changed.Checks).Condition);
        Assert.Empty(changed.UniqueKeys);
        Assert.Single(changed.ForeignKeys);
        Assert.False(editor.HasChanges);
    }

    [Theory]
    [InlineData(DatabaseObjectType.Generator, "create sequence gone")]
    [InlineData(DatabaseObjectType.Exception, "create exception gone 'x'")]
    [InlineData(DatabaseObjectType.Domain, "create domain gone as integer")]
    [InlineData(DatabaseObjectType.Table, "create table gone (id integer)")]
    [InlineData(DatabaseObjectType.Procedure, "create procedure gone as begin end")]
    [InlineData(DatabaseObjectType.Trigger, "create trigger gone on transaction start as begin end")]
    public async Task Drop_RemovesTheObject(DatabaseObjectType type, string create)
    {
        await RunAsync(create);

        await ObjectEditors.DropAsync(_connection, type, "GONE");

        var left = await _session.ListObjectsAsync(type, cancellationToken: TestContext.Current.CancellationToken);
        Assert.DoesNotContain(left, o => o.Name == "GONE");
    }

    [Fact]
    public async Task Drop_ObjectInUse_IsRefusedWithFirebirdsReason()
    {
        await RunAsync("create domain money as numeric(10, 2)");
        await RunAsync("create table prices (amount money)");

        var refused = await Assert.ThrowsAsync<CoreException>(() => ObjectEditors.DropAsync(_connection, DatabaseObjectType.Domain, "MONEY"));

        Assert.Contains("MONEY", refused.Message);
        var domains = await _session.ListObjectsAsync(DatabaseObjectType.Domain, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains(domains, o => o.Name == "MONEY");
    }

    [Fact]
    public async Task Procedure_CreateAlterExecuteAndCompileError_WorkEndToEnd()
    {
        var editor = new ProcedureEditorViewModel(_connection, "test.fdb", name: null);
        await editor.LoadAsync();
        editor.NewName = "calc_total";
        editor.AddInputCommand.Execute(null);
        editor.Inputs[0].Name = "qty";
        editor.Inputs[0].DataType = "integer";
        editor.Inputs[0].NotNull = true;
        editor.Inputs[0].DefaultValue = "2";
        editor.AddOutputCommand.Execute(null);
        editor.Outputs[0].Name = "total";
        editor.Outputs[0].DataType = "integer";
        editor.SqlSecurity = "DEFINER";
        editor.Body = "begin\n  total = :qty * 10;\n  suspend;\nend";
        editor.Description = "Multiplies qty";

        await editor.ApplyCommand.ExecuteAsync(null);

        Assert.Null(editor.ErrorMessage);
        Assert.False(editor.HasChanges);
        Assert.Equal("CALC_TOTAL", editor.Name);
        var call = await _session.ExecuteAsync("select total from calc_total(3)", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(30, Convert.ToInt32(call.Rows[0][0]));

        // Alter body & verify compile error position is mapped
        int? errorAt = null;
        editor.ErrorPositionFound += (_, offset) => errorAt = offset;
        editor.Body = "begin\n  total = :missing_var;\n  suspend;\nend";
        await editor.ApplyCommand.ExecuteAsync(null);
        Assert.NotNull(editor.ErrorMessage);
        Assert.NotNull(errorAt);

        editor.Body = "begin\n  total = :qty * 20;\n  suspend;\nend";
        await editor.ApplyCommand.ExecuteAsync(null);
        Assert.Null(editor.ErrorMessage);
        Assert.False(editor.HasChanges);
        var altered = await _session.ExecuteAsync("select total from calc_total", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(40, Convert.ToInt32(altered.Rows[0][0]));
    }

    [Fact]
    public async Task Trigger_DmlDatabaseAndDdl_CreateAlterAndFire()
    {
        await RunAsync("create table items (id integer not null primary key, val integer)");

        var dml = new TriggerEditorViewModel(_connection, "test.fdb", name: null);
        await dml.LoadAsync();
        Assert.Contains("ITEMS", dml.Relations);
        dml.NewName = "items_bi";
        dml.Table = "ITEMS";
        dml.OnInsert = true;
        dml.OnUpdate = true;
        dml.Body = "begin\n  if (new.val is null) then new.val = 99;\nend";
        await dml.ApplyCommand.ExecuteAsync(null);

        Assert.Null(dml.ErrorMessage);
        Assert.False(dml.HasChanges);
        await RunAsync("insert into items (id) values (1)");
        var row = await _session.ExecuteAsync("select val from items where id = 1", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(99, Convert.ToInt32(row.Rows[0][0]));

        // Toggle active only
        dml.Active = false;
        await dml.ApplyCommand.ExecuteAsync(null);
        Assert.Null(dml.ErrorMessage);
        Assert.False((await _session.DescribeTriggerAsync("ITEMS_BI", TestContext.Current.CancellationToken)).Active);

        // Database trigger
        var dbTrg = new TriggerEditorViewModel(_connection, "test.fdb", name: null);
        await dbTrg.LoadAsync();
        dbTrg.NewName = "on_tx_start";
        dbTrg.Kind = TriggerKind.Database;
        dbTrg.DatabaseEvent = "TRANSACTION START";
        dbTrg.Body = "begin\nend";
        await dbTrg.ApplyCommand.ExecuteAsync(null);
        Assert.Null(dbTrg.ErrorMessage);
        Assert.False(dbTrg.HasChanges);

        // DDL trigger
        var ddlTrg = new TriggerEditorViewModel(_connection, "test.fdb", name: null);
        await ddlTrg.LoadAsync();
        ddlTrg.NewName = "after_create_tbl";
        ddlTrg.Kind = TriggerKind.Ddl;
        ddlTrg.Timing = TriggerTiming.After;
        ddlTrg.DdlEvents = "CREATE TABLE";
        ddlTrg.Body = "begin\nend";
        await ddlTrg.ApplyCommand.ExecuteAsync(null);
        Assert.Null(ddlTrg.ErrorMessage);
        Assert.False(ddlTrg.HasChanges);
    }
}
