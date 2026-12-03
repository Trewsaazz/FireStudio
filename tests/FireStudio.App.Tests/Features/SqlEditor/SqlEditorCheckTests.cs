using FireStudio.App.Connections;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SqlEditor;

// Checking as you type in a SQL tab: when a pass runs, and what becomes of its result.
public sealed class SqlEditorCheckTests : IDisposable
{
    private readonly ConnectionManager _connections = new(NullLogger<ConnectionManager>.Instance);
    private readonly FakeSession _session = new();

    // The editor and checker sessions (OpenAnotherAsync hands out this one to both).
    private readonly FakeSession _another = new();
    private readonly SqlEditorViewModel _editor;

    public SqlEditorCheckTests()
    {
        _session.Another = _another;
        _another.Check = sql => sql.StartsWith("selec ", StringComparison.Ordinal)
            ? new SqlProblem { Kind = SqlProblemKind.Syntax, Line = 1, Column = 1, Message = "Dynamic SQL Error\nToken unknown - line 1, column 1\nselec" }
            : sql.Contains("from t", StringComparison.Ordinal)
                ? new SqlProblem { Kind = SqlProblemKind.UnknownObject, Line = 1, Column = 15, Message = "Table unknown\nT" }
                : null;
        var connection = _connections.Add(_session);
        _editor = new SqlEditorViewModel(_connections, connection, "employee.fdb", 1, new FakeDialogService()) { CheckDelay = TimeSpan.Zero };
    }

    public void Dispose() => _editor.Dispose();

    [Fact]
    public async Task Typing_ChecksTheText_AndShowsWhatIsWrong()
    {
        _editor.Text = "selec 1 from rdb$database";
        await _editor.WhenChecked;

        var problem = Assert.Single(_editor.Problems);
        Assert.Equal((0, 5), (problem.Start, problem.Length));
        Assert.Equal("Token unknown - line 1, column 1\nselec", problem.Message);
        Assert.Equal("1 problem", _editor.ProblemSummary);

        _editor.Text = "select 1 from rdb$database";
        await _editor.WhenChecked;
        Assert.Empty(_editor.Problems);
        Assert.Null(_editor.ProblemSummary);
    }

    [Fact]
    public async Task AResultForTextThatChangedMeanwhile_IsDropped()
    {
        _another.CheckGate = new TaskCompletionSource();
        _editor.Text = "selec 1 from rdb$database";
        var stale = _editor.WhenChecked;

        _editor.Text = "select 1 from rdb$database";
        _another.CheckGate.SetResult();
        await stale;
        await _editor.WhenChecked;

        Assert.Empty(_editor.Problems);
    }

    [Fact]
    public async Task TurnedOff_NothingIsChecked_AndProblemsGo()
    {
        _editor.Text = "selec 1 from rdb$database";
        await _editor.WhenChecked;
        Assert.Single(_editor.Problems);

        _editor.CheckAsYouType = false;
        _editor.Text = "selec 2 from rdb$database";
        await _editor.WhenChecked;

        Assert.Empty(_editor.Problems);
        Assert.Single(_another.CheckedSql);
    }

    [Fact]
    public async Task ADisconnectedTab_ChecksNothing()
    {
        _connections.Disconnect(_editor.Connection!);

        _editor.Text = "selec 1 from rdb$database";
        await _editor.WhenChecked;

        Assert.Empty(_editor.Problems);
        Assert.Empty(_another.CheckedSql);
    }

    [Fact]
    public async Task AfterARun_TheTextIsCheckedAgain()
    {
        _editor.Text = "select * from t";
        await _editor.WhenChecked;
        Assert.Single(_editor.Problems);

        _another.Check = _ => null; // The run created it.
        await _editor.RunCommand.ExecuteAsync(null);
        await _editor.WhenChecked;

        Assert.Empty(_editor.Problems);
    }

    [Fact]
    public async Task DdlRunInTheOpenTransaction_HidesUnknownObjects_UntilItEnds()
    {
        _editor.AutoCommit = false;
        _editor.Text = "create table t (i integer)";
        await _editor.RunCommand.ExecuteAsync(null);

        _editor.Text = "select * from t";
        await _editor.WhenChecked;
        Assert.Empty(_editor.Problems);

        await _editor.RollbackAsync();
        await _editor.WhenChecked;
        Assert.Single(_editor.Problems);
    }

    [Fact]
    public async Task WhenTheCheckerCannotConnect_CheckingPauses_AndSaysSo()
    {
        _another.Check = _ => throw new CoreException("too many connections", CoreErrorKind.Connection);

        _editor.Text = "selec 1 from rdb$database";
        await _editor.WhenChecked;

        Assert.Empty(_editor.Problems);
        Assert.Equal("Checking as you type is paused: too many connections", _editor.CheckStatus);
    }
}
