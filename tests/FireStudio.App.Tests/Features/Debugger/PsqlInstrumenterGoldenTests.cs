using System.IO;
using System.Text.RegularExpressions;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Psql;

namespace FireStudio.App.Tests.Features.Debugger;

// The generated block for a few routines, as text, for the Firebird 3 and the Firebird 4+ profile. The expected files
// are in Golden/. A change of the generator shows up here as a diff; after reading it, write the new files with
// FIRESTUDIO_UPDATE_GOLDEN=1 and commit them.
public sealed partial class PsqlInstrumenterGoldenTests
{
    private static readonly DebugParameter N = new("N", "INTEGER", false, null);

    private static DebugTarget Procedure(string name, string body, DebugParameter[]? inputs = null, DebugParameter[]? outputs = null) =>
        new(PsqlRoutineKind.Procedure, name, inputs ?? [], outputs ?? [], body);

    private static readonly Dictionary<string, (DebugTarget Entry, DebugTarget[] Callees, DebugInput[] Inputs)> Cases = new()
    {
        ["add-tax"] = (Procedure("ADD_TAX",
            "declare variable rate numeric(5,4);\nbegin\n  select rate from tax_rates where id = 1 into :rate;\n  total = amount * (1 + rate);\n  suspend;\nend",
            [new("AMOUNT", "NUMERIC(18,2)", false, null)], [new("TOTAL", "NUMERIC(18,2)", false, null)]), [], [new DebugInput("100")]),
        ["loops-and-handlers"] = (Procedure("LOOPS",
            "declare variable i integer = 0;\nbegin\n  lp: while (i < n) do\n  begin\n    i = i + 1;\n    if (i = 3) then leave lp;\n  end\n  for select id from t into :i do\n    if (i > 2) then exit;\n  when any do\n  begin\n    i = -1;\n    suspend;\n  end\nend",
            [N], [new("I", "INTEGER", false, null)]), [], [new DebugInput("5")]),
        ["call-exec"] = (Procedure("CALLER",
            "declare variable m integer;\nbegin\n  execute procedure leaf(:n) returning_values :m;\n  r = m + 1;\n  suspend;\nend",
            [N], [new("R", "INTEGER", false, null)]),
            [Procedure("LEAF", "begin\n  y = x * 2;\nend", [new("X", "INTEGER", false, null)], [new("Y", "INTEGER", false, null)])], [new DebugInput("4")]),
        ["call-for-select"] = (Procedure("RELAYER",
            "declare variable v integer;\nbegin\n  total = 0;\n  for select i from rows3(:n) into :v do\n    total = total + v;\n  suspend;\nend",
            [N], [new("TOTAL", "INTEGER", false, null)]),
            [Procedure("ROWS3", "begin\n  i = 1;\n  while (i <= n) do\n  begin\n    suspend;\n    i = i + 1;\n  end\nend", [N], [new("I", "INTEGER", false, null)])], [new DebugInput("3")]),
        ["prefix-collision"] = (Procedure("CLASH", "declare variable fs$k integer;\nbegin\n  fs$k = 1;\n  r = fs$k;\nend", [], [new("R", "INTEGER", false, null)]), [], []),
        ["autonomous-and-defaults"] = (Procedure("AUTO",
            "begin\n  in autonomous transaction do\n    insert into log values (:a);\n  b = a;\nend",
            [new("A", "VARCHAR(10)", false, "'x'")], [new("B", "VARCHAR(10)", false, null)]), [], [new DebugInput(null, UseDefault: true)]),
    };

    public static TheoryData<string, bool> Profiles
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (var name in Cases.Keys)
            {
                data.Add(name, false);
                data.Add(name, true);
            }
            return data;
        }
    }

    // Types without a database: enough for the generator to pick the capture column.
    private static ResolvedType TypeOf(string text)
    {
        var upper = text.ToUpperInvariant();
        return new ResolvedType(upper.StartsWith("VARCHAR") || upper.StartsWith("CHAR") ? CaptureKind.String : CaptureKind.Scalar, text);
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void TheGeneratedBlock_MatchesTheExpectedText(string name, bool firebird4)
    {
        var (entry, callees, inputs) = Cases[name];
        var routine = PsqlParser.ParseBody(entry.Body, PsqlRoutineKind.Procedure);
        var infos = new Dictionary<string, CalleeInfo>();
        foreach (var callee in callees)
        {
            var parsed = PsqlParser.ParseBody(callee.Body, PsqlRoutineKind.Procedure);
            infos[callee.Name] = new CalleeInfo(callee, parsed, null, PsqlInstrumenter.AllStatements(parsed).OfType<SimpleStatement>().Any(s => s.SimpleKind == StatementKind.Suspend));
        }

        var types = new[] { entry }.Concat(callees)
            .SelectMany(t => PsqlInstrumenter.RequiredTypes(t, t == entry ? routine : infos[t.Name].Routine!))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(t => t, TypeOf, StringComparer.OrdinalIgnoreCase);

        var block = PsqlInstrumenter.Generate(new InstrumentationPlan(entry, routine, infos, types), inputs, new InstrumentOptions(Firebird4OrNewer: firebird4));

        var actual = block.Sql.ReplaceLineEndings("\n");
        var path = Path.Combine(GoldenFolder(), $"{name}.{(firebird4 ? "fb5" : "fb3")}.sql");
        if (Environment.GetEnvironmentVariable("FIRESTUDIO_UPDATE_GOLDEN") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"No expected file {path}: run once with FIRESTUDIO_UPDATE_GOLDEN=1");
        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    [Fact]
    public void EveryTraceRowKindTheBlockWrites_IsOneTheDecoderKnows()
    {
        // The kinds in the generator's text are the ones of TraceKind: a number the decoder does not know would be lost.
        var known = Enum.GetValues<FireStudio.App.Features.Debugger.Trace.TraceKind>().Select(k => (int)k).ToHashSet();
        foreach (var name in Cases.Keys)
        {
            var text = File.Exists(Path.Combine(GoldenFolder(), $"{name}.fb5.sql")) ? File.ReadAllText(Path.Combine(GoldenFolder(), $"{name}.fb5.sql")) : string.Empty;
            foreach (Match m in KindAssignment().Matches(text))
                Assert.Contains(int.Parse(m.Groups[1].Value), known);
        }
    }

    // Golden/ in the source tree when running from a build of it, so updating writes where it is committed.
    private static string GoldenFolder()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "FireStudio.App.Tests.csproj")))
            folder = folder.Parent;
        return folder is null ? Path.Combine(AppContext.BaseDirectory, "Golden") : Path.Combine(folder.FullName, "Features", "Debugger", "Golden");
    }

    [GeneratedRegex(@"FS\d*\$K = (\d+);")]
    private static partial Regex KindAssignment();
}
