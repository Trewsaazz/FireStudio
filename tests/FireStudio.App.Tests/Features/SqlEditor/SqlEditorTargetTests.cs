using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SqlEditor;

// Where a SQL tab runs: following its database, moving to another one, and its saved state.
public sealed class SqlEditorTargetTests : IDisposable
{
    private readonly ConnectionManager _connections = new(NullLogger<ConnectionManager>.Instance);
    private readonly FakeDialogService _dialogs = new();
    private readonly List<SqlEditorViewModel> _editors = [];
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"firestudio-target-{Guid.NewGuid():N}");

    public SqlEditorTargetTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        foreach (var editor in _editors)
            editor.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private SqlEditorViewModel Track(SqlEditorViewModel editor)
    {
        _editors.Add(editor);
        return editor;
    }

    private static SqlEditorTarget Employee(Guid? savedId = null) =>
        new(savedId, "localhost", 3050, "C:/data/employee.fdb", "SYSDBA", "employee.fdb");

    private static SqlDatabaseChoice Choice(string name, ActiveConnection? connection, bool isCurrent = false) =>
        new(name, connection is not null, isCurrent, () => Task.FromResult(connection));

    [Fact]
    public void ATabMadeForATarget_WaitsDisconnected_ThenAttachesWhenItsDatabaseConnects()
    {
        var editor = Track(new SqlEditorViewModel(_connections, Employee(), 4, _dialogs));
        Assert.False(editor.IsConnected);
        Assert.Equal("SQL 4 (employee.fdb)", editor.Title);

        _connections.Add(new FakeSession("C:/data/other.fdb"));
        Assert.False(editor.IsConnected);

        var connection = _connections.Add(new FakeSession("C:/DATA/Employee.fdb"));
        Assert.Same(connection, editor.Connection);
    }

    [Fact]
    public void ATabMadeForATarget_AttachesAtOnceWhenItsDatabaseIsAlreadyOpen()
    {
        var connection = _connections.Add(new FakeSession());

        var editor = Track(new SqlEditorViewModel(_connections, Employee(), 1, _dialogs));

        Assert.Same(connection, editor.Connection);
    }

    [Fact]
    public void ASavedConnection_IsMatchedByItsId_EvenWhenItsSettingsChanged()
    {
        var id = Guid.NewGuid();
        var editor = Track(new SqlEditorViewModel(_connections, Employee(id), 1, _dialogs));

        var connection = _connections.Add(new FakeSession("C:/moved/employee.fdb"), id);

        Assert.Same(connection, editor.Connection);
    }

    [Fact]
    public void Target_RemembersTheDatabase_NeverThePassword()
    {
        var session = new FakeSession();
        session.Settings.Password = "secret";
        var id = Guid.NewGuid();
        var connection = _connections.Add(session, id);
        var editor = Track(new SqlEditorViewModel(_connections, connection, "employee.fdb", 1, _dialogs));

        Assert.Equal(new SqlEditorTarget(id, "localhost", 3050, "C:/data/employee.fdb", "SYSDBA", "employee.fdb"), editor.Target);
        Assert.DoesNotContain("secret", editor.Target.ToString());
    }

    [Fact]
    public async Task MoveTo_RunsTheTabOnAnotherDatabase()
    {
        var first = _connections.Add(new FakeSession("C:/data/a.fdb") { Another = new FakeSession("C:/data/a.fdb") });
        var otherEditorSession = new FakeSession("C:/data/b.fdb");
        var second = _connections.Add(new FakeSession("C:/data/b.fdb") { Another = otherEditorSession });
        var editor = Track(new SqlEditorViewModel(_connections, first, "a.fdb", 1, _dialogs));
        editor.DatabaseChoices = () => [Choice("a.fdb", first, isCurrent: true), Choice("b.fdb", second)];

        await editor.MoveToCommand.ExecuteAsync(editor.DatabaseChoices!()[1]);
        editor.Text = "select 1 from rdb$database";
        await editor.RunCommand.ExecuteAsync(null);

        Assert.Same(second, editor.Connection);
        Assert.Equal("b.fdb", editor.DatabaseName);
        Assert.Equal("SQL 1 (b.fdb)", editor.Title);
        Assert.True(editor.HasUnsavedChanges);
        Assert.Equal(["select 1 from rdb$database"], otherEditorSession.ExecutedSql);
        Assert.Equal("C:/data/b.fdb", editor.Target.Database);
    }

    [Fact]
    public async Task MoveTo_ADisconnectedDatabase_ConnectsItFirst_AndStaysIfThatIsCancelled()
    {
        var first = _connections.Add(new FakeSession("C:/data/a.fdb"));
        var editor = Track(new SqlEditorViewModel(_connections, first, "a.fdb", 1, _dialogs));
        var connects = 0;

        await editor.MoveToCommand.ExecuteAsync(new SqlDatabaseChoice("b.fdb", false, false, () =>
        {
            connects++;
            return Task.FromResult<ActiveConnection?>(null);
        }));

        Assert.Equal(1, connects);
        Assert.Same(first, editor.Connection);
        Assert.Equal("a.fdb", editor.DatabaseName);
    }

    [Fact]
    public async Task MoveTo_IsNotPossible_WhileATransactionIsOpen()
    {
        var first = _connections.Add(new FakeSession("C:/data/a.fdb"));
        var second = _connections.Add(new FakeSession("C:/data/b.fdb"));
        var editor = Track(new SqlEditorViewModel(_connections, first, "a.fdb", 1, _dialogs));
        editor.AutoCommit = false;
        editor.Text = "insert into t values (1)";
        await editor.RunCommand.ExecuteAsync(null);

        Assert.False(editor.CanMove);
        Assert.False(editor.MoveToCommand.CanExecute(Choice("b.fdb", second)));
        Assert.Equal("Commit or roll back the open transaction to move this tab to another database", editor.MoveTip);

        await editor.MoveToCommand.ExecuteAsync(Choice("b.fdb", second));
        Assert.Same(first, editor.Connection);
    }

    [Fact]
    public async Task MoveTo_ClosesTheShownResultsOpenQuery()
    {
        var editorSession = new FakeSession("C:/data/a.fdb") { Query = (_, _) => FirstBatch(true) };
        var first = _connections.Add(new FakeSession("C:/data/a.fdb") { Another = editorSession });
        var second = _connections.Add(new FakeSession("C:/data/b.fdb"));
        var editor = Track(new SqlEditorViewModel(_connections, first, "a.fdb", 1, _dialogs));
        editor.Text = "select * from big";
        await editor.RunCommand.ExecuteAsync(null);
        Assert.True(editor.HasMoreRows);

        await editor.MoveToCommand.ExecuteAsync(Choice("b.fdb", second));
        await first.Editor.WhenReleased;

        Assert.False(editor.HasMoreRows);
        Assert.Equal(1, editorSession.Cursors.Single().DisposeCount);
    }

    private static QueryResultData FirstBatch(bool truncated) => new()
    {
        Columns = [new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer }],
        Rows = [new object[] { 1L }],
        Truncated = truncated,
    };

    [Fact]
    public void SaveState_ThenRestore_GivesBackTheTab()
    {
        var connection = _connections.Add(new FakeSession());
        var editor = Track(new SqlEditorViewModel(_connections, connection, "employee.fdb", 3, _dialogs));
        editor.Text = "select 1";
        editor.CaretOffset = 4;
        editor.AutoCommit = false;
        editor.Isolation = TransactionIsolation.Snapshot;

        var state = editor.SaveState(isActive: true);
        var restored = Track(SqlEditorViewModel.Restore(_connections, state, _dialogs));

        Assert.Equal(3, restored.Number);
        Assert.Equal("select 1", restored.Text);
        Assert.Equal(4, restored.CaretOffset);
        Assert.False(restored.AutoCommit);
        Assert.Equal(TransactionIsolation.Snapshot, restored.Isolation);
        Assert.Equal(editor.Target, restored.Target);
        Assert.True(restored.HasChanges);
        Assert.True(state.IsActive);
    }

    [Fact]
    public void AFileTabWithoutChanges_SavesNoDraft_AndReadsTheFileAgainOnRestore()
    {
        var path = Path.Combine(_folder, "report.sql");
        File.WriteAllText(path, "select 1");
        var connection = _connections.Add(new FakeSession());
        var editor = Track(new SqlEditorViewModel(_connections, connection, "employee.fdb", 1, _dialogs));
        editor.Load(path);

        var state = editor.SaveState(isActive: false);
        File.WriteAllText(path, "select 2");
        var restored = Track(SqlEditorViewModel.Restore(_connections, state, _dialogs));

        Assert.Null(state.Draft);
        Assert.Equal(path, restored.FilePath);
        Assert.Equal("select 2", restored.Text);
        Assert.False(restored.HasChanges);
    }

    [Fact]
    public void AFileTabWithChanges_KeepsItsDraft_OverTheFile()
    {
        var path = Path.Combine(_folder, "report.sql");
        File.WriteAllText(path, "select 1");
        var connection = _connections.Add(new FakeSession());
        var editor = Track(new SqlEditorViewModel(_connections, connection, "employee.fdb", 1, _dialogs));
        editor.Load(path);
        editor.Text = "select 1 -- edited";

        var state = editor.SaveState(isActive: false);
        File.WriteAllText(path, "select 2");
        var restored = Track(SqlEditorViewModel.Restore(_connections, state, _dialogs));

        Assert.Equal("select 1 -- edited", restored.Text);
        Assert.True(restored.HasChanges);
        Assert.Equal("report.sql*", restored.Name + (restored.HasChanges ? "*" : ""));
    }

    [Fact]
    public void AFileThatIsGone_RestoresItsDraftOrAnEmptyTab_AndSaysSo()
    {
        var path = Path.Combine(_folder, "gone.sql");
        var state = new SqlTabState
        {
            Number = 2, FilePath = path, Draft = null, Target = Employee(),
        };

        var restored = Track(SqlEditorViewModel.Restore(_connections, state, _dialogs));

        Assert.Equal(path, restored.FilePath);
        Assert.Equal(string.Empty, restored.Text);
        Assert.StartsWith("Couldn't open gone.sql. ", restored.ErrorMessage);
    }

    [Fact]
    public void AFileThatExistsButCannotBeDecoded_RestoresWithoutItsPath_SoSaveCannotOverwriteIt()
    {
        var path = Path.Combine(_folder, "latin.sql");
        byte[] original = [.. "set names utf8;\nselect '"u8.ToArray(), 0xE9, .. "';"u8.ToArray()];
        File.WriteAllBytes(path, original);
        var state = new SqlTabState { Number = 2, FilePath = path, Draft = null, Target = Employee() };

        var restored = Track(SqlEditorViewModel.Restore(_connections, state, _dialogs));

        Assert.Null(restored.FilePath);
        Assert.Contains("not valid utf-8", restored.ErrorMessage);
        _dialogs.FileToSave = null; // Save asks where to put it: cancelled.
        Assert.False(restored.Save());
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void ScriptOptions_TrackDefaultsUntilCustomized_AndRoundTripInSession()
    {
        var connection = _connections.Add(new FakeSession());
        var editor = Track(new SqlEditorViewModel(_connections, connection, "employee.fdb", 1, _dialogs));
        var defaults = new AppSettings
        {
            ScriptMode = ScriptMode.OneTransaction,
            ScriptCommitEvery = 25,
        };

        editor.ApplyScriptDefaults(defaults);
        Assert.False(editor.HasCustomScriptOptions);
        Assert.Equal(ScriptMode.OneTransaction, editor.ScriptMode);
        Assert.Equal(25, editor.ScriptCommitEvery);
        Assert.Null(editor.SaveState(false).ScriptOptions);

        editor.ScriptOnError = ScriptOnError.Continue;
        Assert.True(editor.HasCustomScriptOptions);
        editor.ApplyScriptDefaults(defaults with { ScriptMode = ScriptMode.EachStatement });
        Assert.Equal(ScriptMode.OneTransaction, editor.ScriptMode);

        var restored = Track(SqlEditorViewModel.Restore(_connections, editor.SaveState(false), _dialogs));
        Assert.True(restored.HasCustomScriptOptions);
        Assert.Equal(ScriptOnError.Continue, restored.ScriptOnError);
        Assert.Equal(25, restored.ScriptCommitEvery);

        editor.ResetScriptOptionsCommand.Execute(null);
        Assert.False(editor.HasCustomScriptOptions);
        Assert.Equal(ScriptMode.EachStatement, editor.ScriptMode);
    }
}
