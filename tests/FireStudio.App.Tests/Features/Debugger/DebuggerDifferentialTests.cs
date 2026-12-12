using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.App.Features.Debugger.Trace;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Debugger;

// The instrumented block must do what the routine does. Every corpus procedure runs twice on its own copy of one
// seeded database, on each engine: the original (through a wrapper that reports its results as trace rows) and the
// instrumented block. Results, the error if any, the rows of every table and the generators must be equal.
[Collection(nameof(CoreRuntimeTests))]
public sealed partial class DebuggerDifferentialTests : IDisposable
{
    private readonly List<string> _files = [];

    public DebuggerDifferentialTests() => CoreRuntime.Initialize((_, _, _) => { });

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        foreach (var file in _files)
            File.Delete(file);
    }

    // Result rows that both sides produced and that matched: a test that compares nothing proves nothing.
    private int _matchedRows;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // Files whose two runs cannot be equal: results that depend on the connection, or an error message that names the
    // call stack ("At procedure 'X'" in the original, "At block" in the instrumented block), which here overflows the
    // routine's own VARCHAR(200) in the original only.
    private static readonly HashSet<string> NotComparable = ["059-context-variables", "084-fb5-rdb-error"];

    [Theory]
    [InlineData("Engine13")]
    [InlineData("Engine12")]
    public async Task InstrumentedProcedures_DoWhatTheOriginalsDo(string engine)
    {
        var seed = NewFile();
        var settings = Settings(seed);
        if (engine == "Engine12")
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), seed);
        else
            DatabaseConnection.Create(settings).Dispose();

        var cases = new List<(string File, string Procedure, string Arguments, bool Executable)>();
        using (var session = await new FirebirdConnector().ConnectAsync(settings, Token))
        {
            foreach (var statement in DebuggerCorpus.Schema)
                await session.ExecuteAsync(statement, cancellationToken: Token);
            foreach (var file in DebuggerCorpus.Files)
            {
                if (file.Fb5Only && engine == "Engine12")
                    continue;
                foreach (var statement in file.Statements)
                    await session.ExecuteAsync(statement, cancellationToken: Token);
                if (file.Run is not null && Call().Match(file.Run) is { Success: true } call && !NotComparable.Any(file.Name.Contains))
                    cases.Add((file.Name, call.Groups["name"].Value.Trim('"'), call.Groups["args"].Value, call.Groups["kind"].Value.StartsWith('e')));
            }
        }

        Assert.True(cases.Count > 60, $"only {cases.Count} procedures were found to run");

        var failures = new List<string>();
        foreach (var (file, name, arguments, _) in cases)
        {
            try
            {
                var problem = await Compare(engine, seed, name, arguments);
                if (problem is not null)
                    failures.Add($"{file}: {problem}");
            }
            catch (Exception ex) when (ex is CoreException or InstrumentationException or PsqlSyntaxException or InvalidOperationException)
            {
                failures.Add($"{file}: {ex.GetType().Name}: {(ex is InvalidOperationException ? ex.Message : ex.Message.ReplaceLineEndings(" "))}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        Assert.True(_matchedRows > 80, $"only {_matchedRows} result rows were compared");
    }

    private async Task<string?> Compare(string engine, string seed, string name, string arguments)
    {
        var fileA = NewFile();
        var fileB = NewFile();
        File.Copy(seed, fileA);
        File.Copy(seed, fileB);

        InstrumentationPlan plan;
        using (var session = await new FirebirdConnector().ConnectAsync(Settings(fileA), Token))
        {
            var target = DebugTarget.FromProcedure(await session.DescribeProcedureAsync(name.ToUpperInvariant() == name || name.Contains(' ') ? name : name.ToUpperInvariant(), Token));
            plan = await new RoutineSource(session).PrepareAsync(target, Token);
        }

        var target2 = plan.Entry;
        var inputs = Arguments(arguments);
        var block = PsqlInstrumenter.Generate(plan, inputs, new InstrumentOptions(Firebird4OrNewer: engine == "Engine13"));
        var reference = Reference(target2, block, inputs);

        Outcome original, instrumented;
        try
        {
            original = await Run(Settings(fileA), reference, block.Parameters, block);
            instrumented = await Run(Settings(fileB), block.Sql, block.Parameters, block, checkTrace: true);
        }
        catch (CoreException ex)
        {
            throw new InvalidOperationException($"{ex.Message}{Environment.NewLine}--- reference:{Environment.NewLine}{reference}{Environment.NewLine}--- instrumented block:{Environment.NewLine}{block.Sql}", ex);
        }

        var difference = original.Describe(instrumented);
        if (difference is null)
            _matchedRows += original.Results.Count(c => c == ';');
        return difference is null ? null : $"{difference}{Environment.NewLine}--- instrumented block:{Environment.NewLine}{block.Sql}";
    }

    private sealed record Outcome(string Results, string? Error, string State)
    {
        public string? Describe(Outcome other)
        {
            if (Results != other.Results)
                return $"results differ{Environment.NewLine}original: {Results} (error {Error}){Environment.NewLine}instrumented: {other.Results} (error {other.Error})";
            if (Error != other.Error)
                return $"errors differ: original '{Error}', instrumented '{other.Error}'";
            if (State != other.State)
                return $"database state differs{Environment.NewLine}original: {State}{Environment.NewLine}instrumented: {other.State}";
            return null;
        }
    }

    private static async Task<Outcome> Run(ConnectionSettings settings, string sql, IReadOnlyList<object?> parameters, InstrumentedBlock block, bool checkTrace = false)
    {
        using var session = await new FirebirdConnector().ConnectAsync(settings, Token);
        using var run = await session.StartDebugRunAsync(sql, parameters, new DebugRunOptions(), Token);
        var read = await run.ReadAsync(null, int.MaxValue, CancellationToken.None);
        var trace = DebugTrace.Decode(block, read.Rows);
        if (checkTrace)
            AssertConsistent(block, trace);

        var results = new StringBuilder();
        var rows = block.IsSelectable ? trace.Results : trace.FinalOutputs is { } final ? [final] : [];
        foreach (var row in rows)
            results.AppendJoin(" | ", row.Select(v => v.Display())).Append(" ; ");
        var error = read.Error is null ? null : $"{string.Join(",", read.Error.GdsCodes)}";
        return new Outcome(results.ToString(), error, await State(run));
    }

    // Result equality cannot see a wrong statement id, depth or variable index: every row must belong to the frame at its depth.
    private static void AssertConsistent(InstrumentedBlock block, DebugTrace trace)
    {
        var frameAt = new Dictionary<int, FrameTemplate> { [0] = block.Frames[0] };
        foreach (var e in trace.Events)
        {
            if (e.Kind == TraceKind.Enter)
            {
                Assert.InRange(e.Statement, 0, block.Frames.Count - 1);
                frameAt[e.Depth] = block.Frames[e.Statement];
                continue;
            }

            Assert.True(frameAt.TryGetValue(e.Depth, out var frame), $"{e.Kind} at depth {e.Depth} with no frame");
            if (e.Kind == TraceKind.Var)
                Assert.InRange(e.Variable, 0, frame.Variables.Count - 1);
            else if (e.Kind is TraceKind.Step or TraceKind.Handler or TraceKind.CallUninstrumented or TraceKind.Leave or TraceKind.Exit or TraceKind.Result)
            {
                var entry = block.Table.ById(e.Statement);
                Assert.True(entry is not null, $"{e.Kind} row with unknown statement {e.Statement}");
                Assert.True(ReferenceEquals(frame.Routine.Source, entry.Source), $"{e.Kind} row of statement {e.Statement} is not in the routine {frame.Name} at depth {e.Depth}");
            }
        }
    }

    // Every user table (rows sorted as text) and every generator, as seen from inside the run's transaction.
    private static async Task<string> State(IDebugRun run)
    {
        var text = new StringBuilder();
        var tables = await run.ControlAsync(
            "select trim(rdb$relation_name) from rdb$relations where coalesce(rdb$system_flag, 0) = 0 and rdb$view_blr is null order by 1", Token);
        foreach (var table in tables.Rows)
        {
            var data = await run.ControlAsync($"select * from \"{table[0]}\"", Token);
            text.Append(table[0]).Append(':');
            text.AppendJoin("/", data.Rows.Select(r => string.Join(",", r.Select(v => v is null ? "<null>" : v is byte[] b ? Convert.ToHexString(b) : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)))).Order(StringComparer.Ordinal));
            text.Append(';');
        }

        var generators = await run.ControlAsync(
            "execute block returns (n varchar(100), v bigint) as begin for select trim(rdb$generator_name) from rdb$generators "
            + "where coalesce(rdb$system_flag, 0) = 0 order by 1 into :n do begin execute statement 'select gen_id(\"' || n || '\", 0) from rdb$database' into :v; suspend; end end", Token);
        foreach (var generator in generators.Rows)
            text.Append(generator[0]).Append('=').Append(generator[1]).Append(';');
        return text.ToString();
    }

    // The routine as it is, called from a block that reports its results the way the instrumented block does.
    private static string Reference(DebugTarget target, InstrumentedBlock block, IReadOnlyList<DebugInput> inputs)
    {
        var p = block.Prefix;
        var frame = block.Frames[0];
        var sb = new StringBuilder("execute block");
        if (target.Inputs.Count > 0)
            sb.Append(" (").AppendJoin(", ", target.Inputs.Select(i => $"{PsqlInstrumenter.Quote(i.Name)} {i.DataType} = ?")).Append(')');
        sb.Append($" returns ({p}K smallint, {p}D integer, {p}S integer, {p}V smallint, {p}T varchar(4000) character set utf8, {p}B varchar(4000) character set octets, {p}N double precision, {p}L bigint) as\n");
        foreach (var output in target.Outputs)
            sb.Append($"declare variable {PsqlInstrumenter.Quote(output.Name)} {output.DataType};\n");
        sb.Append($"begin\n{p}D = 0;\n");

        var arguments = target.Inputs.Count > 0 ? "(" + string.Join(", ", target.Inputs.Select(i => ":" + PsqlInstrumenter.Quote(i.Name))) + ")" : string.Empty;
        var outputs = string.Join(", ", target.Outputs.Select(o => PsqlInstrumenter.Quote(o.Name)));
        var captures = string.Join("\n", frame.Outputs.Select(v => PsqlInstrumenter.CaptureVar(p, v, 4000)));
        if (block.IsSelectable)
            sb.Append($"for select {outputs} from {PsqlInstrumenter.Quote(target.Name)}{arguments} into {string.Join(", ", target.Outputs.Select(o => ":" + PsqlInstrumenter.Quote(o.Name)))} do\nbegin\n{captures}\n{p}K = 5; {p}S = 0; suspend;\nend\n");
        else
        {
            sb.Append($"execute procedure {PsqlInstrumenter.Quote(target.Name)}{arguments}");
            if (target.Outputs.Count > 0)
                sb.Append($" returning_values {string.Join(", ", target.Outputs.Select(o => ":" + PsqlInstrumenter.Quote(o.Name)))}");
            sb.Append($";\n{captures}\n{p}K = 4; {p}S = 0; suspend;\n");
        }

        return sb.Append("end").ToString();
    }

    // The arguments of a run line: numbers, 'strings', null, and typed literals (date '2024-02-27').
    private static List<DebugInput> Arguments(string text)
    {
        var inputs = new List<DebugInput>();
        if (string.IsNullOrWhiteSpace(text))
            return inputs;
        foreach (Match match in Argument().Matches(text))
        {
            var value = match.Groups["text"].Success ? match.Groups["text"].Value.Replace("''", "'")
                : match.Groups["plain"].Value.Equals("null", StringComparison.OrdinalIgnoreCase) ? null
                : match.Groups["plain"].Value;
            inputs.Add(new DebugInput(value));
        }
        return inputs;
    }

    private string NewFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"firestudio-diff-test-{Guid.NewGuid():N}.fdb");
        _files.Add(path);
        return path;
    }

    private static ConnectionSettings Settings(string path) => new() { Database = path, User = "SYSDBA" };

    [GeneratedRegex(@"^(?<kind>select \* from|execute procedure)\s+(?<name>""[^""]+""|\w+)\s*(\((?<args>.*)\))?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Call();

    [GeneratedRegex(@"\G\s*,?\s*(?:(?:date\s+|timestamp\s+|time\s+)?'(?<text>(?:[^']|'')*)'|(?<plain>[^,]+?))\s*(?=,|$)")]
    private static partial Regex Argument();
}
