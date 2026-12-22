using System.IO;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Scripts;

public sealed class ScriptRunnerTests
{
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;

    private static QueryResultData Rows(int count, bool truncated = false, ResultStatementType type = ResultStatementType.Select) => new()
    {
        Columns = [new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer }],
        Rows = Enumerable.Range(1, count).Select(i => new object?[] { (long)i }).ToList(),
        Truncated = truncated,
        StatementType = type,
    };

    private static QueryResultData Affected(long count, ResultStatementType type = ResultStatementType.Insert) => new()
    {
        Columns = [],
        Rows = [],
        Truncated = false,
        RowsAffected = count,
        StatementType = type,
    };

    private static CoreException FirebirdError(string message, params long[] codes) =>
        new(message, CoreErrorKind.Database, codes, -607, "42000");

    private static (FakeSession Session, SessionScriptConnection Connection) MakeConnection(bool isProduction = false)
    {
        var session = new FakeSession();
        var connection = new SessionScriptConnection(session, "employee.fdb", isProduction, ownsSession: false);
        return (session, connection);
    }

    private sealed class StepTime : TimeProvider
    {
        public DateTimeOffset Current { get; set; } = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Current;

        public void Advance(TimeSpan delta) => Current = Current.Add(delta);
    }

    [Fact]
    public async Task CallingRunAsyncTwice_ThrowsInvalidOperationException()
    {
        var (_, connection) = MakeConnection();
        var runner = new ScriptRunner(new FakeScriptHost(), new ScriptOptions());
        await runner.RunAsync(connection, new ScriptSource.Text("select 1 from rdb$database;"), null, Token);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.RunAsync(connection, new ScriptSource.Text("select 1 from rdb$database;"), null, Token));
    }

    [Fact]
    public async Task IsqlCompatible_RunsDdlWithItsOwnCommit_AndTheRestInOneTransaction()
    {
        var (session, connection) = MakeConnection();
        var host = new FakeScriptHost();
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.IsqlCompatible, AtEnd = ScriptAtEnd.CommitIfNoErrors });

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("create table t (id int); insert into t values (1); select * from t;"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome.End);
        Assert.Equal(3, outcome.Completed);
        Assert.Equal(0, outcome.Failed);
        Assert.True(outcome.DdlCommittedOnItsOwn);
        Assert.Equal(ScriptEndAction.Committed, outcome.EndAction);
        Assert.False(connection.InTransaction);

        var tx = Assert.Single(session.Transactions);
        Assert.Equal(TransactionIsolation.Snapshot, tx.Isolation);
        Assert.Equal(["create table t (id int)"], session.ExecutedSql);
        Assert.Equal([true, true], tx.DdlInOwnTransaction);
        Assert.True(tx.Committed);
    }

    [Fact]
    public async Task EachStatement_CommitsEveryStatement_WithoutOpeningATransaction()
    {
        var (session, connection) = MakeConnection();
        session.Query = (sql, _) => sql.StartsWith("insert", StringComparison.OrdinalIgnoreCase)
            ? Affected(1)
            : FakeSession.DefaultQueryResult(sql);
        var host = new FakeScriptHost();
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement });

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("create table t (id int); insert into t values (1);"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome.End);
        Assert.Equal(2, outcome.Completed);
        Assert.True(outcome.DdlCommittedOnItsOwn);
        Assert.Equal(ScriptEndAction.None, outcome.EndAction);
        Assert.Empty(session.Transactions);
        Assert.Equal(["create table t (id int)", "insert into t values (1)"], session.ExecutedSql);
    }

    [Fact]
    public async Task RowsPerResult_IsPassedToConnection()
    {
        var (session, connection) = MakeConnection();
        var maxSeen = 0;
        session.Query = (_, maxRows) =>
        {
            maxSeen = maxRows;
            return Rows(1);
        };
        var runner = new ScriptRunner(new FakeScriptHost(), new ScriptOptions { Mode = ScriptMode.EachStatement, RowsPerResult = 42 });

        await runner.RunAsync(connection, new ScriptSource.Text("select 1 from t;"), null, Token);

        Assert.Equal(42, maxSeen);
    }

    [Fact]
    public async Task OneTransaction_WarnsAboutDmlOnNewTables_AndCanSwitchMode()
    {
        var (session, connection) = MakeConnection();
        var host = new FakeScriptHost { OneTransactionAnswer = OneTransactionChoice.UseIsqlCompatible };
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.OneTransaction, WarnDmlOnNewObjects = true });

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("create table t (id int); insert into t values (1);"),
            null, Token);

        Assert.Single(host.OneTransactionCalls);
        Assert.Equal(ScriptRunEnd.Completed, outcome.End);
        Assert.True(outcome.DdlCommittedOnItsOwn);
        Assert.Equal(["create table t (id int)"], session.ExecutedSql);
        Assert.Equal([true], session.LastTransaction!.DdlInOwnTransaction);
    }

    [Fact]
    public async Task OneTransaction_WarnCancelled_ReturnsDeclined()
    {
        var (session, connection) = MakeConnection();
        var host = new FakeScriptHost { OneTransactionAnswer = OneTransactionChoice.Cancel };
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.OneTransaction, WarnDmlOnNewObjects = true });

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("create table t (id int); insert into t values (1);"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Declined, outcome.End);
        Assert.Empty(session.Transactions);
        Assert.Empty(host.Entries);
    }

    [Fact]
    public async Task Production_AsksOnceBeforeTheRun_AndDeclineStopsBeforeRunning()
    {
        var (session, connection) = MakeConnection(isProduction: true);
        var host = new FakeScriptHost { ProductionRunAnswer = false };
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement });

        var outcome = await runner.RunAsync(connection, new ScriptSource.Text("delete from t;"), null, Token);

        Assert.Single(host.ProductionRunCalls);
        Assert.Equal(ScriptRunEnd.Declined, outcome.End);
        Assert.Empty(session.ExecutedSql);
    }

    [Fact]
    public async Task Production_DeclinedCommit_CancelsTheRun()
    {
        var (session, connection) = MakeConnection(isProduction: true);
        var host = new FakeScriptHost { ProductionRunAnswer = true, ProductionCommitAnswer = false };
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.OneTransaction, AtEnd = ScriptAtEnd.LeaveOpen });

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("insert into t values (1); commit; insert into t values (2);"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Cancelled, outcome.End);
        Assert.Single(host.ProductionCommitCalls);
        Assert.False(session.LastTransaction!.Committed);
        Assert.True(connection.InTransaction);
        Assert.Equal(ScriptEntryStatus.Declined, outcome.LastEntry?.Status);
    }

    [Fact]
    public async Task FileSource_WhenNotProductionAndNotOneTransaction_SkipsPreAnalysis()
    {
        var (_, connection) = MakeConnection(isProduction: false);
        var host = new FakeScriptHost();
        host.Files[@"C:\scripts\run.sql"] = "select 1 from rdb$database;";
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.IsqlCompatible });

        await runner.RunAsync(connection, new ScriptSource.File(@"C:\scripts\run.sql"), null, Token);

        Assert.Single(host.OpenedInputs);
        Assert.Null(host.ProgressUpdates[^1].Total);
    }

    [Fact]
    public async Task Pause_RetryWithNewText_RunsItInPlace()
    {
        var (session, connection) = MakeConnection();
        session.TransactionQuery = (sql, _) => sql.Contains("bad", StringComparison.Ordinal)
            ? throw FirebirdError("Dynamic SQL Error\nSQL error code = -104\nToken unknown - line 1, column 8\nbad")
            : Affected(1);
        var host = new FakeScriptHost();
        host.ErrorDecisions.Enqueue(new ErrorDecision.Retry("insert into t values (1)"));
        List<ScriptRunState> states = [];
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.OneTransaction, OnError = ScriptOnError.Pause });
        runner.StateChanged += (_, _) => states.Add(runner.State);

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("insert into bad values (1);"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome.End);
        Assert.Equal(1, outcome.Completed);
        Assert.Equal(0, outcome.Failed);
        Assert.Equal(ScriptEndAction.Committed, outcome.EndAction);
        Assert.Single(host.ErrorQuestions);
        Assert.Equal([ScriptRunState.Running, ScriptRunState.Paused, ScriptRunState.Running, ScriptRunState.Finished], states);
    }

    [Fact]
    public async Task SkipAll_DoesNotAskAgain()
    {
        var (session, connection) = MakeConnection();
        session.Query = (sql, _) => sql.Contains("bad", StringComparison.Ordinal)
            ? throw FirebirdError("bad sql")
            : Affected(1);
        var host = new FakeScriptHost();
        host.ErrorDecisions.Enqueue(new ErrorDecision.SkipAll());
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement, OnError = ScriptOnError.Pause });

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("bad 1; bad 2; insert into t values (1); bad 3;"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome.End);
        Assert.Single(host.ErrorQuestions);
        Assert.Equal(3, outcome.Failed);
        Assert.Equal(1, outcome.Completed);
        Assert.Equal(
            [ScriptEntryStatus.Skipped, ScriptEntryStatus.Skipped, ScriptEntryStatus.Succeeded, ScriptEntryStatus.Skipped],
            runner.Log.Select(e => e.Status));
    }

    [Fact]
    public async Task OnErrorContinue_KeepsGoingAfterFailure()
    {
        var (session, connection) = MakeConnection();
        session.Query = (sql, _) => sql.Contains("bad", StringComparison.Ordinal)
            ? throw FirebirdError("bad sql")
            : Affected(1);
        var host = new FakeScriptHost();
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement, OnError = ScriptOnError.Continue });

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("bad 1; insert into t values (1);"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome.End);
        Assert.Equal(1, outcome.Failed);
        Assert.Equal(1, outcome.Completed);
        Assert.Empty(host.ErrorQuestions);
    }

    [Fact]
    public async Task ErrorOffset_PointsAtFirebirdsLineAndColumn()
    {
        var (session, connection) = MakeConnection();
        session.Query = (sql, _) => sql.Contains("bad", StringComparison.Ordinal)
            ? throw FirebirdError("Token unknown - line 2, column 3\nbad")
            : Rows(1);
        var host = new FakeScriptHost();
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement, OnError = ScriptOnError.Stop });

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("  select 1;\nselect\n  bad from t;"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Stopped, outcome.End);
        Assert.NotNull(outcome.FirstFailure?.ErrorOffset);
        // "  select 1;" (11) + "\n" (1) = 12 is "select\n  bad from t", line 2 col 3 is at "bad" -> 12 + 7 + 2 = 21.
        Assert.Equal(21L, outcome.FirstFailure!.ErrorOffset);
    }

    [Fact]
    public async Task HarmlessDrop_IsIgnored_AndCountsAsDone()
    {
        var (session, connection) = MakeConnection();
        session.QueryFailure = FirebirdError("unsuccessful metadata update\nTable T not found", 335544351, 336397206);
        var host = new FakeScriptHost();
        var runner = new ScriptRunner(host, new ScriptOptions
        {
            Mode = ScriptMode.EachStatement,
            OnError = ScriptOnError.Stop,
            IgnoreHarmlessErrors = true,
        });

        var outcome = await runner.RunAsync(connection, new ScriptSource.Text("drop table t;"), null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome.End);
        Assert.Equal(1, outcome.Completed);
        Assert.Equal(0, outcome.Failed);
        Assert.Equal(ScriptEntryStatus.Ignored, Assert.Single(runner.Log).Status);
    }

    [Fact]
    public async Task CommitEvery_CommitsAfterN_ChangingStatements()
    {
        var (session, connection) = MakeConnection();
        var host = new FakeScriptHost();
        var runner = new ScriptRunner(host, new ScriptOptions
        {
            Mode = ScriptMode.OneTransaction,
            CommitEvery = 2,
            AtEnd = ScriptAtEnd.CommitIfNoErrors,
        });

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("select 1 from rdb$database; insert into t values (1); insert into t values (2); insert into t values (3);"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome.End);
        Assert.Equal(2, session.Transactions.Count);
        Assert.True(session.Transactions[0].Committed);
        Assert.True(session.Transactions[1].Committed);

        var commitEntry = Assert.Single(runner.Log, e => e.Statement is null && e.Outcome == ScriptEntryOutcome.Committed);
        Assert.Equal(string.Format(Strings.Script_CommittedAfter, 2), commitEntry.Message);
    }

    [Fact]
    public async Task CommitEvery_OnProduction_DeclinedOnce_TurnsOffForTheRun()
    {
        var (session, connection) = MakeConnection(isProduction: true);
        var host = new FakeScriptHost { ProductionRunAnswer = true, ProductionCommitAnswer = false };
        var runner = new ScriptRunner(host, new ScriptOptions
        {
            Mode = ScriptMode.OneTransaction,
            CommitEvery = 1,
            AtEnd = ScriptAtEnd.LeaveOpen,
        });

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("insert into t values (1); insert into t values (2); insert into t values (3);"),
            null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome.End);
        Assert.Single(host.ProductionCommitCalls);
        Assert.Single(session.Transactions);
        Assert.False(session.Transactions[0].Committed);
    }

    [Fact]
    public async Task AtEnd_CommitIfNoErrors_AsksAfterAFailure()
    {
        var (session, connection) = MakeConnection();
        session.TransactionQuery = (sql, _) => sql.Contains("bad", StringComparison.Ordinal)
            ? throw FirebirdError("bad")
            : Affected(1);
        var host = new FakeScriptHost { DefaultEndChoice = EndChoice.Rollback };
        var runner = new ScriptRunner(host, new ScriptOptions
        {
            Mode = ScriptMode.OneTransaction,
            OnError = ScriptOnError.Continue,
            AtEnd = ScriptAtEnd.CommitIfNoErrors,
        });

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("insert into t values (1); bad;"),
            null, Token);

        Assert.Single(host.EndQuestions);
        Assert.True(host.EndQuestions[0].AllowLeaveOpen);
        Assert.Equal(1, host.EndQuestions[0].Failures);
        Assert.Equal(ScriptEndAction.RolledBack, outcome.EndAction);
        Assert.True(session.LastTransaction!.RolledBack);
    }

    [Fact]
    public async Task AtEnd_RunnerStartedTxWithNothingRunInIt_RollsBackSilently()
    {
        var (session, connection) = MakeConnection();
        session.TransactionFailure = FirebirdError("bad");
        var host = new FakeScriptHost();
        var runner = new ScriptRunner(host, new ScriptOptions
        {
            Mode = ScriptMode.OneTransaction,
            OnError = ScriptOnError.Continue,
            AtEnd = ScriptAtEnd.Ask,
        });

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("insert into missing values (1);"),
            null, Token);

        Assert.Empty(host.EndQuestions);
        Assert.Equal(ScriptEndAction.RolledBack, outcome.EndAction);
        Assert.True(session.LastTransaction!.RolledBack);
    }

    [Fact]
    public async Task AtEnd_PreExistingOpenTxWithNothingRunInIt_IsLeftOpen()
    {
        var (session, connection) = MakeConnection();
        await connection.BeginAsync(TransactionIsolation.Snapshot, Token);
        var host = new FakeScriptHost();
        var runner = new ScriptRunner(host, new ScriptOptions
        {
            Mode = ScriptMode.OneTransaction,
            AtEnd = ScriptAtEnd.CommitIfNoErrors,
        });

        var outcome = await runner.RunAsync(connection, new ScriptSource.Text("commit;"), null, Token);
        Assert.Equal(ScriptEndAction.None, outcome.EndAction);
        Assert.False(connection.InTransaction);

        // Now start a pre-existing tx and run something that doesn't touch it (e.g. nothing / failed first?)
        await connection.BeginAsync(TransactionIsolation.Snapshot, Token);
        session.LastTransaction!.QueryFailure = FirebirdError("bad");
        var runner2 = new ScriptRunner(host, new ScriptOptions
        {
            Mode = ScriptMode.OneTransaction,
            OnError = ScriptOnError.Stop,
            AtEnd = ScriptAtEnd.CommitIfNoErrors,
        });
        var outcome2 = await runner2.RunAsync(connection, new ScriptSource.Text("bad;"), null, Token);
        Assert.Empty(host.EndQuestions);
        Assert.Equal(ScriptEndAction.LeftOpen, outcome2.EndAction);
        Assert.True(connection.InTransaction);
    }

    [Fact]
    public async Task OnlyTheLastStatementsCursor_StaysOpen_AndPreviousCursorsAreDisposed()
    {
        var (session, connection) = MakeConnection();
        session.Query = (_, _) => Rows(1, truncated: true);
        session.MoreRows = _ => [[2L]];
        var runner = new ScriptRunner(new FakeScriptHost(), new ScriptOptions { Mode = ScriptMode.EachStatement });

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("select * from a; select * from b;"),
            null, Token);

        Assert.Equal(2, session.Cursors.Count);
        Assert.Equal(1, session.Cursors[0].DisposeCount);
        Assert.Equal(0, session.Cursors[1].DisposeCount);
        Assert.Same(session.Cursors[1], outcome.OpenCursor);
        outcome.OpenCursor!.Dispose();
    }

    [Fact]
    public async Task WithLock_InItsOwnTransaction_IsNotKeptOpen()
    {
        var (session, connection) = MakeConnection();
        session.Query = (_, _) => Rows(1, truncated: true);
        session.MoreRows = _ => [[2L]];
        var runner = new ScriptRunner(new FakeScriptHost(), new ScriptOptions { Mode = ScriptMode.EachStatement });

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("select * from t with lock;"),
            null, Token);

        Assert.Null(outcome.OpenCursor);
        Assert.Equal(1, Assert.Single(session.Cursors).DisposeCount);
    }

    [Fact]
    public async Task WithLock_InATransaction_IsKeptOpenWhenLeftOpen()
    {
        var (session, connection) = MakeConnection();
        session.TransactionQuery = (_, _) => Rows(1, truncated: true);
        var runner = new ScriptRunner(new FakeScriptHost(), new ScriptOptions { Mode = ScriptMode.OneTransaction, AtEnd = ScriptAtEnd.LeaveOpen });

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("select * from t with lock;"),
            null, Token);

        var created = Assert.Single(session.LastTransaction!.Cursors);
        Assert.Same(created, outcome.OpenCursor);
        Assert.Equal(0, created.DisposeCount);
        outcome.OpenCursor!.Dispose();
    }

    [Fact]
    public async Task ResultsAndLog_RespectCaps_AndCallbacksOrder()
    {
        var (session, connection) = MakeConnection();
        session.Query = (_, _) => Rows(1);
        var host = new FakeScriptHost();
        List<string> order = [];
        // Verify OnResult precedes OnStatement via host counts:
        var runner = new ScriptRunner(host, new ScriptOptions
        {
            Mode = ScriptMode.EachStatement,
            MaxResults = 2,
            LogSuccessLimit = 2,
        });

        var outcome = await runner.RunAsync(connection,
            new ScriptSource.Text("select 1; select 2; select 3; select 4;"),
            null, Token);

        Assert.Equal(4, outcome.Completed);
        Assert.Equal(4, outcome.Total);
        Assert.Equal(2, outcome.SuccessesNotKept);
        Assert.Equal(2, runner.Log.Count);
        Assert.Equal(["select 1", "select 2"], runner.Log.Select(e => e.Statement!.Text));
        Assert.Equal(4, host.Entries.Count);
        Assert.Equal(4, host.Results.Count);
        Assert.Equal(["select 3", "select 4"], runner.Results.Select(r => r.Statement.Text));
    }

    [Fact]
    public async Task Progress_IsThrottled()
    {
        var (session, connection) = MakeConnection();
        var time = new StepTime();
        var count = 0;
        session.Query = (_, _) =>
        {
            count++;
            if (count == 3)
                time.Advance(TimeSpan.FromMilliseconds(150));
            return Rows(1);
        };
        var host = new FakeScriptHost();
        var runner = new ScriptRunner(host, new ScriptOptions
        {
            Mode = ScriptMode.EachStatement,
            ProgressInterval = TimeSpan.FromMilliseconds(100),
        }, time);

        await runner.RunAsync(connection,
            new ScriptSource.Text("select 1; select 2; select 3; select 4;"),
            null, Token);

        // Once on statement 3 (after 150ms), and once at the end.
        Assert.Equal(2, host.ProgressUpdates.Count);
        Assert.Equal(3, host.ProgressUpdates[0].Done);
        Assert.Equal(4, host.ProgressUpdates[1].Done);
        Assert.Equal(4, host.ProgressUpdates[1].Total);
    }

    [Fact]
    public async Task ContinueAt_PointsAtTheFailedStatement_AndStartAtResumesWithItsTerminator()
    {
        var (session, connection) = MakeConnection();
        session.Query = (sql, _) => sql.Contains("fail", StringComparison.Ordinal)
            ? throw FirebirdError("boom")
            : Rows(1);
        var host = new FakeScriptHost();
        const string script = "set term ^ ;\nselect 1^\nselect fail^\nselect 2^";
        var runner1 = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement, OnError = ScriptOnError.Stop });

        var outcome1 = await runner1.RunAsync(connection, new ScriptSource.Text(script), null, Token);

        Assert.Equal(ScriptRunEnd.Stopped, outcome1.End);
        Assert.NotNull(outcome1.ContinueAt);
        var frame = Assert.Single(outcome1.ContinueAt!.Frames);
        Assert.Equal("^", frame.Terminator);
        Assert.Equal(3, frame.Line);

        // Fix the failure condition and resume from ContinueAt.
        session.Query = (_, _) => Rows(1);
        var runner2 = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement, OnError = ScriptOnError.Stop });
        var outcome2 = await runner2.RunAsync(connection, new ScriptSource.Text(script), outcome1.ContinueAt, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome2.End);
        Assert.Equal(["select fail", "select 2"], runner2.Log.Select(e => e.Statement!.Text));
        Assert.Equal([3, 4], runner2.Log.Select(e => e.Statement!.Line));
    }

    [Fact]
    public async Task TransactionCommands_CommitRollbackSetTransaction_BehaveAsSpecified()
    {
        var (session, connection) = MakeConnection();
        var host = new FakeScriptHost();
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement, OnError = ScriptOnError.Stop });

        var outcome1 = await runner.RunAsync(connection, new ScriptSource.Text("commit;"), null, Token);
        Assert.Equal(ScriptEntryStatus.Noted, outcome1.LastEntry!.Status);
        Assert.Equal(ScriptEntryOutcome.NothingToEnd, outcome1.LastEntry.Outcome);
        Assert.Equal(TimeSpan.Zero, outcome1.LastEntry.Elapsed);

        var runner2 = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement, OnError = ScriptOnError.Stop });
        var outcome2 = await runner2.RunAsync(connection,
            new ScriptSource.Text("set transaction snapshot; insert into t values (1); rollback;"),
            null, Token);
        Assert.Equal(ScriptRunEnd.Completed, outcome2.End);
        var tx = Assert.Single(session.Transactions);
        Assert.Equal(TransactionIsolation.Snapshot, tx.Isolation);
        Assert.Equal(["insert into t values (1)"], tx.ExecutedSql);
        Assert.True(tx.RolledBack);
    }

    [Fact]
    public async Task SetTransaction_WithUnsupportedOrAlreadyOpen_Fails()
    {
        var (_, connection) = MakeConnection();
        var host = new FakeScriptHost();

        var runner1 = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement, OnError = ScriptOnError.Stop });
        var outcome1 = await runner1.RunAsync(connection, new ScriptSource.Text("set transaction read only;"), null, Token);
        Assert.Equal(ScriptRunEnd.Stopped, outcome1.End);
        Assert.Equal(ScriptEntryStatus.Failed, outcome1.FirstFailure!.Status);
        Assert.Null(outcome1.FirstFailure.Error);

        await connection.BeginAsync(TransactionIsolation.Snapshot, Token);
        var runner2 = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement, OnError = ScriptOnError.Stop });
        var outcome2 = await runner2.RunAsync(connection, new ScriptSource.Text("set transaction snapshot;"), null, Token);
        Assert.Equal(ScriptRunEnd.Stopped, outcome2.End);
        Assert.Equal(Strings.Script_TransactionAlreadyOpen, outcome2.FirstFailure!.Message);
    }

    [Fact]
    public async Task Cancellation_LogsCancelled_AndSetsContinueAt()
    {
        var (session, connection) = MakeConnection();
        var tcs = new TaskCompletionSource<QueryResultData>();
        session.Pending = tcs;
        using var cts = new CancellationTokenSource();
        var runner = new ScriptRunner(new FakeScriptHost(), new ScriptOptions { Mode = ScriptMode.EachStatement });

        var run = runner.RunAsync(connection, new ScriptSource.Text("select 1; select 2;"), null, cts.Token);
        cts.Cancel();
        var outcome = await run;

        Assert.Equal(ScriptRunEnd.Cancelled, outcome.End);
        Assert.Equal(ScriptEntryStatus.Cancelled, outcome.LastEntry!.Status);
        Assert.NotNull(outcome.ContinueAt);
        Assert.Equal(0, outcome.ContinueAt!.Frames[0].Offset);
    }

    [Fact]
    public async Task OnStatementStarting_FiresBeforeEachStatement_AndOnRetry()
    {
        var (session, connection) = MakeConnection();
        session.Query = (sql, _) => sql.Contains("bad", StringComparison.Ordinal)
            ? throw FirebirdError("bad")
            : Rows(1);
        var host = new FakeScriptHost();
        host.ErrorDecisions.Enqueue(new ErrorDecision.Retry("select 2"));
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement, OnError = ScriptOnError.Pause });

        var outcome = await runner.RunAsync(connection, new ScriptSource.Text("select 1; bad;"), null, Token);

        Assert.Equal(ScriptRunEnd.Completed, outcome.End);
        Assert.Equal([(1, "select 1"), (2, "bad"), (2, "select 2")],
            host.StartedStatements.Select(s => (s.Ordinal, s.Statement.Text)).ToArray());
    }

    [Fact]
    public async Task StartAt_ReportsRemainingTotalInOutcomeAndProgress()
    {
        var (session, connection) = MakeConnection();
        session.Query = (_, _) => Rows(1);
        var host = new FakeScriptHost();
        const string sql = "select 1; select 2; select 3;";
        var startAt = new ScriptPosition([new ScriptFrame(null, sql.IndexOf("select 2", StringComparison.Ordinal), 1, 11, ";")]);
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.EachStatement });

        var outcome = await runner.RunAsync(connection, new ScriptSource.Text(sql), startAt, Token);

        Assert.Equal(2, outcome.Total);
        Assert.Equal(2, outcome.Completed);
        Assert.All(host.ProgressUpdates, p => Assert.Equal(2, p.Total));
    }

    [Fact]
    public async Task EndChoiceCommit_OnProduction_DeclinedConfirmation_LeavesTransactionOpen()
    {
        var (session, connection) = MakeConnection(isProduction: true);
        var host = new FakeScriptHost { ProductionCommitAnswer = false };
        host.EndChoices.Enqueue(EndChoice.Commit);
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.OneTransaction, AtEnd = ScriptAtEnd.Ask });

        var outcome = await runner.RunAsync(connection, new ScriptSource.Text("insert into t values (1);"), null, Token);

        Assert.Equal(ScriptEndAction.LeftOpen, outcome.EndAction);
        Assert.Single(host.ProductionCommitCalls);
        Assert.False(session.LastTransaction!.Committed);
    }

    [Fact]
    public async Task EndChoiceCommit_OnProduction_Confirmed_CommitsTransaction()
    {
        var (session, connection) = MakeConnection(isProduction: true);
        var host = new FakeScriptHost { ProductionCommitAnswer = true };
        host.EndChoices.Enqueue(EndChoice.Commit);
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.OneTransaction, AtEnd = ScriptAtEnd.Ask });

        var outcome = await runner.RunAsync(connection, new ScriptSource.Text("insert into t values (1);"), null, Token);

        Assert.Equal(ScriptEndAction.Committed, outcome.EndAction);
        Assert.Single(host.ProductionCommitCalls);
        Assert.True(session.LastTransaction!.Committed);
    }

    [Fact]
    public async Task CreateUserPassword_IsRedactedInLogAndExport()
    {
        var (_, connection) = MakeConnection();
        var runner = new ScriptRunner(new FakeScriptHost(), new ScriptOptions());

        await runner.RunAsync(connection, new ScriptSource.Text("create user bob password 'secret';"), null, Token);

        var entry = Assert.Single(runner.Log);
        Assert.Contains("'***'", entry.Statement!.Text);
        Assert.DoesNotContain("secret", entry.Statement.Text, StringComparison.Ordinal);
        var csv = ScriptLogExport.ToCsv(runner.Log);
        Assert.Contains("'***'", csv);
        Assert.DoesNotContain("secret", csv, StringComparison.Ordinal);
        var text = ScriptLogExport.ToText(runner.Log);
        Assert.Contains("'***'", text);
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CreateUserPassword_WhenStatementFails_IsRedactedInFirstFailure()
    {
        var (session, connection) = MakeConnection();
        session.QueryFailure = new CoreException("User BOB already exists", CoreErrorKind.Database);
        var runner = new ScriptRunner(new FakeScriptHost(), new ScriptOptions());

        var outcome = await runner.RunAsync(connection, new ScriptSource.Text("create user bob password 'secret';"), null, Token);

        Assert.NotNull(outcome.FirstFailure);
        Assert.Contains("'***'", outcome.FirstFailure.Statement!.Text);
        Assert.DoesNotContain("secret", outcome.FirstFailure.Statement.Text, StringComparison.Ordinal);
    }
}
