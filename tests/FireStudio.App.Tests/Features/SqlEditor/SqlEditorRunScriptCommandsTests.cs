using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class SqlEditorRunScriptCommandsTests : IDisposable
{
    private readonly ConnectionManager _connections = new(NullLogger<ConnectionManager>.Instance);
    private readonly FakeDialogService _dialogs = new();
    private readonly List<SqlEditorViewModel> _editors = [];
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"firestudio-script-run-{Guid.NewGuid():N}");

    public SqlEditorRunScriptCommandsTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        foreach (var editor in _editors)
            editor.Dispose();
        _connections.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private SqlEditorViewModel Editor(FakeSession? session = null, IScriptDatabases? scripts = null, bool production = false)
    {
        var editorSession = new FakeSession();
        var connection = _connections.Add(session ?? new FakeSession { Another = editorSession }, isProduction: production);
        var editor = new SqlEditorViewModel(_connections, connection, "employee.fdb", _editors.Count + 1, _dialogs, scripts);
        _editors.Add(editor);
        return editor;
    }

    private static async Task RunAsync(SqlEditorViewModel editor, string text)
    {
        editor.Text = text;
        editor.SelectionStart = 0;
        editor.SelectionLength = text.Length;
        await editor.RunCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task IsqlDisplayCommands_AreNotSentToFirebird_AndCountAsDone()
    {
        var session = new FakeSession();
        var editor = Editor(new FakeSession { Another = session });

        await RunAsync(editor, "SET SQL DIALECT 3; SHOW TABLES;");

        Assert.Empty(session.ExecutedSql);
        Assert.Contains("2", editor.Summary);
    }

    [Fact]
    public async Task AutoDdlInAnOpenTransaction_CommitsDdlSeparately_AndDoesNotCountItInTheChip()
    {
        var editorSession = new FakeSession();
        var editor = Editor(new FakeSession { Another = editorSession });
        editor.AutoCommit = false;
        var connection = editor.Connection!;
        var schemaChanges = 0;
        connection.SchemaChanged += (_, _) => schemaChanges++;

        await RunAsync(editor, "INSERT INTO t VALUES (1); SET AUTODDL ON; CREATE TABLE u (id integer);");

        var transaction = Assert.Single(editorSession.Transactions);
        Assert.Equal([false, true], transaction.DdlInOwnTransaction);
        Assert.Equal("Transaction open · 1 statement", editor.TransactionStatus);
        Assert.Equal(1, schemaChanges);
    }

    [Fact]
    public async Task AutoCommitGrant_NotifiesTheSchemaChanged()
    {
        var editorSession = new FakeSession();
        var editor = Editor(new FakeSession { Another = editorSession });
        var schemaChanges = 0;
        editor.Connection!.SchemaChanged += (_, _) => schemaChanges++;

        await RunAsync(editor, "GRANT SELECT ON t TO USER u;");

        Assert.Equal(["GRANT SELECT ON t TO USER u"], editorSession.ExecutedSql);
        Assert.Equal(1, schemaChanges);
    }

    [Fact]
    public async Task Connect_MovesTheTab_AndRunsLaterStatementsOnTheNewDatabase()
    {
        var originalEditorSession = new FakeSession("C:/data/employee.fdb");
        var original = _connections.Add(new FakeSession("C:/data/employee.fdb") { Another = originalEditorSession });
        var nextEditorSession = new FakeSession("C:/data/new.fdb");
        var next = _connections.Add(new FakeSession("C:/data/new.fdb") { Another = nextEditorSession });
        var scripts = new FakeScriptDatabases(_connections) { ConnectResult = new ScriptDatabase(next, "new.fdb") };
        var editor = new SqlEditorViewModel(_connections, original, "employee.fdb", 1, _dialogs, scripts);
        _editors.Add(editor);

        await RunAsync(editor, "CONNECT 'C:/data/new.fdb'; INSERT INTO t VALUES (1);");

        Assert.Same(next, editor.Connection);
        Assert.Equal("new.fdb", editor.DatabaseName);
        Assert.Equal(["INSERT INTO t VALUES (1)"], nextEditorSession.ExecutedSql);
        Assert.Empty(originalEditorSession.ExecutedSql);
        Assert.Single(scripts.ConnectRequests);
    }

    [Fact]
    public async Task Connect_WithOpenTransaction_AsksBeforeMoving()
    {
        var originalEditorSession = new FakeSession("C:/data/employee.fdb");
        var original = _connections.Add(new FakeSession("C:/data/employee.fdb") { Another = originalEditorSession });
        var next = _connections.Add(new FakeSession("C:/data/new.fdb"));
        var scripts = new FakeScriptDatabases(_connections) { ConnectResult = new ScriptDatabase(next, "new.fdb") };
        var editor = new SqlEditorViewModel(_connections, original, "employee.fdb", 1, _dialogs, scripts);
        _editors.Add(editor);
        editor.AutoCommit = false;
        _dialogs.ChooseAnswers.Enqueue("Commit");

        await RunAsync(editor, "INSERT INTO t VALUES (1); CONNECT 'C:/data/new.fdb';");

        Assert.True(Assert.Single(originalEditorSession.Transactions).Committed);
        Assert.Same(next, editor.Connection);
        Assert.Contains(_dialogs.Chosen, choice => choice.Choices.SequenceEqual(["Commit", "Roll Back"]));
    }

    [Fact]
    public async Task CreateDatabase_WithOpenTransaction_AsksBeforeMoving()
    {
        var originalEditorSession = new FakeSession("C:/data/employee.fdb");
        var original = _connections.Add(new FakeSession("C:/data/employee.fdb") { Another = originalEditorSession });
        var next = _connections.Add(new FakeSession("C:/data/created.fdb"));
        var scripts = new FakeScriptDatabases(_connections) { CreateResult = new ScriptDatabase(next, "created.fdb") };
        var editor = new SqlEditorViewModel(_connections, original, "employee.fdb", 1, _dialogs, scripts);
        _editors.Add(editor);
        editor.AutoCommit = false;
        _dialogs.ChooseAnswers.Enqueue("Commit");

        await RunAsync(editor, "INSERT INTO t VALUES (1); CREATE DATABASE 'C:/data/created.fdb';");

        Assert.True(Assert.Single(originalEditorSession.Transactions).Committed);
        Assert.Same(next, editor.Connection);
        Assert.Single(scripts.CreateRequests);
    }

    [Fact]
    public async Task DropDatabase_OnProduction_IsRefusedWithoutAskingOrDropping()
    {
        var scripts = new FakeScriptDatabases(_connections);
        var editor = Editor(scripts: scripts, production: true);

        await RunAsync(editor, "DROP DATABASE;");

        Assert.Empty(scripts.DropCalls);
        Assert.Empty(_dialogs.Chosen);
        Assert.True(editor.IsConnected);
        Assert.Null(editor.ErrorMessage);
    }

    [Fact]
    public async Task DropDatabase_Elsewhere_DropsAndDetachesTheTab()
    {
        var scripts = new FakeScriptDatabases(_connections);
        var editor = Editor(scripts: scripts);
        var connection = editor.Connection!;

        await RunAsync(editor, "DROP DATABASE;");

        Assert.Equal([connection], scripts.DropCalls);
        Assert.Null(editor.Connection);
    }

    [Fact]
    public async Task ConnectWithoutTheDatabaseService_ShowsAUsefulError()
    {
        var editor = Editor();

        await RunAsync(editor, "CONNECT 'C:/data/new.fdb';");

        Assert.Contains("not available", editor.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DecliningAProductionRun_LeavesTheExistingResultOpen()
    {
        var editorSession = new FakeSession { Query = (_, _) => new QueryResultData
        {
            Columns = [new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer }],
            Rows = [[1L]],
            Truncated = true,
        } };
        var editor = Editor(new FakeSession { Another = editorSession }, production: true);
        await RunAsync(editor, "SELECT * FROM big;");
        Assert.True(editor.HasMoreRows);

        await RunAsync(editor, "INSERT INTO t VALUES (1);");

        Assert.True(editor.HasMoreRows);
        Assert.DoesNotContain(editorSession.ExecutedSql, sql => sql.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Nothing was run.", editor.Summary);
    }

    [Fact]
    public async Task Input_UsesTheSqlFileDirectoryAsItsBase()
    {
        var editorSession = new FakeSession();
        var editor = Editor(new FakeSession { Another = editorSession });
        var inputPath = Path.Combine(_folder, "parts.sql");
        var sourcePath = Path.Combine(_folder, "main.sql");
        File.WriteAllText(inputPath, "INSERT INTO t VALUES (1);");
        File.WriteAllText(sourcePath, "INPUT 'parts.sql';");
        editor.Load(sourcePath);

        await RunAsync(editor, editor.Text);

        Assert.Equal(["INSERT INTO t VALUES (1)"], editorSession.ExecutedSql);
        Assert.Null(editor.ErrorMessage);
    }

    [Fact]
    public async Task InputWithoutAFilePath_ShowsTheEngineMessage()
    {
        var editor = Editor();

        await RunAsync(editor, "INPUT 'parts.sql';");

        Assert.Contains("full path", editor.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Shell_IsRefusedWithoutBeingSentToFirebird()
    {
        var editorSession = new FakeSession();
        var editor = Editor(new FakeSession { Another = editorSession });

        await RunAsync(editor, "SHELL;");

        Assert.Empty(editorSession.ExecutedSql);
        Assert.Null(editor.ErrorMessage);
        Assert.NotNull(editor.Summary);
    }

    private sealed class FakeScriptDatabases(ConnectionManager connections) : IScriptDatabases
    {
        public ScriptDatabase? ConnectResult { get; init; }
        public ScriptDatabase? CreateResult { get; init; }
        public List<ScriptConnectRequest> ConnectRequests { get; } = [];
        public List<ScriptCreateRequest> CreateRequests { get; } = [];
        public List<ActiveConnection> DropCalls { get; } = [];

        public Task<ScriptDatabase?> ConnectAsync(ScriptConnectRequest request, CancellationToken ct)
        {
            ConnectRequests.Add(request);
            return Task.FromResult(ConnectResult);
        }

        public Task<ScriptDatabase?> CreateAsync(ScriptCreateRequest request, CancellationToken ct)
        {
            CreateRequests.Add(request);
            return Task.FromResult(CreateResult);
        }

        public Task<bool> DropAsync(ActiveConnection connection, string name, CancellationToken ct)
        {
            DropCalls.Add(connection);
            connections.Disconnect(connection);
            return Task.FromResult(true);
        }
    }
}
