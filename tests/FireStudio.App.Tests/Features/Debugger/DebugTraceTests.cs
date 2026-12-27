using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.App.Features.Debugger.Trace;
using FireStudio.App.Tests.Support;

namespace FireStudio.App.Tests.Features.Debugger;

public sealed class DebugTraceTests
{
    private static InstrumentedBlock MakeBlock()
    {
        var routine = PsqlParser.ParseBody("begin\n  x = 1;\n  y = 2;\nend");
        var table = StatementTable.Build(routine);
        var target = new DebugTarget(PsqlRoutineKind.Procedure, "P", [], [], routine.Source.Text);
        var vars = new[]
        {
            new VariableInfo(0, "X", new ResolvedType(CaptureKind.Scalar, "INTEGER"), VariableRole.Local),
            new VariableInfo(1, "Y", new ResolvedType(CaptureKind.Scalar, "INTEGER"), VariableRole.Local),
        };
        var frame = new FrameTemplate(0, "P", target, routine, vars);
        return new InstrumentedBlock("execute block", [], table, [frame], "FS$", [], false);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task InterruptBreakpointQuery_LeavesRunningState(bool logpoint, bool stop)
    {
        var token = TestContext.Current.CancellationToken;
        var run = new FakeDebugRun([
            [TraceKind.Step, 0, 1, 0, null, null, null, null],
            [TraceKind.Step, 0, 2, 0, null, null, null, null],
        ])
        {
            PendingControl = async ct =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                throw new InvalidOperationException();
            },
        };
        using var session = new DebugSession(MakeBlock(), run);
        await session.StartAsync(token);
        session.SetBreakpoints(new Dictionary<int, Breakpoint>
        {
            [2] = logpoint ? new(2, LogMessage: "{1+1}") : new(2, Condition: "1 = 1"),
        });
        var pending = session.ContinueAsync(token);
        Assert.Single(run.ControlSql);
        if (stop)
            await session.StopAsync();
        else
            session.RequestPause();
        await pending;
        Assert.Equal(stop ? DebugState.Stopped : DebugState.Paused, session.State);
        Assert.Equal(stop ? null : PauseCause.Requested, session.PauseReason);
        Assert.Empty(session.Messages);
        if (!stop)
        {
            await session.ContinueAsync(token);
            Assert.Equal(DebugState.Ended, session.State);
        }
    }

    [Fact]
    public void Checkpoints_MatchFullFold_AcrossMoreThan4096Events()
    {
        var block = MakeBlock();
        var trace = new DebugTrace(block);
        trace.Append(new TraceEvent(TraceKind.Enter, 0, 0, 0, null, null, null, null));
        for (var i = 1; i <= 2500; i++)
        {
            trace.Append(new TraceEvent(TraceKind.Step, 0, 1, 0, null, null, null, null));
            trace.Append(new TraceEvent(TraceKind.Var, 0, 0, 0, i.ToString(), null, null, null));
            trace.Append(new TraceEvent(TraceKind.Var, 0, 0, 1, (i * 10).ToString(), null, null, null));
        }

        Assert.True(trace.Events.Count > DebugTrace.CheckpointInterval);
        Assert.Equal(2500, trace.StepCount);

        // Before first checkpoint, around checkpoint boundary, and near the end.
        // Each STEP precedes its iteration's VAR rows, so at step s the values are from iteration s (NULL at step 0).
        foreach (var step in new[] { 0, 100, 1364, 1365, 2000, 2499 })
        {
            var snap = trace.StateAtStep(step);
            var expectedX = step == 0 ? "NULL" : step.ToString();
            var expectedY = step == 0 ? "NULL" : (step * 10).ToString();
            Assert.Equal(expectedX, snap.ValueOf(0, 0).Display());
            Assert.Equal(expectedY, snap.ValueOf(0, 1).Display());
        }

        Assert.Equal(500, trace.HitCountAtStep(499));
        Assert.True(trace.EstimatedBytes > 0);
    }

    [Fact]
    public void RingBuffer_BoundsEvents_WhileKeepingLiveStateExact()
    {
        var block = MakeBlock();
        var trace = new DebugTrace(block);
        trace.Append(new TraceEvent(TraceKind.Enter, 0, 0, 0, null, null, null, null));
        for (var i = 1; i <= 300; i++)
        {
            trace.Append(new TraceEvent(TraceKind.Step, 0, 1, 0, null, null, null, null));
            trace.Append(new TraceEvent(TraceKind.Var, 0, 0, 0, i.ToString(), null, null, null));
        }

        trace.SwitchToRingBuffer(keepEvents: 50);
        Assert.True(trace.IsRingBuffer);
        Assert.True(trace.Events.Count <= 50);
        Assert.True(trace.DroppedSteps > 0);
        Assert.Equal("300", trace.ValueOf(0, 0).Display());

        trace.Append(new TraceEvent(TraceKind.Step, 0, 2, 0, null, null, null, null));
        trace.Append(new TraceEvent(TraceKind.Var, 0, 0, 1, "999", null, null, null));
        Assert.Equal("300", trace.ValueOf(0, 0).Display());
        Assert.Equal("999", trace.ValueOf(0, 1).Display());
        Assert.Equal(trace.StepCount - 1, trace.StateAtStep(0).StepIndex);
        Assert.Equal(trace.StepCount - 1, trace.StateAt(0).StepIndex);
    }

    [Fact]
    public void TraceComparison_DetectsFirstDivergentStep()
    {
        var block = MakeBlock();
        var a = new DebugTrace(block);
        var b = new DebugTrace(block);
        foreach (var t in new[] { a, b })
        {
            t.Append(new TraceEvent(TraceKind.Enter, 0, 0, 0, null, null, null, null));
            t.Append(new TraceEvent(TraceKind.Step, 0, 1, 0, null, null, null, null));
            t.Append(new TraceEvent(TraceKind.Var, 0, 0, 0, "10", null, null, null));
            t.Append(new TraceEvent(TraceKind.Step, 0, 2, 0, null, null, null, null));
        }
        a.Append(new TraceEvent(TraceKind.Var, 0, 0, 1, "1", null, null, null));
        b.Append(new TraceEvent(TraceKind.Var, 0, 0, 1, "2", null, null, null));

        Assert.Null(TraceComparison.FindFirstDivergence(a, b, beforeStepIndex: 1));
        Assert.Equal(2, TraceComparison.FindFirstDivergence(a, b, beforeStepIndex: 2));
    }
}
