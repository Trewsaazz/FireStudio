using System.IO;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Scripts;

public sealed class ScriptRunnerCommandsTests
{
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;

    private static (FakeSession Session, SessionScriptConnection Connection) MakeConnection(
        string name = "main.fdb", bool isProduction = false)
    {
        var session = new FakeSession(name);
        var connection = new SessionScriptConnection(session, name, isProduction, ownsSession: false);
        return (session, connection);
    }

    private static QueryResultData Rows(int count) => new()
    {
        Columns = [new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer }],
        Rows = Enumerable.Range(1, count).Select(i => new object?[] { (long)i }).ToList(),
        Truncated = false,
        StatementType = ResultStatementType.Select,
    };

    [Fact]
    public async Task SetAutoDdl_TogglesDdlInOwnTransaction_AndIsNotedInEachStatement()
    {
        var (session1, conn1) = MakeConnection();
        var runner1 = new ScriptRunner(new FakeScriptHost(), new ScriptOptions { Mode = ScriptMode.OneTransaction });

        var outcome1 = await runner1.RunAsync(conn1,
            new ScriptSource.Text("set autoddl on; create table a (id int); set autoddl off; create table b (id int);"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome1.End);
        Assert.True(outcome1.DdlCommittedOnItsOwn);
        Assert.Equal(["create table a (id int)"], session1.ExecutedSql);
        Assert.Equal([false], session1.LastTransaction!.DdlInOwnTransaction);
        Assert.Equal(ScriptEntryStatus.Succeeded, runner1.Log[0].Status);
        Assert.Equal(ScriptEntryOutcome.Command, runner1.Log[0].Outcome);

        var (_, conn2) = MakeConnection();
        var runner2 = new ScriptRunner(new FakeScriptHost(), new ScriptOptions { Mode = ScriptMode.EachStatement });
        var outcome2 = await runner2.RunAsync(conn2, new ScriptSource.Text("set autoddl on;"), null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome2.End);
        Assert.Equal(ScriptEntryStatus.Noted, Assert.Single(runner2.Log).Status);
        Assert.Equal(Strings.Script_AutoDdlNoEffect, runner2.Log[0].Message);
    }

    [Fact]
    public async Task SetBail_ChangesOnErrorPolicyForRemainingStatements()
    {
        var (session, conn) = MakeConnection();
        session.Query = (sql, _) => sql.Contains("bad", StringComparison.Ordinal)
            ? throw new CoreException("bad", CoreErrorKind.Database)
            : FakeSession.DefaultQueryResult(sql);
        var runner = new ScriptRunner(new FakeScriptHost(), new ScriptOptions { Mode = ScriptMode.EachStatement, OnError = ScriptOnError.Stop });

        var outcome = await runner.RunAsync(conn,
            new ScriptSource.Text("set bail off; bad 1; select 1; set bail on; bad 2; select 2;"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Stopped, outcome.End);
        Assert.Equal(2, outcome.Failed);
        Assert.Equal(3, outcome.Completed); // set bail off, select 1, set bail on
        Assert.DoesNotContain("select 2", session.ExecutedSql);
    }

    [Fact]
    public async Task SetNames_FeedsLaterConnectAndCreateDatabase()
    {
        var (_, conn1) = MakeConnection();
        var (_, conn2) = MakeConnection("b.fdb");
        var host = new FakeScriptHost
        {
            ConnectHandler = _ => conn2,
            CreateHandler = _ => conn2,
        };
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement });

        await runner.RunAsync(conn1,
            new ScriptSource.Text("set names WIN1252; connect 'C:/db/b.fdb'; create database 'C:/db/c.fdb';"),
            null, Token);

        Assert.Equal("WIN1252", Assert.Single(host.ConnectRequests).Charset);
        Assert.Equal("WIN1252", Assert.Single(host.CreateRequests).Charset);
    }

    [Fact]
    public async Task SetSqlDialect_Accepts3_AndFailsOnOthers()
    {
        var (_, conn) = MakeConnection();
        var runner1 = new ScriptRunner(new FakeScriptHost(), new ScriptOptions { Mode = ScriptMode.EachStatement });
        var outcome1 = await runner1.RunAsync(conn, new ScriptSource.Text("set sql dialect 3;"), null, Token);
        Assert.Equal(ScriptRunEnd.Completed, outcome1.End);
        Assert.Equal(ScriptEntryStatus.Noted, Assert.Single(runner1.Log).Status);

        var runner2 = new ScriptRunner(new FakeScriptHost(), new ScriptOptions { Mode = ScriptMode.EachStatement, OnError = ScriptOnError.Stop });
        var outcome2 = await runner2.RunAsync(conn, new ScriptSource.Text("set sql dialect 1;"), null, Token);
        Assert.Equal(ScriptRunEnd.Stopped, outcome2.End);
        Assert.Equal(ScriptEntryStatus.Failed, outcome2.FirstFailure!.Status);
        Assert.Equal(string.Format(Strings.Script_DialectNotSupported, 1), outcome2.FirstFailure.Message);
    }

    [Fact]
    public async Task SetMaxRows_ChangesRowsPerResult_AndZeroRestoresDefault()
    {
        var (session, conn) = MakeConnection();
        List<int> seen = [];
        session.Query = (_, maxRows) =>
        {
            seen.Add(maxRows);
            return Rows(1);
        };
        var runner = new ScriptRunner(new FakeScriptHost(), new ScriptOptions { Mode = ScriptMode.EachStatement, RowsPerResult = 500 });

        await runner.RunAsync(conn,
            new ScriptSource.Text("select 1; set maxrows 25; select 2; set rowcount 0; select 3;"),
            null, Token);

        Assert.Equal([500, 25, 500], seen);
    }

    [Fact]
    public async Task DisplayOutputRefusedAndMalformed_LogExpectedStatuses()
    {
        var (_, conn) = MakeConnection();
        var runner = new ScriptRunner(new FakeScriptHost(), new ScriptOptions { Mode = ScriptMode.EachStatement, OnError = ScriptOnError.Continue });

        var outcome = await runner.RunAsync(conn,
            new ScriptSource.Text("show tables; set list on; output 'out.txt'; shell 'dir'; set maxrows -1;", BaseDirectory: Path.GetTempPath()),
            null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome.End);
        Assert.Equal(3, outcome.Completed); // show, set list, output
        Assert.Equal(1, outcome.Failed);    // set maxrows -1
        Assert.Equal(
            [ScriptEntryStatus.Noted, ScriptEntryStatus.Noted, ScriptEntryStatus.Succeeded, ScriptEntryStatus.Refused, ScriptEntryStatus.Failed],
            runner.Log.Select(e => e.Status));
        Assert.Equal(string.Format(Strings.Script_DisplayCommandSkipped, "show tables"), runner.Log[0].Message);
        Assert.Equal(Path.Combine(Path.GetTempPath(), "out.txt"), runner.Log[2].Message);
        Assert.Null(runner.Log[4].Error);
    }

    [Fact]
    public async Task Input_ResolvesRelativePaths_PreservesAutoDdlAndTerminator_AndRejectsLoopsAndMissingBase()
    {
        var (_, conn) = MakeConnection();
        var root = Path.GetFullPath(@"C:\scripts");
        var subPath = Path.Combine(root, "sub", "one.sql");
        var twoPath = Path.Combine(root, "sub", "two.sql");
        var host = new FakeScriptHost();
        host.Files[subPath] = "set autoddl on;\ninput 'two.sql';";
        host.Files[twoPath] = "create table from_two (id int);";

        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.OneTransaction });
        var outcome = await runner.RunAsync(conn,
            new ScriptSource.Text("input 'sub/one.sql'; create table after_input (id int);", BaseDirectory: root),
            null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome.End);
        Assert.True(outcome.DdlCommittedOnItsOwn);
        Assert.Equal(5, outcome.Completed); // input one, set autoddl, input two, create two, create after
        Assert.Equal(twoPath, runner.Log[3].Statement!.File);

        // Relative without base directory fails.
        var runnerNoBase = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement, OnError = ScriptOnError.Stop });
        var noBaseOutcome = await runnerNoBase.RunAsync(conn, new ScriptSource.Text("input 'sub/one.sql';"), null, Token);
        Assert.Equal(ScriptRunEnd.Stopped, noBaseOutcome.End);
        Assert.Equal(Strings.Script_InputNeedsFullPath, noBaseOutcome.FirstFailure!.Message);

        // Loop is refused with chain.
        var aPath = Path.Combine(root, "a.sql");
        var bPath = Path.Combine(root, "b.sql");
        host.Files[aPath] = "input 'b.sql';";
        host.Files[bPath] = "input 'a.sql';";
        var runnerLoop = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement, OnError = ScriptOnError.Stop });
        var loopOutcome = await runnerLoop.RunAsync(conn, new ScriptSource.File(aPath), null, Token);
        Assert.Equal(ScriptRunEnd.Stopped, loopOutcome.End);
        Assert.Contains("a.sql → b.sql → a.sql", loopOutcome.FirstFailure!.Message, StringComparison.Ordinal);

        // Missing file IOException fails and obeys policy.
        var runnerIo = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement, OnError = ScriptOnError.Stop });
        var ioOutcome = await runnerIo.RunAsync(conn, new ScriptSource.Text("input 'missing.sql';", BaseDirectory: root), null, Token);
        Assert.Equal(ScriptRunEnd.Stopped, ioOutcome.End);
        Assert.Equal(ScriptEntryStatus.Failed, ioOutcome.FirstFailure!.Status);
    }

    [Fact]
    public async Task Input_CarriesTerminatorIntoIncludedFile()
    {
        var (session, conn) = MakeConnection();
        var root = Path.GetFullPath(@"C:\scripts");
        var subPath = Path.Combine(root, "proc.sql");
        var host = new FakeScriptHost();
        host.Files[subPath] = "create procedure p as begin exit; end^";

        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement });
        var outcome = await runner.RunAsync(conn,
            new ScriptSource.Text("set term ^ ;\ninput 'proc.sql'^", BaseDirectory: root),
            null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome.End);
        Assert.Equal(["create procedure p as begin exit; end"], session.ExecutedSql);
    }

    [Fact]
    public async Task Connect_SwitchesConnection_ResetsAutoDdl_AndAsksToEndOpenTransactionWithWork()
    {
        var (s1, conn1) = MakeConnection("first.fdb");
        var (s2, conn2) = MakeConnection("second.fdb");
        var host = new FakeScriptHost
        {
            DefaultEndChoice = EndChoice.Commit,
            ConnectHandler = _ => conn2,
        };
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.IsqlCompatible, OnError = ScriptOnError.Stop });

        var outcome = await runner.RunAsync(conn1,
            new ScriptSource.Text("set autoddl off; insert into a values (1); connect 'C:/db/second.fdb'; create table b (id int);"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome.End);
        Assert.Same(conn2, outcome.Connection);
        Assert.Single(host.EndQuestions);
        Assert.False(host.EndQuestions[0].AllowLeaveOpen);
        Assert.True(s1.LastTransaction!.Committed);
        // AUTODDL reset to IsqlCompatible default (ON) on the new connection.
        Assert.True(outcome.DdlCommittedOnItsOwn);
        Assert.Equal(["create table b (id int)"], s2.ExecutedSql);
        Assert.Null(s2.LastTransaction);
    }

    [Fact]
    public async Task Connect_ToProductionFromNonProduction_AsksConfirmProductionRun()
    {
        var (_, conn1) = MakeConnection("dev.fdb", isProduction: false);
        var (_, prod) = MakeConnection("prod.fdb", isProduction: true);
        var host = new FakeScriptHost
        {
            ConnectHandler = _ => prod,
            ProductionRunAnswer = false,
        };
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement });

        var outcome = await runner.RunAsync(conn1,
            new ScriptSource.Text("connect 'C:/db/prod.fdb'; select 1;"),
            null, Token);

        Assert.Single(host.ProductionRunCalls);
        Assert.Same(prod, host.ProductionRunCalls[0].Connection);
        Assert.Equal(ScriptRunEnd.Cancelled, outcome.End);
    }

    [Fact]
    public async Task CreateDatabase_UsesDefaultPageSize16384_AndFailsOnUnsupportedClauses()
    {
        var (_, conn1) = MakeConnection("first.fdb");
        var (s2, conn2) = MakeConnection("new.fdb");
        var host = new FakeScriptHost { CreateHandler = _ => conn2 };

        var runner1 = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement });
        var outcome1 = await runner1.RunAsync(conn1,
            new ScriptSource.Text("create database 'C:/db/new.fdb' user 'sysdba'; insert into t values (1);"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome1.End);
        Assert.Same(conn2, outcome1.Connection);
        Assert.Equal(16384, Assert.Single(host.CreateRequests).PageSize);
        Assert.Equal(["insert into t values (1)"], s2.ExecutedSql);

        var runner2 = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement, OnError = ScriptOnError.Stop });
        var outcome2 = await runner2.RunAsync(conn1,
            new ScriptSource.Text("create database 'C:/db/bad.fdb' length 1000 pages;"),
            null, Token);
        Assert.Equal(ScriptRunEnd.Stopped, outcome2.End);
        Assert.Equal(ScriptEntryStatus.Failed, outcome2.FirstFailure!.Status);
    }

    [Fact]
    public async Task DropDatabase_RefusedOnProduction_ClearsConnectionOnSuccess_AndSqlAfterwardsFails()
    {
        var (_, prod) = MakeConnection("prod.fdb", isProduction: true);
        var host = new FakeScriptHost { ProductionRunAnswer = true };
        var runner1 = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement });
        var outcome1 = await runner1.RunAsync(prod, new ScriptSource.Text("drop database;"), null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome1.End);
        Assert.Equal(ScriptEntryStatus.Refused, Assert.Single(runner1.Log).Status);
        Assert.Empty(host.DropCalls);

        var (_, conn) = MakeConnection("temp.fdb");
        var runner2 = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement, OnError = ScriptOnError.Continue });
        var outcome2 = await runner2.RunAsync(conn,
            new ScriptSource.Text("drop database; select 1;"),
            null, Token);

        Assert.Null(outcome2.Connection);
        Assert.Single(host.DropCalls);
        Assert.Equal(ScriptEntryStatus.Succeeded, runner2.Log[0].Status);
        Assert.Equal(ScriptEntryStatus.Failed, runner2.Log[1].Status);
        Assert.Equal(Strings.Script_NoDatabase, runner2.Log[1].Message);
    }

    [Fact]
    public async Task ExitCommits_AndQuitRollsBack_ThenBothEndScriptEarly()
    {
        var (s1, conn1) = MakeConnection();
        var host = new FakeScriptHost();
        var runner1 = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.OneTransaction });
        var outcome1 = await runner1.RunAsync(conn1,
            new ScriptSource.Text("insert into t values (1); exit; insert into t values (2);"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Exited, outcome1.End);
        Assert.Equal(ScriptEndAction.Committed, outcome1.EndAction);
        Assert.True(s1.LastTransaction!.Committed);
        Assert.Equal(["insert into t values (1)"], s1.LastTransaction.ExecutedSql);

        var (s2, conn2) = MakeConnection();
        var runner2 = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.OneTransaction });
        var outcome2 = await runner2.RunAsync(conn2,
            new ScriptSource.Text("insert into t values (1); quit; insert into t values (2);"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Exited, outcome2.End);
        Assert.Equal(ScriptEndAction.RolledBack, outcome2.EndAction);
        Assert.True(s2.LastTransaction!.RolledBack);
        Assert.Equal(["insert into t values (1)"], s2.LastTransaction.ExecutedSql);
    }
}
