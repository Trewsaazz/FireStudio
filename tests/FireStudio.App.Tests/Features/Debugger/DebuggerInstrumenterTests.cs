using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Trace;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Debugger;

// What the instrumented block shows for calls: callees as frames one level deeper (all the way down on Firebird 4 and
// later, only the entry's direct callees on Firebird 3), recursion, and the reason a call runs for real.
[Collection(nameof(CoreRuntimeTests))]
public sealed class DebuggerInstrumenterTests : IDisposable
{
    private readonly DebuggerSampleDatabase _database = new();

    public void Dispose() => _database.Dispose();

    public static TheoryData<string> Engines => DebuggerSampleDatabase.Engines;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task<IDatabaseSession> Open(string engine) => _database.Open(engine);

    private static Task<(InstrumentedBlock Block, DebugTrace Trace)> Trace(IDatabaseSession session, string engine, string procedure, string argument) =>
        DebuggerSampleDatabase.Trace(session, procedure, argument);

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Callees_AreFramesOneLevelDeeper(string engine)
    {
        var session = await Open(engine);
        var nested = engine == "Engine13";

        var (block, trace) = await Trace(session, engine, "TOP", "3");

        Assert.Equal("15", Assert.Single(trace.Results).Single().Display());
        Assert.Equal(nested ? 2 : 1, trace.Events.Max(e => e.Depth));
        Assert.Equal(nested ? ["TOP", "ROWS3", "MID", "LEAF"] : ["TOP", "ROWS3", "MID"], block.Frames.Select(f => f.Name).Order().Reverse().Order(StringComparer.Ordinal).Reverse());

        // Each call of a clone starts with an ENTER row that names its frame; mid runs three times.
        var entered = trace.Events.Where(e => e.Kind == TraceKind.Enter).Select(e => block.Frames[e.Statement].Name).ToList();
        Assert.Equal(1, entered.Count(n => n == "ROWS3"));
        Assert.Equal(3, entered.Count(n => n == "MID"));
        Assert.Equal(nested ? 3 : 0, entered.Count(n => n == "LEAF"));

        // On Firebird 3 mid cannot call leaf from a sub-procedure: the call runs for real and the trace says why.
        var notInstrumented = trace.Events.Where(e => e.Kind == TraceKind.CallUninstrumented).Select(e => e.Text).ToList();
        if (nested)
            Assert.Empty(notInstrumented);
        else
            Assert.All(notInstrumented, text => Assert.Contains("Firebird 3", text));
        Assert.Equal(nested ? 0 : 3, notInstrumented.Count);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task AutonomousTransactions_AreContainedUnlessAskedOtherwise(string engine)
    {
        var session = await Open(engine);
        var target = DebugTarget.FromProcedure(await session.DescribeProcedureAsync("AUTO_NOTE", Token));
        var plan = await new RoutineSource(session).PrepareAsync(target, Token);

        async Task<(int Steps, long Committed)> Run(bool contain)
        {
            var block = PsqlInstrumenter.Generate(plan, [new DebugInput("hello")], new InstrumentOptions(ContainAutonomous: contain, Firebird4OrNewer: engine == "Engine13"));
            int steps;
            using (var run = await session.StartDebugRunAsync(block.Sql, block.Parameters, new DebugRunOptions(), Token))
            {
                var read = await run.ReadAsync(null, int.MaxValue, CancellationToken.None);
                Assert.Null(read.Error);
                steps = DebugTrace.Decode(block, read.Rows).Events.Count(e => e.Kind == TraceKind.Step);
            }

            var committed = (long)(await session.ExecuteAsync("select count(*) from audit", cancellationToken: Token)).Rows[0][0]!;
            return (steps, committed);
        }

        // Contained: the insert is a step of its own and is rolled back with the run.
        Assert.Equal((2, 0L), await Run(contain: true));

        // Not contained: the autonomous block is one step, and its insert commits for real.
        Assert.Equal((1, 1L), await Run(contain: false));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Variables_OfEachFrame_AreTrackedByDepth(string engine)
    {
        var session = await Open(engine);

        var (_, trace) = await Trace(session, engine, "MID", "5");

        // mid(5): z = leaf(5) = 10, y = 11. The depth 0 frame is mid itself.
        Assert.Equal("11", trace.FinalOutputs!.Single().Display());
        Assert.Equal("5", trace.ValueOf(0, 0).Display());
        Assert.Equal("10", trace.ValueOf(0, 2).Display());
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Recursion_IsFollowedOnFirebird4AndLater(string engine)
    {
        var session = await Open(engine);
        var nested = engine == "Engine13";

        var (_, trace) = await Trace(session, engine, "FACT", "4");

        Assert.Equal("24", trace.FinalOutputs!.Single().Display());
        Assert.Equal(nested ? 3 : 1, trace.Events.Max(e => e.Depth));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task ProceduresThatCallEachOther_RunTheClosingCallForReal(string engine)
    {
        var session = await Open(engine);
        var nested = engine == "Engine13";

        var (_, trace) = await Trace(session, engine, "PING", "3");

        Assert.Equal("203", trace.FinalOutputs!.Single().Display());
        var reasons = trace.Events.Where(e => e.Kind == TraceKind.CallUninstrumented).Select(e => e.Text).ToList();
        Assert.Contains(reasons, text => text!.Contains(nested ? "in a circle" : "Firebird 3"));
    }
}
