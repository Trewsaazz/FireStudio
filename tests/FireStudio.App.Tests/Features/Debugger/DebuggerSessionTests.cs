using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.App.Features.Debugger.Trace;
using FireStudio.App.Tests.Diagnostics;

namespace FireStudio.App.Tests.Features.Debugger;

// The headless session on both engines: it stops at the first statement, steps into, over and out of callees, stops at
// breakpoints inside callees, ends, ends with an error at the failing statement, pauses and stops a running block,
// and commits nothing.
[Collection(nameof(CoreRuntimeTests))]
public sealed class DebuggerSessionTests : IDisposable
{
    private readonly DebuggerSampleDatabase _database = new();
    private readonly DebuggerService _service = new();

    public void Dispose()
    {
        _service.Dispose();
        _database.Dispose();
    }

    public static TheoryData<string> Engines => DebuggerSampleDatabase.Engines;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<(IDatabaseSession Database, DebugSession Session)> Start(string engine, string procedure, string argument, DebugLaunchOptions? options = null)
    {
        var database = await _database.Open(engine);
        var target = DebugTarget.FromProcedure(await database.DescribeProcedureAsync(procedure, Token));
        return (database, await _service.StartAsync(database, target, [new DebugInput(argument)], options, Token));
    }

    // The id of the nth statement of a kind in a routine of the block ("" is the entry routine).
    private static int Id(InstrumentedBlock block, string routine, StatementKind kind, int nth = 0) =>
        block.Table.Entries.Where(e => e.Kind == kind && e.Routine == routine).ElementAt(nth).Id;

    private static string[] Stack(DebugSession session) => [.. session.Trace.Stack.Select(f => f.Template.Name)];

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Start_PausesAtTheFirstStatement(string engine)
    {
        var (_, session) = await Start(engine, "TOP", "3");

        Assert.Equal(DebugState.Paused, session.State);
        Assert.Equal(PauseCause.Start, session.PauseReason);
        Assert.Equal(Id(session.Block, "", StatementKind.Assign), session.Trace.CurrentStatement);
        Assert.Equal(["TOP"], Stack(session));
        Assert.Equal("3", session.Trace.ValueOf(0, 0).Display());
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task StepInto_EntersTheCalleeAndStepOutLeavesIt(string engine)
    {
        var (_, session) = await Start(engine, "TOP", "3");

        await session.StepAsync(StepKind.Into, Token);
        Assert.Equal(Id(session.Block, "", StatementKind.ForSelect), session.Trace.CurrentStatement);

        await session.StepAsync(StepKind.Into, Token);
        Assert.Equal(["TOP", "ROWS3"], Stack(session));
        Assert.Equal(Id(session.Block, "ROWS3", StatementKind.Assign), session.Trace.CurrentStatement);

        await session.StepAsync(StepKind.Out, Token);
        Assert.Equal(["TOP"], Stack(session));
        Assert.Equal(Id(session.Block, "", StatementKind.ExecuteProcedure), session.Trace.CurrentStatement);
        Assert.Equal("1", session.Trace.ValueOf(0, 2).Display());
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task StepOver_SkipsTheCallee(string engine)
    {
        var (_, session) = await Start(engine, "TOP", "3");
        var call = Id(session.Block, "", StatementKind.ExecuteProcedure);
        await session.RunToStatementAsync(call, Token);
        Assert.Equal(call, session.Trace.CurrentStatement);

        await session.StepAsync(StepKind.Over, Token);

        Assert.Equal(["TOP"], Stack(session));
        Assert.Equal(Id(session.Block, "", StatementKind.Assign, 1), session.Trace.CurrentStatement);
        Assert.Equal("3", session.Trace.ValueOf(0, 3).Display());
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Breakpoint_InsideACallee_StopsThereWithTheCallStack(string engine)
    {
        var (_, session) = await Start(engine, "TOP", "3");
        var inMid = Id(session.Block, "MID", StatementKind.Assign);
        session.SetBreakpoints([inMid]);

        await session.ContinueAsync(Token);

        Assert.Equal(DebugState.Paused, session.State);
        Assert.Equal(PauseCause.Breakpoint, session.PauseReason);
        Assert.Equal(inMid, session.Trace.CurrentStatement);
        Assert.Equal(["TOP", "MID"], Stack(session));
        Assert.Equal("1", session.Trace.ValueOf(1, 0).Display());
        Assert.Equal("2", session.Trace.ValueOf(1, 2).Display());
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Continue_RunsToTheEnd(string engine)
    {
        var (_, session) = await Start(engine, "TOP", "3");

        await session.ContinueAsync(Token);

        Assert.Equal(DebugState.Ended, session.State);
        Assert.Equal("15", Assert.Single(session.Trace.Results).Single().Display());
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task AnError_EndsTheSessionAtTheFailingStatement_AndCommitsNothing(string engine)
    {
        var (database, session) = await Start(engine, "BOOM", "0");

        await session.ContinueAsync(Token);

        Assert.Equal(DebugState.EndedWithError, session.State);
        Assert.Contains(335544321, session.Error!.GdsCodes.Select(c => (int)c));
        Assert.Equal(Id(session.Block, "", StatementKind.Assign), session.Trace.CurrentStatement);

        session.Dispose();
        var count = (await database.ExecuteAsync("select count(*) from audit", cancellationToken: Token)).Rows[0][0];
        Assert.Equal(0L, count);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task RequestPause_StopsARunningBlock_AndStopRollsBack(string engine)
    {
        var (_, session) = await Start(engine, "SPIN", "1000000000");

        var running = session.ContinueAsync(Token);
        await Task.Delay(300, Token);
        Assert.Equal(DebugState.Running, session.State);
        session.RequestPause();
        await running;

        Assert.Equal(DebugState.Paused, session.State);
        Assert.Equal(PauseCause.Requested, session.PauseReason);

        await session.StopAsync();
        Assert.Equal(DebugState.Stopped, session.State);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Stop_WhileRunning_EndsTheContinueCommand(string engine)
    {
        var (_, session) = await Start(engine, "SPIN", "1000000000");

        var running = session.ContinueAsync(Token);
        await Task.Delay(300, Token);
        await session.StopAsync();
        await running;

        Assert.Equal(DebugState.Stopped, session.State);
        Assert.Null(session.Error);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task OnlyOneSessionRuns_AtATime(string engine)
    {
        var (database, session) = await Start(engine, "TOP", "3");
        var target = DebugTarget.FromProcedure(await database.DescribeProcedureAsync("LEAF", Token));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.StartAsync(database, target, [new DebugInput("1")], null, Token));

        await session.StopAsync();
        var again = await _service.StartAsync(database, target, [new DebugInput("1")], null, Token);
        Assert.Equal(DebugState.Paused, again.State);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task AProblemInTheUsersText_IsMappedBackToIt(string engine)
    {
        var database = await _database.Open(engine);
        var leaf = DebugTarget.FromProcedure(await database.DescribeProcedureAsync("LEAF", Token));
        var edited = leaf with { Body = "begin\n  y = bogus_column + 1;\nend" };

        var ex = await Assert.ThrowsAsync<DebugStartException>(() => _service.StartAsync(database, edited, [new DebugInput("1")], null, Token));

        Assert.NotNull(ex.ErrorSource);
        Assert.Equal("bogus_column", ex.ErrorSource.Text.Substring(ex.Offset, "bogus_column".Length));
    }
}
