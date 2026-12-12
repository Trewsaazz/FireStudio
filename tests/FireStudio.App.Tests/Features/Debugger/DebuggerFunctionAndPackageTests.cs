using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.App.Features.Debugger.Trace;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Debugger;

[Collection(nameof(CoreRuntimeTests))]
public sealed class DebuggerFunctionAndPackageTests : IDisposable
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

    private async Task<IDatabaseSession> OpenWithFunctionsAndPackage(string engine)
    {
        var session = await _database.Open(engine);
        foreach (var statement in new[]
        {
            "create table vals (id integer not null primary key, n integer)",
            "insert into vals values (1, 2)",
            "insert into vals values (2, 5)",
            "insert into vals values (3, 10)",
            "create function add_two (n integer) returns integer as begin return n + 2; end",
            "create function add_two_twice (n integer) returns integer as begin return add_two(add_two(n)); end",
            "create function fn_boom (n integer) returns integer as begin if (n < 0) then n = 1 / 0; return n + 1; end",
            "create function fn_bytes (b varchar(10) character set octets) returns varchar(10) character set octets as begin return b; end",
            """
            create package pkg_math as
            begin
                function triple (n integer) returns integer;
                procedure squares (n integer) returns (i integer, sq integer);
            end
            """,
            """
            create package body pkg_math as
            begin
                function helper (n integer) returns integer as
                begin
                    return n * 3;
                end

                function triple (n integer) returns integer as
                begin
                    return helper(n);
                end

                procedure squares (n integer) returns (i integer, sq integer) as
                begin
                    i = 1;
                    while (i <= n) do
                    begin
                        sq = i * i;
                        suspend;
                        i = i + 1;
                    end
                end
            end
            """,
        })
        {
            await session.ExecuteAsync(statement, cancellationToken: Token);
        }
        return session;
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task StandaloneFunctions_AndT1PlusT2Mix_Work(string engine)
    {
        var session = await OpenWithFunctionsAndPackage(engine);

        // Standalone function entry: add_two(40) -> 42.
        var fnDef = await session.DescribeFunctionAsync("ADD_TWO", cancellationToken: Token);
        var dbg1 = await _service.StartAsync(session, DebugTarget.FromFunction(fnDef), [new DebugInput("40")], null, Token);
        await dbg1.ContinueAsync(Token);
        Assert.Equal(DebugState.Ended, dbg1.State);
        Assert.Equal("42", Assert.Single(dbg1.Trace.FinalOutputs!).Display());
        await dbg1.StopAsync();

        // Mixed T1 + T2: add_two_twice(1) -> return add_two(add_two(1)) -> 5.
        var twiceDef = await session.DescribeFunctionAsync("ADD_TWO_TWICE", cancellationToken: Token);
        var dbg2 = await _service.StartAsync(session, DebugTarget.FromFunction(twiceDef), [new DebugInput("1")], null, Token);
        await dbg2.ContinueAsync(Token);
        Assert.Equal(DebugState.Ended, dbg2.State);
        Assert.Equal("5", Assert.Single(dbg2.Trace.FinalOutputs!).Display());
        Assert.True(dbg2.Block.HasT2Frames);
        Assert.Contains(dbg2.Trace.Events, e => e.IsRecorded && e.Kind == TraceKind.Enter);
        await dbg2.StopAsync();
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task PackageRoutines_PublicAndPrivate_Work(string engine)
    {
        var session = await OpenWithFunctionsAndPackage(engine);
        var pkg = await session.DescribePackageAsync("PKG_MATH", Token);
        var bodies = RoutineSource.ExtractPackageBodies(pkg);

        // Packaged function calling private sibling helper: pkg_math.triple(4) -> 12.
        var tripleDef = await session.DescribeFunctionAsync("TRIPLE", "PKG_MATH", Token);
        var tripleTarget = DebugTarget.FromFunction(tripleDef, bodies[(PsqlRoutineKind.Function, "TRIPLE")]);
        var dbg1 = await _service.StartAsync(session, tripleTarget, [new DebugInput("4")], null, Token);
        await dbg1.ContinueAsync(Token);
        Assert.Equal(DebugState.Ended, dbg1.State);
        Assert.Equal("12", Assert.Single(dbg1.Trace.FinalOutputs!).Display());
        await dbg1.StopAsync();

        // When PKG_MATH.TRIPLE is the entry routine, its direct private sibling HELPER is cloned on BOTH engines.
        Assert.Contains(dbg1.Block.Frames, f => f.Target.Name == "HELPER" && f.Target.Package == "PKG_MATH");

        // When a standalone procedure calls pkg_math.triple, FB5 clones both TRIPLE and HELPER, while FB3 leaves
        // TRIPLE uninstrumented because a cloned package callee cannot call a private routine on FB3.
        await session.ExecuteAsync(
            "create procedure call_pkg (n integer) returns (r integer) as begin r = pkg_math.triple(n); suspend; end",
            cancellationToken: Token);
        var callerTarget = DebugTarget.FromProcedure(await session.DescribeProcedureAsync("CALL_PKG", Token));
        var dbgCaller = await _service.StartAsync(session, callerTarget, [new DebugInput("4")], null, Token);
        await dbgCaller.ContinueAsync(Token);
        Assert.Equal(DebugState.Ended, dbgCaller.State);
        Assert.Equal("12", Assert.Single(dbgCaller.Trace.Results).Single().Display());
        if (engine == "Engine12")
            Assert.Contains(dbgCaller.Trace.Events, e => e.Kind == TraceKind.CallUninstrumented && e.Text is not null && e.Text.Contains("Firebird 3"));
        else
            Assert.Contains(dbgCaller.Block.Frames, f => f.Target.Name == "HELPER" && f.Target.Package == "PKG_MATH");
        await dbgCaller.StopAsync();

        // Selectable packaged procedure: pkg_math.squares(3) -> (1,1), (2,4), (3,9).
        var sqDef = await session.DescribeProcedureAsync("SQUARES", "PKG_MATH", Token);
        var sqTarget = DebugTarget.FromProcedure(sqDef, bodies[(PsqlRoutineKind.Procedure, "SQUARES")]);
        var dbg2 = await _service.StartAsync(session, sqTarget, [new DebugInput("3")], null, Token);
        await dbg2.ContinueAsync(Token);
        Assert.Equal(DebugState.Ended, dbg2.State);
        Assert.Equal(3, dbg2.Trace.Results.Count);
        Assert.Equal(["1", "1"], dbg2.Trace.Results[0].Select(v => v.Display()));
        Assert.Equal(["3", "9"], dbg2.Trace.Results[2].Select(v => v.Display()));
        await dbg2.StopAsync();
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task T2RecordedFrames_CompoundExpr_Where_AndJoinOn_Work(string engine)
    {
        var session = await OpenWithFunctionsAndPackage(engine);
        await session.ExecuteAsync(
            """
            create procedure use_t2 returns (s integer, w integer, j integer) as
            begin
                s = add_two(1) + add_two(2);
                select count(*) from vals where add_two(n) > 5 into :w;
                select count(*) from vals a join vals b on add_two(a.n) = b.n into :j;
                suspend;
            end
            """,
            cancellationToken: Token);
        var target = DebugTarget.FromProcedure(await session.DescribeProcedureAsync("USE_T2", Token));
        var dbg = await _service.StartAsync(session, target, [], null, Token);
        await dbg.ContinueAsync(Token);

        Assert.Equal(DebugState.Ended, dbg.State);
        Assert.True(dbg.Block.HasT2Frames);
        var row = Assert.Single(dbg.Trace.Results).Select(v => v.Display()).ToList();
        Assert.Equal(["7", "2", "0"], row);
        Assert.Contains(dbg.Trace.Events, e => e.IsRecorded && e.Kind == TraceKind.Enter);
        await dbg.StopAsync();
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task T2RecordedFrames_ExceptionErrorDrain_AndBufferCapTruncation(string engine)
    {
        var session = await OpenWithFunctionsAndPackage(engine);
        await session.ExecuteAsync(
            """
            create procedure boom_caller returns (r integer) as
            begin
                r = fn_boom(-1) + 1;
                suspend;
            end
            """,
            cancellationToken: Token);
        var boomTarget = DebugTarget.FromProcedure(await session.DescribeProcedureAsync("BOOM_CALLER", Token));
        var dbgErr = await _service.StartAsync(session, boomTarget, [], null, Token);
        await dbgErr.ContinueAsync(Token);
        Assert.Equal(DebugState.EndedWithError, dbgErr.State);
        Assert.Contains(dbgErr.Trace.Events, e => e.IsRecorded && e.Kind == TraceKind.Enter);
        await dbgErr.StopAsync();

        // Buffer cap truncation: 3 T2 flushes inside a single statement exceed T2BufferCap = 2.
        await session.ExecuteAsync(
            """
            create procedure big_t2 returns (s integer) as
            begin
                s = add_two(1) + add_two(2) + add_two(3);
                suspend;
            end
            """,
            cancellationToken: Token);
        var bigTarget = DebugTarget.FromProcedure(await session.DescribeProcedureAsync("BIG_T2", Token));
        var dbgCap = await _service.StartAsync(session, bigTarget, [], new DebugLaunchOptions(T2BufferCap: 2), Token);
        await dbgCap.ContinueAsync(Token);
        Assert.Equal(DebugState.Ended, dbgCap.State);
        Assert.True(dbgCap.Trace.RecordingTruncated);
        await dbgCap.StopAsync();
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task T2RecordedFrames_BinaryCapture_MatchesEngineCapability(string engine)
    {
        var session = await OpenWithFunctionsAndPackage(engine);
        await session.ExecuteAsync(
            """
            create procedure call_bin returns (r integer) as
            declare variable b varchar(10) character set octets;
            begin
                b = fn_bytes(x'0102AB') || x'';
                r = octet_length(b);
                suspend;
            end
            """,
            cancellationToken: Token);
        var target = DebugTarget.FromProcedure(await session.DescribeProcedureAsync("CALL_BIN", Token));
        var dbg = await _service.StartAsync(session, target, [], null, Token);
        await dbg.ContinueAsync(Token);

        Assert.Equal(DebugState.Ended, dbg.State);
        var varEvents = dbg.Trace.Events.Where(e => e.IsRecorded && e.Kind == TraceKind.Var && e.Variable == 0).ToList();
        Assert.NotEmpty(varEvents);
        if (engine == "Engine13")
            Assert.Contains(varEvents, e => e.Bytes is { Length: 3 } b && b[0] == 0x01 && b[2] == 0xAB);
        else
            Assert.Contains(varEvents, e => e.Text == "<3 bytes>");
        await dbg.StopAsync();
    }
}
