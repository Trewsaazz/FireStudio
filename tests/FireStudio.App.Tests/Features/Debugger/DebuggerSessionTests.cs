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

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task ConditionalHitCountAndLogpointBreakpoints_BehaveAsSpecified(string engine)
    {
        var database = await _database.Open(engine);
        await database.ExecuteAsync(
            "create procedure bp_loop (n integer) returns (total integer) as declare variable i integer = 0; "
            + "begin total = 0; while (i < n) do begin i = i + 1; total = total + i; end suspend; end",
            cancellationToken: Token);
        var target = DebugTarget.FromProcedure(await database.DescribeProcedureAsync("BP_LOOP", Token));
        var session = await _service.StartAsync(database, target, [new DebugInput("5")], null, Token);

        // `total = total + i` is the 3rd Assign in the body (after `total = 0` and `i = i + 1`).
        var addAssign = Id(session.Block, "", StatementKind.Assign, 2);

        // Condition: pause only when i = 3.
        session.SetBreakpoints(new Dictionary<int, Breakpoint> { [addAssign] = new(0, Condition: "i = 3") });
        await session.ContinueAsync(Token);
        Assert.Equal(DebugState.Paused, session.State);
        Assert.Equal(PauseCause.Breakpoint, session.PauseReason);
        Assert.Equal("3", session.Trace.ValueOf(0, 2).Display());

        // A step onto a breakpoint counts as the first pass through the loop.
        await session.StopAsync();
        session = await _service.StartAsync(database, target, [new DebugInput("5")], null, Token);
        addAssign = Id(session.Block, "", StatementKind.Assign, 2);
        session.SetBreakpoints(new Dictionary<int, Breakpoint> { [addAssign] = new(0, HitCount: 3) });
        while (session.Trace.CurrentStatement != addAssign && session.State == DebugState.Paused)
            await session.StepAsync(StepKind.Into, Token);
        Assert.Equal("1", session.Trace.ValueOf(0, 2).Display());
        await session.ContinueAsync(Token);
        Assert.Equal(DebugState.Paused, session.State);
        Assert.Equal("3", session.Trace.ValueOf(0, 2).Display());

        // Hit count: restart and stop on hit 4.
        await session.StopAsync();
        session = await _service.StartAsync(database, target, [new DebugInput("5")], null, Token);
        addAssign = Id(session.Block, "", StatementKind.Assign, 2);
        session.SetBreakpoints(new Dictionary<int, Breakpoint> { [addAssign] = new(0, HitCount: 4) });
        await session.ContinueAsync(Token);
        Assert.Equal(DebugState.Paused, session.State);
        Assert.Equal("4", session.Trace.ValueOf(0, 2).Display());

        // Disabled breakpoint is ignored; logpoint logs without pausing.
        await session.StopAsync();
        session = await _service.StartAsync(database, target, [new DebugInput("3")], null, Token);
        addAssign = Id(session.Block, "", StatementKind.Assign, 2);
        session.SetBreakpoints(new Dictionary<int, Breakpoint>
        {
            [Id(session.Block, "", StatementKind.Assign, 0)] = new(0, Enabled: false),
            [addAssign] = new(0, LogMessage: "i={i}"),
        });
        await session.ContinueAsync(Token);
        Assert.Equal(DebugState.Ended, session.State);
        Assert.Equal(["i=1", "i=2", "i=3"], session.Messages.Select(m => m.Text));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task BrokenBreakpointCondition_PausesAndReportsError(string engine)
    {
        var (_, session) = await Start(engine, "TOP", "3");
        var assign = Id(session.Block, "", StatementKind.Assign);
        session.SetBreakpoints(new Dictionary<int, Breakpoint> { [assign] = new(0, Condition: "no_such_var > 0") });
        await session.StepAsync(StepKind.Into, Token); // advance past initial pause? No, test from restart with condition on 2nd statement
        await session.StopAsync();

        var database = await _database.Open(engine);
        var target = DebugTarget.FromProcedure(await database.DescribeProcedureAsync("TOP", Token));
        session = await _service.StartAsync(database, target, [new DebugInput("3")], null, Token);
        var stmt = Id(session.Block, "", StatementKind.ForSelect);
        session.SetBreakpoints(new Dictionary<int, Breakpoint> { [stmt] = new(0, Condition: "no_such_var > 0") });
        await session.ContinueAsync(Token);

        Assert.Equal(DebugState.Paused, session.State);
        Assert.Single(session.Messages, m => m.IsError && m.Text.Contains("condition failed", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task ValueOverride_ChangesBranchOutcome_AndDivergenceIsDetectedWithSequence(string engine)
    {
        var database = await _database.Open(engine);
        await database.ExecuteAsync("create sequence s_div", cancellationToken: Token);
        await database.ExecuteAsync(
            "create procedure override_p (x integer) returns (y integer) as "
            + "declare variable g integer; "
            + "begin "
            + "  g = next value for s_div; "
            + "  if (x > 10) then y = 100; else y = 1; "
            + "  suspend; "
            + "end",
            cancellationToken: Token);
        var target = DebugTarget.FromProcedure(await database.DescribeProcedureAsync("OVERRIDE_P", Token));

        var first = await _service.StartAsync(database, target, [new DebugInput("5")], null, Token);
        var ifId = Id(first.Block, "", StatementKind.If);
        await first.RunToStatementAsync(ifId, Token);
        var targetStepIndex = first.Trace.StepCount - 1;
        var firstTrace = first.Trace;
        await first.ContinueAsync(Token);
        Assert.Equal("1", Assert.Single(first.Trace.Results).Single().Display());
        await first.StopAsync();

        // Re-run with override x = 20 at hit 1 of the IF statement -> takes the THEN branch (100).
        var ov = new ValueOverride(ifId, 1, "X", "cast('20' as INTEGER)");
        var rerun = await _service.StartAsync(database, target, [new DebugInput("5")], new DebugLaunchOptions(Overrides: [ov]), Token);
        await rerun.RunToStepIndexAsync(firstTrace.LiveStepsUpTo(targetStepIndex), Token);
        Assert.Equal("20", rerun.Trace.ValueOf(0, 0).Display());
        Assert.NotNull(TraceComparison.FindFirstDivergence(firstTrace, rerun.Trace, targetStepIndex));
        await rerun.ContinueAsync(Token);
        Assert.Equal("100", Assert.Single(rerun.Trace.Results).Single().Display());
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task ValueOverride_DeterministicReturnsNull_AndBranchDivergenceWithoutVarIsDetected(string engine)
    {
        var database = await _database.Open(engine);
        await database.ExecuteAsync(
            "create procedure det_override (x integer) returns (y integer) as "
            + "begin "
            + "  if (x > 10) then y = 100; else y = 1; "
            + "  suspend; "
            + "end",
            cancellationToken: Token);
        var detTarget = DebugTarget.FromProcedure(await database.DescribeProcedureAsync("DET_OVERRIDE", Token));
        var detFirst = await _service.StartAsync(database, detTarget, [new DebugInput("5")], null, Token);
        var detIfId = Id(detFirst.Block, "", StatementKind.If);
        var detStepIndex = detFirst.Trace.StepCount - 1;
        var detTrace = detFirst.Trace;
        await detFirst.StopAsync();

        var ov = new ValueOverride(detIfId, 1, "X", "cast('20' as INTEGER)");
        var detRerun = await _service.StartAsync(database, detTarget, [new DebugInput("5")], new DebugLaunchOptions(Overrides: [ov]), Token);
        Assert.Equal("20", detRerun.Trace.ValueOf(0, 0).Display());
        Assert.Null(TraceComparison.FindFirstDivergence(detTrace, detRerun.Trace, detStepIndex));
        await detRerun.StopAsync();

        await database.ExecuteAsync("create sequence s_branch", cancellationToken: Token);
        await database.ExecuteAsync(
            "create procedure seq_branch returns (y integer) as "
            + "begin "
            + "  if (gen_id(s_branch, 1) = 1) then y = 10; else y = 20; "
            + "  suspend; "
            + "end",
            cancellationToken: Token);
        var seqTarget = DebugTarget.FromProcedure(await database.DescribeProcedureAsync("SEQ_BRANCH", Token));
        var seqFirst = await _service.StartAsync(database, seqTarget, [], null, Token);
        var seqAssign1 = Id(seqFirst.Block, "", StatementKind.Assign, 0);
        await seqFirst.RunToStatementAsync(seqAssign1, Token);
        var branchStepIndex = seqFirst.Trace.StepCount - 1;
        var seqTrace = seqFirst.Trace;
        await seqFirst.StopAsync();

        var seqRerun = await _service.StartAsync(database, seqTarget, [], null, Token);
        await seqRerun.RunToStepIndexAsync(seqTrace.LiveStepsUpTo(branchStepIndex), Token);
        Assert.Equal(branchStepIndex + 1, TraceComparison.FindFirstDivergence(seqTrace, seqRerun.Trace, branchStepIndex));
        await seqRerun.StopAsync();
    }
}
