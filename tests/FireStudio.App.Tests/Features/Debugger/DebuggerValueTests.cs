using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Trace;
using FireStudio.App.Tests.Diagnostics;

namespace FireStudio.App.Tests.Features.Debugger;

// What the trace records of each kind of value, read back and compared with what Firebird itself returns, on both
// engines: text in several character sets, empty and NULL, numbers, dates, floats exactly, blobs, a value cut at the
// recorded length. Also how the type of a declaration is read and how input defaults reach the block.
[Collection(nameof(CoreRuntimeTests))]
public sealed class DebuggerValueTests : IDisposable
{
    private readonly DebuggerSampleDatabase _database = new();

    public void Dispose() => _database.Dispose();

    public static TheoryData<string> Engines => DebuggerSampleDatabase.Engines;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static DebugValue Output(DebugTrace trace, int index) => trace.Results[0][index];

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task EveryKindOfValue_IsRecordedAsFirebirdHasIt(string engine)
    {
        var session = await _database.Open(engine);
        var (_, trace) = await DebuggerSampleDatabase.Trace(session, "VALUES_DEMO");
        var expected = (await session.ExecuteAsync("select * from values_demo", cancellationToken: Token)).Rows[0];
        string[] names = ["i", "n", "d", "t", "ts", "b", "f", "fl", "s_utf", "s_empty", "s_null", "s_none", "s_oct", "c_fixed", "bt", "bb", "s_long", "dom"];
        DebugValue V(string name) => Output(trace, Array.IndexOf(names, name));

        Assert.Equal("-7", V("i").Text);
        Assert.Equal("12.50", V("n").Text);
        Assert.Equal("2024-02-27", V("d").Text);
        Assert.Equal("10:20:30.1234", V("t").Text);
        Assert.Equal("2024-02-27 10:20:30.1234", V("ts").Text);
        Assert.Equal("TRUE", V("b").Text);
        Assert.Equal("3.14", V("dom").Text);

        // Floats are exact, not text.
        Assert.Equal(0.1, V("f").Number);
        Assert.Equal((double)(float)1.5, V("fl").Number);
        Assert.Equal(expected[Array.IndexOf(names, "f")], V("f").Number);

        // Text keeps accents and CJK; empty is not NULL; CHAR is padded.
        Assert.Equal("héllo wörld ñ 日本", V("s_utf").Text);
        Assert.Equal(16, V("s_utf").Length);
        Assert.False(V("s_empty").IsNull);
        Assert.Equal(string.Empty, V("s_empty").Text);
        Assert.True(V("s_null").IsNull);
        Assert.Equal("ab   ", V("c_fixed").Text);

        // OCTETS and NONE strings and binary blobs keep their bytes.
        Assert.Equal(new byte[] { 0x00, 0xFF, 0x10 }, V("s_oct").Bytes);
        Assert.Equal("abc"u8.ToArray(), V("s_none").Bytes);
        Assert.Equal(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, V("bb").Bytes);
        Assert.Equal(4, V("bb").Length);
        Assert.Equal("blob text ñ", V("bt").Text);

        // A value longer than the recorded length says so.
        var cut = V("s_long");
        Assert.True(cut.Truncated);
        Assert.Equal(5000, cut.Length);
        Assert.Equal(4000, cut.Text!.Length);
        Assert.Equal(expected[Array.IndexOf(names, "s_long")], new string('a', 0) + string.Concat(Enumerable.Repeat("ab", 2500)));
        Assert.StartsWith(cut.Text, (string)expected[Array.IndexOf(names, "s_long")]!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Firebird5Types_AreRecordedExactly()
    {
        var session = await _database.Open("Engine13");
        await session.ExecuteAsync(
            "create procedure values_fb5 returns (i128 int128, df decfloat(34), tz timestamp with time zone) as begin "
            + "i128 = 170141183460469231731687303715884105727; df = 12345.6789; tz = timestamp '2024-02-27 10:20:30.0000 +02:00'; suspend; end",
            cancellationToken: Token);

        var (_, trace) = await DebuggerSampleDatabase.Trace(session, "VALUES_FB5");

        Assert.Equal("170141183460469231731687303715884105727", Output(trace, 0).Text);
        Assert.Equal("12345.6789", Output(trace, 1).Text);
        Assert.Equal("2024-02-27 10:20:30.0000 +02:00", Output(trace, 2).Text);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task TypesAreRead_ByWhatFirebirdSaysOfThem(string engine)
    {
        var session = await _database.Open(engine);
        await session.ExecuteAsync("create table col_src (c_name varchar(10) character set win1252, c_oct varchar(5) character set octets)", cancellationToken: Token);
        var resolver = new TypeResolver(session);

        (string Type, CaptureKind Kind)[] cases =
        [
            ("INTEGER NOT NULL", CaptureKind.Scalar),
            ("NUMERIC(9,2)", CaptureKind.Scalar),
            ("DOUBLE PRECISION", CaptureKind.Double),
            ("FLOAT", CaptureKind.Double),
            ("VARCHAR(10) CHARACTER SET UTF8", CaptureKind.String),
            ("VARCHAR(10) CHARACTER SET WIN1252 COLLATE WIN_PTBR", CaptureKind.String),
            ("CHAR(3) CHARACTER SET OCTETS", CaptureKind.Bytes),
            ("VARCHAR(5) CHARACTER SET OCTETS", CaptureKind.Bytes),
            ("VARCHAR(5) CHARACTER SET NONE", CaptureKind.Bytes),
            ("BLOB SUB_TYPE TEXT", CaptureKind.BlobText),
            ("BLOB", CaptureKind.BlobBytes),
            ("BLOB SUB_TYPE BINARY", CaptureKind.BlobBytes),
            ("D_MONEY", CaptureKind.Scalar),
            ("TYPE OF D_MONEY", CaptureKind.Scalar),
            ("TYPE OF COLUMN COL_SRC.C_NAME", CaptureKind.String),
            ("TYPE OF COLUMN COL_SRC.C_OCT", CaptureKind.Bytes),
            ("DATE", CaptureKind.Scalar),
            ("BOOLEAN", CaptureKind.Scalar),
        ];
        foreach (var (type, kind) in cases)
            Assert.True(kind == (await resolver.ResolveAsync(type, Token)).Kind, $"{type} on {engine}");
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task InputDefaults_ReachTheBlock(string engine)
    {
        var session = await _database.Open(engine);
        var target = DebugTarget.FromProcedure(await session.DescribeProcedureAsync("WITH_DEFAULTS", Token));
        var plan = await new RoutineSource(session).PrepareAsync(target, Token);

        async Task<string> Run(params DebugInput[] inputs)
        {
            var block = PsqlInstrumenter.Generate(plan, inputs, new InstrumentOptions(Firebird4OrNewer: engine == "Engine13"));
            using var run = await session.StartDebugRunAsync(block.Sql, block.Parameters, new DebugRunOptions(), Token);
            var read = await run.ReadAsync(null, int.MaxValue, CancellationToken.None);
            Assert.Null(read.Error);
            return DebugTrace.Decode(block, read.Rows).Results.Single().Single().Display();
        }

        Assert.Equal("x5", await Run(new DebugInput(null, UseDefault: true), new DebugInput(null, UseDefault: true)));
        Assert.Equal("hi5", await Run(new DebugInput("hi"), new DebugInput(null, UseDefault: true)));
        Assert.Equal("x9", await Run(new DebugInput(null, UseDefault: true), new DebugInput("9")));
    }
}
