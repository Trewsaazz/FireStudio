using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Connections;

// Opens real database files with the embedded engine that ships next to the app (copied into the
// test output with the same layout as FireStudio.exe), so this also proves the shipped files are complete.
[Collection(nameof(CoreRuntimeTests))]
public sealed class EmbeddedDatabaseTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"firestudio-app-test-{Guid.NewGuid():N}.fdb");

    public EmbeddedDatabaseTests()
    {
        CoreRuntime.Initialize((_, _, _) => { });
    }

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        File.Delete(_path);
    }

    private ConnectionSettings Local => new() { Database = _path, User = "SYSDBA" };

    // Long enough never to finish on its own.
    private const string Endless = "select count(*) from rdb$fields a, rdb$fields b, rdb$fields c, rdb$fields d";

    [Fact]
    public async Task Cancel_StopsARunningStatement()
    {
        using var connection = DatabaseConnection.Create(Local);

        var running = Task.Run(() => connection.Execute(Endless, [], 0), TestContext.Current.CancellationToken);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        connection.Cancel();

        var finished = await Task.WhenAny(running, Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Assert.Same(running, finished);
        var error = await Assert.ThrowsAsync<CoreException>(() => running);
        Assert.Equal(CoreErrorKind.Cancelled, error.Kind);
    }

    [Fact]
    public async Task ExecuteAsync_CancelledToken_StopsTheStatement()
    {
        DatabaseConnection.Create(Local).Dispose();
        using var session = await new FirebirdConnector().ConnectAsync(Local, TestContext.Current.CancellationToken);
        using var stop = new CancellationTokenSource();

        stop.CancelAfter(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.ExecuteAsync(Endless, cancellationToken: stop.Token))
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        var result = await session.ExecuteAsync("select 1 from rdb$database", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Single(result.Rows);
    }

    [Fact]
    public async Task OpenAnotherAsync_OpensASecondWorkingSession()
    {
        DatabaseConnection.Create(Local).Dispose();
        using var session = await new FirebirdConnector().ConnectAsync(Local, TestContext.Current.CancellationToken);

        using var another = await session.OpenAnotherAsync(TestContext.Current.CancellationToken);

        Assert.NotSame(session, another);
        Assert.Equal(_path, another.Settings.Database);
        var result = await another.ExecuteAsync("select 1 from rdb$database", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Single(result.Rows);
    }

    [Fact]
    public async Task Execute_TokenCancelledBeforeItStarts_StopsTheStatement()
    {
        // A Stop that lands before the statement is inside Firebird must not be lost.
        using var connection = DatabaseConnection.Create(Local);
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();

        var running = Task.Run(() => connection.Execute(Endless, [], 0, stop.Token), TestContext.Current.CancellationToken);

        var finished = await Task.WhenAny(running, Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Assert.Same(running, finished);
        var error = await Assert.ThrowsAsync<CoreException>(() => running);
        Assert.Equal(CoreErrorKind.Cancelled, error.Kind);
    }

    // A database with a table N holding the numbers 1 to count.
    private DatabaseConnection CreateWithNumbers(int count)
    {
        var connection = DatabaseConnection.Create(Local);
        connection.Execute("create table n (i integer not null)", [], 0, TestContext.Current.CancellationToken);
        connection.Execute(
            $"execute block as declare i integer = 1; begin while (i <= {count}) do begin insert into n values (:i); i = i + 1; end end",
            [], 0, TestContext.Current.CancellationToken);
        return connection;
    }

    [Fact]
    public void OpenQuery_ReadsALargeResultInBatches()
    {
        using var connection = CreateWithNumbers(1500);

        using var cursor = connection.OpenQuery("select i from n order by i", [], 1000, TestContext.Current.CancellationToken);

        Assert.Equal(1000, cursor.First.Rows.Count);
        Assert.True(cursor.First.Truncated);
        Assert.False(cursor.IsFinished);

        var rest = cursor.Fetch(1000, TestContext.Current.CancellationToken);
        Assert.Equal(500, rest.Count);
        Assert.Equal(1001L, rest[0][0]);
        Assert.True(cursor.IsFinished);
    }

    [Fact]
    public void OpenQuery_Close_EndsTheQuery()
    {
        using var connection = CreateWithNumbers(1500);
        using var cursor = connection.OpenQuery("select i from n", [], 1000, TestContext.Current.CancellationToken);

        cursor.Close();

        Assert.True(cursor.IsFinished);
        Assert.Empty(cursor.Fetch(1000, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task OpenQuery_FetchCancelled_Stops()
    {
        using var connection = DatabaseConnection.Create(Local);
        using var cursor = connection.OpenQuery(
            "select a.rdb$field_name from rdb$fields a, rdb$fields b, rdb$fields c, rdb$fields d", [], 1000, TestContext.Current.CancellationToken);
        using var stop = new CancellationTokenSource();

        var fetching = Task.Run(() => cursor.Fetch(int.MaxValue, stop.Token), TestContext.Current.CancellationToken);
        stop.CancelAfter(300);

        var finished = await Task.WhenAny(fetching, Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Assert.Same(fetching, finished);

        // Either the stop ended the read between rows (the query stays open), or Firebird's cancel
        // interrupted it (which ends the query).
        try
        {
            await fetching;
            Assert.False(cursor.IsFinished);
        }
        catch (CoreException error)
        {
            Assert.Equal(CoreErrorKind.Cancelled, error.Kind);
            Assert.True(cursor.IsFinished);
        }
    }

    [Fact]
    public void Transaction_Snapshot_DoesNotSeeLaterCommits()
    {
        using var connection = CreateWithNumbers(0);
        using var other = DatabaseConnection.Open(Local);
        var ct = TestContext.Current.CancellationToken;

        using var snapshot = connection.BeginTransaction(TransactionIsolation.Snapshot, readOnly: false);
        using var committed = connection.BeginTransaction(TransactionIsolation.ReadCommitted, readOnly: false);
        Assert.Equal(0L, snapshot.Execute("select count(*) from n", [], 0, ct).Rows[0][0]);

        other.Execute("insert into n values (1)", [], 0, ct);

        Assert.Equal(0L, snapshot.Execute("select count(*) from n", [], 0, ct).Rows[0][0]);
        Assert.Equal(1L, committed.Execute("select count(*) from n", [], 0, ct).Rows[0][0]);
    }

    [Fact]
    public void Transaction_ReadOnly_RefusesWrites()
    {
        using var connection = CreateWithNumbers(0);
        using var transaction = connection.BeginTransaction(TransactionIsolation.ReadCommitted, readOnly: true);

        var error = Assert.Throws<CoreException>(() => transaction.Execute("insert into n values (1)", [], 0, TestContext.Current.CancellationToken));
        Assert.Equal(CoreErrorKind.Database, error.Kind);
    }

    [Fact]
    public void Transaction_OpenQuery_ReadsItsOwnWorkInBatches_AndCommitEndsIt()
    {
        using var connection = CreateWithNumbers(0);
        var ct = TestContext.Current.CancellationToken;
        using var transaction = connection.BeginTransaction(TransactionIsolation.ReadCommitted, readOnly: false);
        transaction.Execute(
            "execute block as declare i integer = 1; begin while (i <= 1500) do begin insert into n values (:i); i = i + 1; end end", [], 0, ct);

        using var cursor = transaction.OpenQuery("select i from n order by i", [], 1000, ct);
        Assert.Equal(1000, cursor.First.Rows.Count);
        Assert.Equal(200, cursor.Fetch(200, ct).Count);

        transaction.Commit();

        Assert.True(cursor.IsFinished);
        Assert.Equal(1500L, connection.Execute("select count(*) from n", [], 0, ct).Rows[0][0]);
    }

    [Fact]
    public async Task TransactionExecuteAsync_Cancelled_StopsTheStatement_AndTheTransactionKeepsItsWork()
    {
        CreateWithNumbers(0).Dispose();
        var ct = TestContext.Current.CancellationToken;
        using var session = await new FirebirdConnector().ConnectAsync(Local, ct);
        using var transaction = await session.BeginTransactionAsync(TransactionIsolation.Snapshot, ct);
        await transaction.ExecuteAsync("insert into n values (1)", cancellationToken: ct);
        using var stop = new CancellationTokenSource();

        stop.CancelAfter(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transaction.ExecuteAsync(Endless, cancellationToken: stop.Token))
            .WaitAsync(TimeSpan.FromSeconds(30), ct);

        var inside = await transaction.ExecuteAsync("select count(*) from n", cancellationToken: ct);
        Assert.Equal(1L, inside.Rows[0][0]);
        await transaction.CommitAsync(ct);
        Assert.Equal(1L, (await session.ExecuteAsync("select count(*) from n", cancellationToken: ct)).Rows[0][0]);
    }

    [Fact]
    public async Task TransactionOpenQueryAsync_ReadsOnInBatches()
    {
        CreateWithNumbers(1500).Dispose();
        var ct = TestContext.Current.CancellationToken;
        using var session = await new FirebirdConnector().ConnectAsync(Local, ct);
        using var transaction = await session.BeginTransactionAsync(TransactionIsolation.ReadCommitted, ct);

        using var cursor = await transaction.OpenQueryAsync("select i from n order by i", 1000, ct);

        Assert.False(cursor.IsFinished);
        var rest = await cursor.FetchAsync(1000, ct);
        Assert.Equal(500, rest.Count);
        Assert.True(cursor.IsFinished);
    }

    [Fact]
    public void Cancel_AfterDispose_DoesNothing()
    {
        var connection = DatabaseConnection.Create(Local);
        connection.Dispose();

        connection.Cancel();
    }

    [Fact]
    public void CreateAndReadDetails()
    {
        using var connection = DatabaseConnection.Create(Local);

        var details = connection.GetDetails();

        Assert.True(connection.IsOpen);
        Assert.Contains("Firebird", details.ServerVersion);
        Assert.True(details.OdsMajor >= 13);
        Assert.Equal(3, details.SqlDialect);
    }

    [Fact]
    public async Task Connector_OpensAnExistingLocalDatabase()
    {
        DatabaseConnection.Create(Local).Dispose();

        using var session = await new FirebirdConnector().ConnectAsync(Local, TestContext.Current.CancellationToken);

        Assert.Equal(_path, session.Settings.Database);
        Assert.Contains("Firebird", session.Details.ServerVersion);
    }

    [Fact]
    public void Close_ThenDispose_IsSafe()
    {
        var connection = DatabaseConnection.Create(Local);

        connection.Close();
        Assert.False(connection.IsOpen);
        connection.Dispose();
        connection.Dispose();
    }

    [Fact]
    public void MissingFile_ThrowsConnectionErrorNamingTheFile()
    {
        var error = Assert.Throws<CoreException>(() => DatabaseConnection.Open(Local));

        Assert.Equal(CoreErrorKind.Connection, error.Kind);
        // Firebird normalizes Windows paths (8.3 short names, letter case), so compare the file name loosely.
        var fileName = Path.GetFileNameWithoutExtension(_path);
        Assert.True(error.Message.Contains(fileName, StringComparison.OrdinalIgnoreCase),
            $"Expected the error to name {fileName}. Message: {error.Message}");
    }

    [Fact]
    public void ListObjects_NewDatabase_HasNoUserObjectsButHasSystemTables()
    {
        using var connection = DatabaseConnection.Create(Local);

        Assert.Empty(connection.ListObjects(DatabaseObjectType.Table, includeSystem: false));

        var system = connection.ListObjects(DatabaseObjectType.Table, includeSystem: true);
        var relations = Assert.Single(system, o => o.Name == "RDB$RELATIONS");
        Assert.True(relations.IsSystem);
        Assert.Equal(DatabaseObjectType.Table, relations.Type);
    }

    [Fact]
    public void Execute_ReturnsTypedDotNetValues()
    {
        using var connection = DatabaseConnection.Create(Local);
        connection.Execute("create table t (id integer, amount numeric(10,2), born date, note varchar(10), photo blob)", [], 0, TestContext.Current.CancellationToken);
        connection.Execute("insert into t values (?, ?, ?, ?, null)", ["7", "12.50", "1815-12-10", null], 0, TestContext.Current.CancellationToken);

        var result = connection.Execute("select id, amount, born, note, photo from t", [], 0, TestContext.Current.CancellationToken);

        Assert.Equal(["ID", "AMOUNT", "BORN", "NOTE", "PHOTO"], result.Columns.Select(c => c.Name));
        Assert.Equal(ResultColumnKind.Decimal, result.Columns[1].Kind);
        Assert.Equal("NUMERIC(10,2)", result.Columns[1].TypeName);
        var row = Assert.Single(result.Rows);
        Assert.Equal(7L, row[0]);
        Assert.Equal(12.50m, row[1]);
        Assert.Equal(new DateOnly(1815, 12, 10), row[2]);
        Assert.Null(row[3]);
        Assert.Null(row[4]);
    }

    [Fact]
    public void Execute_DataChanges_ReportRowsAffected()
    {
        using var connection = DatabaseConnection.Create(Local);

        Assert.Null(connection.Execute("create table t (id integer)", [], 0, TestContext.Current.CancellationToken).RowsAffected);
        Assert.Equal(1, connection.Execute("insert into t values (1)", [], 0, TestContext.Current.CancellationToken).RowsAffected);
        Assert.Equal(1, connection.Execute("delete from t", [], 0, TestContext.Current.CancellationToken).RowsAffected);
        Assert.Null(connection.Execute("select * from t", [], 0, TestContext.Current.CancellationToken).RowsAffected);
    }

    [Fact]
    public void Execute_ByteArrayParameters_AreStoredAsTheyAre()
    {
        using var connection = DatabaseConnection.Create(Local);
        connection.Execute("create table t (photo blob sub_type binary, tag char(2) character set octets)", [], 0, TestContext.Current.CancellationToken);
        var photo = Enumerable.Range(0, 70_000).Select(i => (byte)(i * 7)).ToArray();

        connection.Execute("insert into t values (?, ?)", [photo, new byte[] { 0xFF, 0x00 }], 0, TestContext.Current.CancellationToken);

        var row = Assert.Single(connection.Execute("select photo, tag from t", [], 0, TestContext.Current.CancellationToken).Rows);
        Assert.Equal(photo, row[0]);
        Assert.Equal(new byte[] { 0xFF, 0x00 }, row[1]);
    }

    [Fact]
    public void Execute_OtherParameterTypes_AreRejected()
    {
        using var connection = DatabaseConnection.Create(Local);

        Assert.Throws<ArgumentException>(() => connection.Execute("select ? from rdb$database", [42], 0, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Execute_MaxRows_TruncatesAndSaysSo()
    {
        using var connection = DatabaseConnection.Create(Local);

        var result = connection.Execute("select rdb$type from rdb$types", [], 5, TestContext.Current.CancellationToken);

        Assert.Equal(5, result.Rows.Count);
        Assert.True(result.Truncated);
    }

    [Fact]
    public void Execute_BadSql_ThrowsDatabaseError()
    {
        using var connection = DatabaseConnection.Create(Local);

        var error = Assert.Throws<CoreException>(() => connection.Execute("select * from nowhere", [], 0, TestContext.Current.CancellationToken));

        Assert.Equal(CoreErrorKind.Database, error.Kind);
        Assert.Contains("NOWHERE", error.Message);
    }

    [Fact]
    public async Task Connector_OpensAFirebird3Database()
    {
        // A Firebird 3.0 database (ODS 12.0) from tests/fixtures: only the bundled Engine12 opens it.
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), _path);

        using var session = await new FirebirdConnector().ConnectAsync(Local, TestContext.Current.CancellationToken);

        Assert.Equal(12, session.Details.OdsMajor);
        Assert.Equal(0, session.Details.OdsMinor);
        Assert.Contains("Firebird 3.0", session.Details.ServerVersion);
        Assert.Equal(["ID"], await session.GetPrimaryKeyColumnsAsync("ORDERS", TestContext.Current.CancellationToken));
        Assert.Equal(["CUSTOMER_ID"], await session.GetForeignKeyColumnsAsync("ORDERS", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Session_ReadsTheDatabaseProperties()
    {
        DatabaseConnection.Create(Local).Dispose();
        using var session = await new FirebirdConnector().ConnectAsync(Local, TestContext.Current.CancellationToken);

        var properties = await session.GetPropertiesAsync(TestContext.Current.CancellationToken);

        Assert.StartsWith("5.0.", properties.EngineVersion);
        Assert.Equal((13, 1), (properties.OdsMajor, properties.OdsMinor));
        Assert.Equal("UTF8", properties.CharacterSet);
        Assert.Equal("SYSDBA", properties.Owner);
        Assert.Equal(DateTime.Today, properties.Created?.Date);
        Assert.Equal(properties.Pages * properties.PageSize, properties.Size);
        Assert.NotNull(properties.Guid);
        Assert.Equal(ReplicaMode.None, properties.Replica);
        Assert.Equal(ShutdownMode.Online, properties.Shutdown);
        Assert.Empty(properties.SecondaryFiles);
    }

    [Fact]
    public async Task Session_ReadsTheProperties_OfAFirebird3Database()
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), _path);
        using var session = await new FirebirdConnector().ConnectAsync(Local, TestContext.Current.CancellationToken);

        var properties = await session.GetPropertiesAsync(TestContext.Current.CancellationToken);

        Assert.StartsWith("3.0.", properties.EngineVersion);
        Assert.Equal(12, properties.OdsMajor);
        Assert.Null(properties.Guid);
        Assert.Null(properties.SqlSecurityDefiner);
        Assert.Null(properties.Replica);
    }

    [Fact]
    public async Task Session_ReadsTheKeyColumnsOfATable()
    {
        using (var connection = DatabaseConnection.Create(Local))
        {
            connection.Execute("create table countries (code char(2) not null primary key)", [], 0, TestContext.Current.CancellationToken);
            connection.Execute(
                "create table cities (id integer not null primary key, country char(2) references countries (code), name varchar(40))",
                [], 0, TestContext.Current.CancellationToken);
        }

        using var session = await new FirebirdConnector().ConnectAsync(Local, TestContext.Current.CancellationToken);

        Assert.Equal(["ID"], await session.GetPrimaryKeyColumnsAsync("CITIES", TestContext.Current.CancellationToken));
        Assert.Equal(["COUNTRY"], await session.GetForeignKeyColumnsAsync("CITIES", TestContext.Current.CancellationToken));
        Assert.Empty(await session.GetForeignKeyColumnsAsync("COUNTRIES", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Session_ReadsTheSchemaOutline()
    {
        using (var connection = DatabaseConnection.Create(Local))
        {
            connection.Execute("create table cities (id integer not null primary key, name varchar(40))", [], 0, TestContext.Current.CancellationToken);
            connection.Execute("create table streets (name varchar(40), city_id integer references cities)", [], 0, TestContext.Current.CancellationToken);
            connection.Execute(
                "create procedure find_city (id integer) returns (name varchar(40)) as begin suspend; end",
                [], 0, TestContext.Current.CancellationToken);
            connection.Execute(
                "create function half (x integer) returns double precision as begin return x / 2e0; end",
                [], 0, TestContext.Current.CancellationToken);
        }

        using var session = await new FirebirdConnector().ConnectAsync(Local, TestContext.Current.CancellationToken);
        var outline = await session.GetSchemaOutlineAsync(TestContext.Current.CancellationToken);

        var cities = outline.Relations.Single(r => r.Name == "CITIES");
        Assert.False(cities.IsView);
        Assert.Equal(["ID", "NAME"], cities.Columns.Select(c => c.Name));
        Assert.Equal("VARCHAR(40)", cities.Columns[1].DataType);
        Assert.Equal(["ID"], cities.PrimaryKey);
        var key = Assert.Single(outline.ForeignKeys, k => k.Table == "STREETS");
        Assert.Equal("CITIES", key.ReferencedTable);
        Assert.Equal(["CITY_ID"], key.Columns);
        Assert.Equal(["ID"], key.ReferencedColumns);
        var find = outline.Routines.Single(r => r.Name == "FIND_CITY");
        Assert.Equal(OutlineRoutineKind.Procedure, find.Kind);
        Assert.True(find.Selectable);
        Assert.Equal("", find.Package);
        Assert.Equal("ID", Assert.Single(find.Inputs).Name);
        Assert.Equal("NAME", Assert.Single(find.Outputs).Name);
        var half = outline.Routines.Single(r => r.Name == "HALF");
        Assert.Equal(OutlineRoutineKind.Function, half.Kind);
        Assert.Equal("DOUBLE PRECISION", half.ReturnType);
        Assert.Contains(outline.Relations, r => r.Name == "RDB$DATABASE" && r.IsSystem);
    }

    [Fact]
    public async Task Session_ChecksAStatement_WithoutRunningIt()
    {
        using (var connection = DatabaseConnection.Create(Local))
            connection.Execute("create table t (i integer)", [], 0, TestContext.Current.CancellationToken);
        using var session = await new FirebirdConnector().ConnectAsync(Local, TestContext.Current.CancellationToken);

        Assert.Null(await session.CheckAsync("insert into t values (1)", TestContext.Current.CancellationToken));
        var problem = await session.CheckAsync("select 1\nfrom rdb$database\nwhere )", TestContext.Current.CancellationToken);
        var unknown = await session.CheckAsync("select * from nowhere", TestContext.Current.CancellationToken);

        Assert.NotNull(problem);
        Assert.Equal(SqlProblemKind.Syntax, problem.Kind);
        Assert.Equal((3, 7), (problem.Line, problem.Column));
        Assert.Contains("Token unknown", problem.Message);
        Assert.Equal(SqlProblemKind.UnknownObject, unknown!.Kind);
        var rows = await session.ExecuteAsync("select count(*) from t", null, 0, TestContext.Current.CancellationToken);
        Assert.Equal(0L, rows.Rows[0][0]);
    }

    [Fact]
    public void CoreException_CarriesFirebirdsCodes()
    {
        using var connection = DatabaseConnection.Create(Local);

        var error = Assert.Throws<CoreException>(() => connection.Execute("select * from nowhere", [], 0, TestContext.Current.CancellationToken));

        Assert.Equal(CoreErrorKind.Database, error.Kind);
        Assert.Contains(335544580L, error.GdsCodes); // isc_dsql_relation_err: table unknown
        Assert.True(error.HasCode(335544580L));
        Assert.Equal(-204, error.SqlCode);
        Assert.Equal("42S02", error.SqlState);
    }

    [Fact]
    public void CoreException_FromFireStudioItself_HasNoCodes()
    {
        var error = new CoreException("closed", CoreErrorKind.InvalidArgument);

        Assert.Empty(error.GdsCodes);
        Assert.Equal(0, error.SqlCode);
        Assert.Equal("", error.SqlState);
    }

    [Fact]
    public void Result_SaysWhatKindOfStatementRan()
    {
        using var connection = DatabaseConnection.Create(Local);

        Assert.Equal(ResultStatementType.Ddl, connection.Execute("create table t (i integer)", [], 0, TestContext.Current.CancellationToken).StatementType);
        Assert.Equal(ResultStatementType.Insert, connection.Execute("insert into t values (1)", [], 0, TestContext.Current.CancellationToken).StatementType);
        Assert.Equal(ResultStatementType.Select, connection.Execute("select * from t", [], 0, TestContext.Current.CancellationToken).StatementType);
    }

    [Fact]
    public void Transaction_DdlInOwnTransaction_CommitsTheDdlAlone()
    {
        using var connection = DatabaseConnection.Create(Local);
        connection.Execute("create table t (i integer)", [], 0, TestContext.Current.CancellationToken);

        using (var transaction = connection.BeginTransaction())
        {
            transaction.Execute("insert into t values (1)", [], 0, ddlInOwnTransaction: true, TestContext.Current.CancellationToken);
            using var cursor = transaction.OpenQuery("create table u (i integer)", [], 0, ddlInOwnTransaction: true, TestContext.Current.CancellationToken);
            Assert.Equal(ResultStatementType.Ddl, cursor.First.StatementType);
            transaction.Rollback();
        }

        Assert.Empty(connection.Execute("select * from u", [], 0, TestContext.Current.CancellationToken).Rows);
        Assert.Empty(connection.Execute("select * from t", [], 0, TestContext.Current.CancellationToken).Rows);
    }

    [Fact]
    public async Task EditorTransaction_DdlInOwnTransaction_SurvivesRollback()
    {
        using (var connection = DatabaseConnection.Create(Local))
            connection.Execute("create table t (i integer)", [], 0, TestContext.Current.CancellationToken);
        using var session = await new FirebirdConnector().ConnectAsync(Local, TestContext.Current.CancellationToken);
        using var editor = new EditorConnection(session);

        using (var transaction = await editor.BeginTransactionAsync(TransactionIsolation.ReadCommitted, TestContext.Current.CancellationToken))
        {
            using (var insert = await transaction.OpenQueryAsync("insert into t values (1)", 1000, true, TestContext.Current.CancellationToken))
                Assert.Equal(ResultStatementType.Insert, insert.First.StatementType);
            using (var ddl = await transaction.OpenQueryAsync("create table u (i integer)", 1000, true, TestContext.Current.CancellationToken))
                Assert.Equal(ResultStatementType.Ddl, ddl.First.StatementType);
            await transaction.RollbackAsync(TestContext.Current.CancellationToken);
        }

        Assert.Empty((await session.ExecuteAsync("select * from u", cancellationToken: TestContext.Current.CancellationToken)).Rows);
        Assert.Empty((await session.ExecuteAsync("select * from t", cancellationToken: TestContext.Current.CancellationToken)).Rows);
    }

    [Fact]
    public async Task Connector_CreatesADatabase_AndConnectsToIt()
    {
        using var session = await new FirebirdConnector().CreateDatabaseAsync(Local, 8192, "WIN1252", TestContext.Current.CancellationToken);

        Assert.True(File.Exists(_path));
        var properties = await session.GetPropertiesAsync(TestContext.Current.CancellationToken);
        Assert.Equal(8192, properties.PageSize);
        Assert.Equal("WIN1252", properties.CharacterSet);
        Assert.Equal(3, properties.SqlDialect);
    }

    [Fact]
    public async Task Session_DropDatabase_RemovesTheFile()
    {
        using var session = await new FirebirdConnector().CreateDatabaseAsync(Local, 16384, null, TestContext.Current.CancellationToken);
        Assert.True(File.Exists(_path));

        await session.DropDatabaseAsync(TestContext.Current.CancellationToken);

        Assert.False(File.Exists(_path));
    }

    [Fact]
    public async Task Session_DropDatabase_WhileAnotherSessionIsOpen_ThrowsAndStaysOpen()
    {
        using var session = await new FirebirdConnector().CreateDatabaseAsync(Local, 16384, null, TestContext.Current.CancellationToken);
        using var other = await session.OpenAnotherAsync(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<CoreException>(() => session.DropDatabaseAsync(TestContext.Current.CancellationToken));

        Assert.True(File.Exists(_path));
        var result = await session.ExecuteAsync("select 1 from rdb$database", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Single(result.Rows);
    }

    [Fact]
    public async Task Connector_CreateDatabase_WhereOneExists_Throws()
    {
        DatabaseConnection.Create(Local).Dispose();

        var error = await Assert.ThrowsAsync<CoreException>(
            () => new FirebirdConnector().CreateDatabaseAsync(Local, 16384, null, TestContext.Current.CancellationToken));

        Assert.Equal(CoreErrorKind.Connection, error.Kind);
    }

    [Fact]
    public void Create_WithoutOptions_UsesTheCoresDefaults()
    {
        using var connection = DatabaseConnection.Create(Local);

        var properties = connection.GetProperties();
        Assert.Equal(16384, properties.PageSize);
        Assert.Equal("UTF8", properties.CharacterSet);
    }

    [Fact]
    public void Create_WithPageSizeAndDefaultCharacterSet()
    {
        using var connection = DatabaseConnection.Create(Local, 8192, "WIN1252");

        var properties = connection.GetProperties();
        Assert.Equal(8192, properties.PageSize);
        Assert.Equal("WIN1252", properties.CharacterSet);
        Assert.Equal(3, properties.SqlDialect);
    }
}
