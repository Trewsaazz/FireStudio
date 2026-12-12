using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Trace;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Debugger;

// A temporary database per call to Open, on the bundled Firebird 3 (Engine12) or 5 (Engine13) engine, with the
// procedures the debugger tests call: leaf, mid (calls leaf), rows3, top (relays rows3, calls mid), fact (recursive),
// ping and pong (call each other), boom (divides by zero) and spin (a long loop). Everything is removed on Dispose.
public sealed class DebuggerSampleDatabase : IDisposable
{
    private readonly List<string> _files = [];
    private readonly List<IDatabaseSession> _sessions = [];

    public DebuggerSampleDatabase() => CoreRuntime.Initialize((_, _, _) => { });

    public static TheoryData<string> Engines => ["Engine13", "Engine12"];

    // Instruments the procedure, runs it to the end and decodes the whole trace. A null argument is SQL NULL.
    public static async Task<(InstrumentedBlock Block, DebugTrace Trace)> Trace(IDatabaseSession session, string procedure, params string?[] arguments)
    {
        var token = TestContext.Current.CancellationToken;
        var target = DebugTarget.FromProcedure(await session.DescribeProcedureAsync(procedure, token));
        var plan = await new RoutineSource(session).PrepareAsync(target, token);
        var firebird4 = session.Details.OdsMajor >= 13;
        var block = PsqlInstrumenter.Generate(plan, [.. arguments.Select(a => new DebugInput(a))], new InstrumentOptions(Firebird4OrNewer: firebird4));
        using var run = await session.StartDebugRunAsync(block.Sql, block.Parameters, new DebugRunOptions(), token);
        var read = await run.ReadAsync(null, int.MaxValue, CancellationToken.None);
        Assert.Null(read.Error);
        return (block, DebugTrace.Decode(block, read.Rows));
    }

    public void Dispose()
    {
        foreach (var session in _sessions)
            session.Dispose();
        CoreRuntime.Shutdown();
        foreach (var file in _files)
            File.Delete(file);
    }

    public async Task<IDatabaseSession> Open(string engine)
    {
        var path = Path.Combine(Path.GetTempPath(), $"firestudio-debugger-sample-{Guid.NewGuid():N}.fdb");
        _files.Add(path);
        var settings = new ConnectionSettings { Database = path, User = "SYSDBA" };
        if (engine == "Engine12")
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), path);
        else
            DatabaseConnection.Create(settings).Dispose();

        var session = await new FirebirdConnector().ConnectAsync(settings, TestContext.Current.CancellationToken);
        _sessions.Add(session);
        foreach (var statement in new[]
        {
            "create table audit (id integer, note varchar(40))",
            "create procedure leaf (x integer) returns (y integer) as begin y = x * 2; end",
            "create procedure mid (x integer) returns (y integer) as declare variable z integer; begin execute procedure leaf(:x) returning_values :z; y = z + 1; end",
            "create procedure rows3 (n integer) returns (i integer) as begin i = 1; while (i <= n) do begin suspend; i = i + 1; end end",
            "create procedure top (n integer) returns (total integer) as declare variable i integer; declare variable m integer; "
                + "begin total = 0; for select i from rows3(:n) into :i do begin execute procedure mid(:i) returning_values :m; total = total + m; end suspend; end",
            "create procedure fact (n integer) returns (r bigint) as declare variable m bigint; "
                + "begin if (n <= 1) then r = 1; else begin execute procedure fact(:n - 1) returning_values :m; r = m * n; end end",
            "create procedure pong (n integer) returns (r integer) as begin r = 0; end",
            "create procedure ping (n integer) returns (r integer) as declare variable m integer; "
                + "begin if (n <= 0) then r = 100; else begin execute procedure pong(:n - 1) returning_values :m; r = m + 1; end end",
            "alter procedure pong (n integer) returns (r integer) as declare variable m integer; "
                + "begin if (n <= 0) then r = 200; else begin execute procedure ping(:n - 1) returning_values :m; r = m + 1; end end",
            "create procedure boom (n integer) returns (r integer) as begin insert into audit values (1, 'before'); r = 10 / n; end",
            "create procedure spin (n integer) returns (r integer) as declare variable i integer = 0; begin while (i < n) do i = i + 1; r = i; end",
            "create procedure auto_note (s varchar(40)) as begin in autonomous transaction do insert into audit values (1, :s); end",
            "create domain d_money as numeric(18,2)",
            "create procedure with_defaults (a varchar(10) default 'x', n integer default 5) returns (r varchar(20)) as begin r = a || n; suspend; end",
            "create procedure values_demo returns (i smallint, n numeric(18,2), d date, t time, ts timestamp, b boolean, f double precision, fl float, "
                + "s_utf varchar(40) character set utf8, s_empty varchar(10) character set utf8, s_null varchar(10) character set utf8, "
                + "s_none varchar(10) character set none, s_oct varchar(10) character set octets, c_fixed char(5) character set utf8, "
                + "bt blob sub_type text, bb blob sub_type binary, s_long varchar(8000) character set utf8, dom d_money) as begin "
                + "i = -7; n = 12.50; d = date '2024-02-27'; t = time '10:20:30.1234'; ts = timestamp '2024-02-27 10:20:30.1234'; b = true; f = 0.1; fl = 1.5; "
                + "s_utf = 'héllo wörld ñ 日本'; s_empty = ''; s_null = null; s_none = 'abc'; s_oct = x'00FF10'; c_fixed = 'ab'; "
                + "bt = 'blob text ñ'; bb = x'DEADBEEF'; s_long = rpad('', 5000, 'ab'); dom = 3.14; suspend; end",
        })
            await session.ExecuteAsync(statement, cancellationToken: TestContext.Current.CancellationToken);
        return session;
    }
}
