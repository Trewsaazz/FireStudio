using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.App.Features.Debugger.Trace;
using FireStudio.App.Tests.Diagnostics;

namespace FireStudio.App.Tests.Features.Debugger;

// Watches and conditions: the evaluator refuses anything but one value expression, inlines variables as typed
// literals, and the value comes back as Firebird computes it in the paused transaction.
[Collection(nameof(CoreRuntimeTests))]
public sealed class DebuggerExpressionTests : IDisposable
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

    private static FrameTemplate Frame(params (string Name, CaptureKind Kind, string Type)[] variables)
    {
        var routine = PsqlParser.ParseBody("begin end");
        var target = new DebugTarget(PsqlRoutineKind.Procedure, "P", [], [], "begin end");
        return new FrameTemplate(0, "P", target, routine,
            [.. variables.Select((v, i) => new VariableInfo(i, v.Name, new ResolvedType(v.Kind, v.Type), VariableRole.Local))]);
    }

    private static DebugValue Text(string text) => new(false, text, null, null, text.Length);

    [Theory]
    [InlineData("1; delete from t")]
    [InlineData("1 -- hides the rest")]
    [InlineData("1 /* hides */")]
    [InlineData("'unterminated")]
    [InlineData("\"unterminated")]
    [InlineData("(1")]
    [InlineData("1) from rdb$database; delete from t; select (1")]
    [InlineData("1) union select 2 from rdb$database where (1")]
    [InlineData("")]
    [InlineData("   ")]
    public void Refuses_AnythingButOneValueExpression(string expression)
    {
        var frame = Frame(("N", CaptureKind.Scalar, "INTEGER"));

        Assert.Throws<EvaluationException>(() => ExpressionEvaluator.BuildQuery(expression, frame, _ => Text("1")));
    }

    [Fact]
    public void Inlines_VariablesAsTypedLiterals_ButNotNamesInsideASubqueryOrCalls()
    {
        var frame = Frame(("N", CaptureKind.Scalar, "INTEGER"), ("S", CaptureKind.String, "VARCHAR(20)"), ("X", CaptureKind.Scalar, "INTEGER"));
        DebugValue Value(VariableInfo v) => v.Name == "S" ? Text("O'Reilly") : v.Name == "X" ? DebugValue.Null : Text("41");

        Assert.Equal("select (\ncast('41' as INTEGER) + 1\n) from rdb$database", ExpressionEvaluator.BuildQuery("n + 1", frame, Value));
        Assert.Equal("select (\ncast('41' as INTEGER) + cast('41' as INTEGER)\n) from rdb$database", ExpressionEvaluator.BuildQuery("n + :N", frame, Value));
        Assert.Contains("cast(_utf8 'O''Reilly' as VARCHAR(20))", ExpressionEvaluator.BuildQuery("upper(s)", frame, Value));
        Assert.Contains("cast(null as INTEGER)", ExpressionEvaluator.BuildQuery("coalesce(x, 0)", frame, Value));

        // A bare name inside a subquery may be a column; only :name reads the variable there.
        var subquery = ExpressionEvaluator.BuildQuery("(select n from t where n = :n) + n", frame, Value);
        Assert.Contains("select n from t where n = cast('41' as INTEGER)", subquery);
        Assert.EndsWith("+ cast('41' as INTEGER)\n) from rdb$database", subquery);

        // A name written as a call, or after a dot, is not the variable.
        Assert.DoesNotContain("cast('41'", ExpressionEvaluator.BuildQuery("n(1) + t.n", frame, Value));
    }

    [Fact]
    public void ATruncatedValue_CannotBeInlined()
    {
        var frame = Frame(("S", CaptureKind.String, "VARCHAR(20)"));

        var ex = Assert.Throws<EvaluationException>(() => ExpressionEvaluator.BuildQuery("s", frame, _ => new DebugValue(false, "abc", null, null, 99)));
        Assert.Contains("longer than the trace recorded", ex.Message);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task EveryType_RoundTripsThroughALiteral(string engine)
    {
        var database = await _database.Open(engine);
        await database.ExecuteAsync(
            """
            create procedure types_proc (
                i integer, b bigint, n numeric(18,2), d double precision, f float,
                v varchar(30) character set utf8, c char(5) character set utf8,
                dt date, t time, ts timestamp, flag boolean, tx blob sub_type text) returns (x integer) as
            declare variable o varchar(4) character set octets;
            declare variable bin blob sub_type binary;
            begin
                o = cast(x'DEADBEEF' as varchar(4) character set octets);
                bin = cast(x'0102FF' as blob sub_type binary);
                x = 1;
            end
            """, cancellationToken: Token);
        var target = DebugTarget.FromProcedure(await database.DescribeProcedureAsync("TYPES_PROC", Token));
        string?[] inputs = ["7", "9000000000", "12.50", "0.1", "2.5", "it's \"quoted\" ünï", "ab", "2024-05-01", "10:11:12.1234", "2024-05-01 10:11:12.1234", "true", "some text"];
        var session = await _service.StartAsync(database, target, [.. inputs.Select(a => new DebugInput(a))], null, Token);
        var assign = session.Block.Table.Entries.Where(e => e.Kind == StatementKind.Assign).Last();
        await session.RunToStatementAsync(assign.Id, Token);

        var checkedVariables = 0;
        foreach (var variable in session.Block.Frames[0].Variables.Where(v => v.Role != VariableRole.Output))
        {
            var shown = session.Trace.ValueOf(0, variable.Index).Display();
            string evaluated;
            try
            {
                evaluated = await ExpressionEvaluator.EvaluateAsync(session, 0, variable.Name, Token);
            }
            catch (EvaluationException ex)
            {
                throw new Xunit.Sdk.XunitException($"{variable.Name} ({variable.Type.Kind}, '{variable.Type.Display}'): {ex.Message}");
            }
            // CHAR is stored padded; the result reader gives it without the padding.
            Assert.True(shown.TrimEnd() == evaluated, $"{variable.Name} ({variable.Type.Display}): the trace shows '{shown}', the expression gives '{evaluated}'.");
            checkedVariables++;
        }
        Assert.Equal(14, checkedVariables);

        // And a computation sees the types: integer division, string length in characters, a date function.
        Assert.Equal("1", await ExpressionEvaluator.EvaluateAsync(session, 0, "i / 4", Token));
        Assert.Equal("17", await ExpressionEvaluator.EvaluateAsync(session, 0, "char_length(v)", Token));
        Assert.Equal("2024-05-02", await ExpressionEvaluator.EvaluateAsync(session, 0, "dateadd(1 day to dt)", Token));
        Assert.Equal("TRUE", await ExpressionEvaluator.EvaluateAsync(session, 0, "flag and n > 12", Token));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task AnExpressionSeesWhatTheRunWroteSoFar_AndNothingIsKept(string engine)
    {
        var database = await _database.Open(engine);
        await database.ExecuteAsync("create table seen (id integer)", cancellationToken: Token);
        await database.ExecuteAsync(
            "create procedure writer (n integer) as begin insert into seen values (:n); insert into seen values (:n + 1); end", cancellationToken: Token);
        var target = DebugTarget.FromProcedure(await database.DescribeProcedureAsync("WRITER", Token));
        var session = await _service.StartAsync(database, target, [new DebugInput("10")], null, Token);
        var second = session.Block.Table.Entries.Where(e => e.Kind == StatementKind.Insert).ElementAt(1);

        await session.RunToStatementAsync(second.Id, Token);

        Assert.Equal("1", await ExpressionEvaluator.EvaluateAsync(session, 0, "(select count(*) from seen)", Token));
        Assert.Equal("11", await ExpressionEvaluator.EvaluateAsync(session, 0, "(select max(id) from seen) + 1", Token));
        var ex = await Assert.ThrowsAsync<EvaluationException>(() => ExpressionEvaluator.EvaluateAsync(session, 0, "(select nothing from seen)", Token));
        Assert.Contains("nothing", ex.Message, StringComparison.OrdinalIgnoreCase);

        session.Dispose();
        Assert.Equal(0L, Convert.ToInt64((await database.ExecuteAsync("select count(*) from seen", cancellationToken: Token)).Rows[0][0]));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task ConditionAndLogpointEvaluation_WorkOnPausedSession(string engine)
    {
        var database = await _database.Open(engine);
        await database.ExecuteAsync("create procedure cond_p (x integer) as begin exit; end", cancellationToken: Token);
        var target = DebugTarget.FromProcedure(await database.DescribeProcedureAsync("COND_P", Token));
        var session = await _service.StartAsync(database, target, [new DebugInput("10")], null, Token);

        Assert.True(await ExpressionEvaluator.EvaluateConditionAsync(session, 0, "x > 5", Token));
        Assert.False(await ExpressionEvaluator.EvaluateConditionAsync(session, 0, "x < 5", Token));
        Assert.False(await ExpressionEvaluator.EvaluateConditionAsync(session, 0, "x is null", Token));
        await Assert.ThrowsAsync<EvaluationException>(() => ExpressionEvaluator.EvaluateConditionAsync(session, 0, "x > 5; delete from rdb$database", Token));

        var msg = await ExpressionEvaluator.EvaluateLogMessageAsync(session, 0, "val={x}, doubled={x * 2}, {{lit}}, bad={missing_var}", Token);
        Assert.StartsWith("val=10, doubled=20, {lit}, bad=<error:", msg);
    }
}
