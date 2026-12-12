using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Debugger;

// Triggers by emulated firing (plan 7.7): the trigger body runs as an instrumented block whose NEW and OLD are the
// values the user gave. For a BEFORE trigger the final NEW values must equal those of the real DML run.
[Collection(nameof(CoreRuntimeTests))]
public sealed class DebuggerTriggerTests : IDisposable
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

    private static readonly string[] Columns = ["ID", "NAME", "QTY", "TOTAL", "NOTE"];

    private async Task<IDatabaseSession> Open(string engine)
    {
        var session = await _database.Open(engine);
        foreach (var statement in new[]
        {
            "create table items (id integer not null primary key, name varchar(30), qty integer, total integer, note varchar(60))",
            "create table trig_log (id integer, note varchar(60))",
            "create procedure bump (x integer) returns (y integer) as begin y = x + 1; end",
            """
            create trigger items_bi for items active before insert or update position 0 as
            begin
                if (inserting) then
                    new.note = 'ins';
                else if (updating) then
                    new.note = 'upd from ' || coalesce(old.qty, -1);
                new.total = new.qty * 2;
                if (new.qty > 100) then
                    new.qty = 100;
                execute procedure bump(new.qty) returning_values new.name;
                insert into trig_log values (new.id, new.note);
            end
            """,
            """
            create trigger items_ad for items active after delete position 0 as
            begin
                insert into trig_log values (old.id, 'deleted ' || old.name);
            end
            """,
        })
        {
            await session.ExecuteAsync(statement, cancellationToken: Token);
        }

        return session;
    }

    private async Task<DebugSession> Debug(IDatabaseSession session, string trigger, string @event, IReadOnlyDictionary<string, string?> values, DebugLaunchOptions? options = null)
    {
        var definition = await session.DescribeTriggerAsync(trigger, Token);
        var target = DebugTarget.FromTrigger(definition, Columns, triggerEvent: @event);
        var inputs = target.Inputs.Select(p => new DebugInput(values.GetValueOrDefault(p.Name))).ToList();
        return await _service.StartAsync(session, target, inputs, options, Token);
    }

    private static async Task<IReadOnlyDictionary<string, string?>> Finish(DebugSession session)
    {
        await session.ContinueAsync(Token);
        Assert.Equal(DebugState.Ended, session.State);
        var outputs = session.Block.Frames[0].Outputs.ToList();
        return outputs.Zip(session.Trace.FinalOutputs!).ToDictionary(p => p.First.Name, p => (string?)(p.Second.IsNull ? null : p.Second.Display().Trim('\'')));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Insert_FinalNewValues_EqualTheRealInsert(string engine)
    {
        var session = await Open(engine);

        // The real thing (the session commits), removed again afterwards.
        await session.ExecuteAsync("insert into items (id, name, qty) values (1, 'a', 150)", cancellationToken: Token);
        var real = (await session.ExecuteAsync("select note, total, qty from items where id = 1", cancellationToken: Token)).Rows[0];
        await session.ExecuteAsync("delete from items", cancellationToken: Token);

        var debug = await Debug(session, "ITEMS_BI", "INSERT", new Dictionary<string, string?> { ["NEW.ID"] = "1", ["NEW.NAME"] = "a", ["NEW.QTY"] = "150" });
        var final = await Finish(debug);

        Assert.Equal(real[0], final["NEW.NOTE"]);
        Assert.Equal(Convert.ToString(real[1]), final["NEW.TOTAL"]);
        Assert.Equal(Convert.ToString(real[2]), final["NEW.QTY"]);
        Assert.Equal("ins", final["NEW.NOTE"]);
        Assert.Equal("300", final["NEW.TOTAL"]);
        Assert.Equal("100", final["NEW.QTY"]);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Update_SeesOldAndNew_AndEqualsTheRealUpdate(string engine)
    {
        var session = await Open(engine);
        await session.ExecuteAsync("insert into items (id, name, qty, total, note) values (1, 'a', 5, 10, 'x')", cancellationToken: Token);
        await session.ExecuteAsync("update items set qty = 7 where id = 1", cancellationToken: Token);
        var real = (await session.ExecuteAsync("select note, total, qty from items where id = 1", cancellationToken: Token)).Rows[0];

        var values = new Dictionary<string, string?>
        {
            ["OLD.ID"] = "1", ["OLD.NAME"] = "a", ["OLD.QTY"] = "5", ["OLD.TOTAL"] = "10", ["OLD.NOTE"] = "x",
            ["NEW.ID"] = "1", ["NEW.NAME"] = "a", ["NEW.QTY"] = "7", ["NEW.TOTAL"] = "10", ["NEW.NOTE"] = "x",
        };
        var debug = await Debug(session, "ITEMS_BI", "UPDATE", values);
        var final = await Finish(debug);

        Assert.Equal(real[0], final["NEW.NOTE"]);
        Assert.Equal("upd from 5", final["NEW.NOTE"]);
        Assert.Equal(Convert.ToString(real[1]), final["NEW.TOTAL"]);
        Assert.Equal("14", final["NEW.TOTAL"]);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Stepping_ShowsNewAndOldAsVariables_AndAssignmentsToNewAreRecorded(string engine)
    {
        var session = await Open(engine);
        var debug = await Debug(session, "ITEMS_BI", "INSERT", new Dictionary<string, string?> { ["NEW.ID"] = "1", ["NEW.QTY"] = "4" });

        var names = debug.Block.Frames[0].Variables.Select(v => v.Name).ToList();
        Assert.Contains("NEW.QTY", names);
        Assert.Contains("OLD.QTY", names);
        var total = debug.Block.Frames[0].Variables.Single(v => v.Name == "NEW.TOTAL").Index;
        Assert.True(debug.Trace.ValueOf(0, total).IsNull);

        // The statement after `new.total = new.qty * 2;` shows the new value.
        var assign = debug.Block.Table.Entries.First(e => e.Kind == StatementKind.Assign && debug.Block.Table.Entries.Count > 0 && e.Line == LineOfStatement(debug, "new.total = "));
        await debug.RunToStatementAsync(assign.Id, Token);
        await debug.StepAsync(StepKind.Over, Token);
        Assert.Equal("8", debug.Trace.ValueOf(0, total).Display());
    }

    private static int LineOfStatement(DebugSession session, string text)
    {
        var source = session.Block.Frames[0].Routine.Source;
        return source.Lines.LineOf(source.Text.IndexOf(text, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Delete_UsesOldOnly_AndAnAfterTriggerHasNoWritableNew(string engine)
    {
        var session = await Open(engine);
        var definition = await session.DescribeTriggerAsync("ITEMS_AD", Token);
        var target = DebugTarget.FromTrigger(definition, Columns);
        Assert.Equal("DELETE", target.TriggerEvent);
        Assert.DoesNotContain(target.Inputs, p => p.Writable);

        var inputs = target.Inputs.Select(p => new DebugInput(p.Name == "OLD.ID" ? "9" : p.Name == "OLD.NAME" ? "gone" : null)).ToList();
        var debug = await _service.StartAsync(session, target, inputs, null, Token);
        await debug.ContinueAsync(Token);

        Assert.Equal(DebugState.Ended, debug.State);
        Assert.Empty(debug.Block.Frames[0].Outputs);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task ANewColumnTheTableDoesNotHave_IsReportedWithItsLine(string engine)
    {
        var session = await Open(engine);
        var definition = await session.DescribeTriggerAsync("ITEMS_BI", Token);
        var target = DebugTarget.FromTrigger(definition, Columns, body: "begin\n  new.nothing = 1;\nend", triggerEvent: "INSERT");

        var ex = await Assert.ThrowsAsync<InstrumentationException>(() =>
            _service.StartAsync(session, target, [.. target.Inputs.Select(_ => new DebugInput(null))], null, Token));
        Assert.Contains("Line 2", ex.Message);
        Assert.Contains("NEW.NOTHING", ex.Message);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task NothingIsKept_TheTriggersWritesRollBack(string engine)
    {
        var session = await Open(engine);
        var debug = await Debug(session, "ITEMS_BI", "INSERT", new Dictionary<string, string?> { ["NEW.ID"] = "1", ["NEW.QTY"] = "1" });
        await Finish(debug);
        debug.Dispose();

        var log = await session.ExecuteAsync("select count(*) from trig_log", cancellationToken: Token);
        Assert.Equal(0L, Convert.ToInt64(log.Rows[0][0]));
    }

    // A colon in front (:new.col), quoted column names, mixed case and NEW inside a subquery and a cursor all read the
    // same variable.
    [Theory]
    [MemberData(nameof(Engines))]
    public async Task ColonQuotedAndNestedReferences_AllReadTheSameVariables(string engine)
    {
        var session = await Open(engine);
        var definition = await session.DescribeTriggerAsync("ITEMS_BI", Token);
        const string body = """
            declare variable n integer;
            begin
              insert into trig_log values (:new.id, :New.name);
              select count(*) from trig_log where id = :new.id and note = :NEW."NAME" into :n;
              for select id from trig_log where id = new.id into :n do
                new.note = 'ok ' || :n || ' ' || new."NAME";
              if (new.qty is null and not (updating or deleting)) then new.qty = coalesce(:old.qty, 0) + 1;
            end
            """;
        var target = DebugTarget.FromTrigger(definition, Columns, body, "INSERT");
        var values = new Dictionary<string, string?> { ["NEW.ID"] = "7", ["NEW.NAME"] = "abc" };
        var debug = await _service.StartAsync(session, target, [.. target.Inputs.Select(p => new DebugInput(values.GetValueOrDefault(p.Name)))], null, Token);

        var final = await Finish(debug);

        Assert.Equal("ok 7 abc", final["NEW.NOTE"]);
        Assert.Equal("1", final["NEW.QTY"]);
    }

    // A database trigger has no NEW and OLD and no event: its body runs as it is.
    [Theory]
    [MemberData(nameof(Engines))]
    public async Task ADatabaseTrigger_RunsWithNoRowAndNoEvent(string engine)
    {
        var session = await Open(engine);
        var target = DebugTarget.FromTrigger("ON_CONNECT", null, before: false, [], [], "begin\n  insert into trig_log values (0, 'connected');\n  if (inserting) then exit;\nend");
        Assert.Empty(target.Inputs);

        var debug = await _service.StartAsync(session, target, [], null, Token);
        await debug.ContinueAsync(Token);

        Assert.Equal(DebugState.Ended, debug.State);
        debug.Dispose();
        Assert.Equal(0L, Convert.ToInt64((await session.ExecuteAsync("select count(*) from trig_log", cancellationToken: Token)).Rows[0][0]));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task DdlTrigger_InlinesStaticAndDynamicContextKeys(string engine)
    {
        var session = await Open(engine);
        const string body = """
            declare variable k varchar(40) = 'OBJECT_NAME';
            declare variable ev varchar(40);
            declare variable obj varchar(40);
            begin
                ev = rdb$get_context('DDL_TRIGGER', 'EVENT_TYPE');
                obj = rdb$get_context('DDL_TRIGGER', :k);
                insert into trig_log values (1, coalesce(:ev, '') || ':' || coalesce(:obj, ''));
            end
            """;
        var target = DebugTarget.FromDdlTrigger("DDL_AUDIT", "ANY DDL STATEMENT", body);
        var vals = new Dictionary<string, string?> { ["DDL.EVENT_TYPE"] = "DROP", ["DDL.OBJECT_NAME"] = "ITEMS" };
        var inputs = target.Inputs.Select(p => new DebugInput(vals.GetValueOrDefault(p.Name))).ToList();
        var debug = await _service.StartAsync(session, target, inputs, null, Token);
        await debug.ContinueAsync(Token);

        Assert.Equal(DebugState.Ended, debug.State);
        var written = await debug.ControlAsync("select note from trig_log where id = 1", Token);
        Assert.Equal("DROP:ITEMS", Assert.Single(written.Rows)[0]);
        await debug.StopAsync();
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task FireAllTriggers_ChainMatchesRealInsert_AndEmitsRowWriteSkippedMarker(string engine)
    {
        var session = await Open(engine);
        await session.ExecuteAsync(
            """
            create trigger items_bi_1 for items active before insert position 1 as
            begin
                new.qty = new.qty + 5;
                new.total = new.qty * 10;
            end
            """, cancellationToken: Token);
        await session.ExecuteAsync(
            """
            create trigger items_ai_0 for items active after insert position 0 as
            begin
                insert into trig_log values (new.id, 'after ' || new.total);
            end
            """, cancellationToken: Token);

        // Real insert on the database.
        await session.ExecuteAsync("insert into items (id, name, qty) values (10, 'widget', 3)", cancellationToken: Token);
        var real = (await session.ExecuteAsync("select qty, total from items where id = 10", cancellationToken: Token)).Rows[0];
        var realAfterLog = (await session.ExecuteAsync("select note from trig_log where id = 10 and note starting with 'after '", cancellationToken: Token)).Rows[0][0];
        await session.ExecuteAsync("delete from items", cancellationToken: Token);
        await session.ExecuteAsync("delete from trig_log", cancellationToken: Token);

        var def = await session.DescribeTriggerAsync("ITEMS_BI", Token);
        var target = DebugTarget.FromTrigger(def, Columns, triggerEvent: "INSERT");
        var vals = new Dictionary<string, string?> { ["NEW.ID"] = "10", ["NEW.NAME"] = "widget", ["NEW.QTY"] = "3" };
        var inputs = target.Inputs.Select(p => new DebugInput(vals.GetValueOrDefault(p.Name))).ToList();
        var debug = await _service.StartAsync(session, target, inputs, new DebugLaunchOptions(FireAllTriggers: true), Token);
        var final = await Finish(debug);

        Assert.Equal(Convert.ToString(real[0]), final["NEW.QTY"]);
        Assert.Equal(Convert.ToString(real[1]), final["NEW.TOTAL"]);
        Assert.Contains(debug.Trace.Events, e => e.Kind == FireStudio.App.Features.Debugger.Trace.TraceKind.CallUninstrumented
            && e.Statement == 0 && e.Text == "Row write (skipped in emulated firing)");
        var debugAfterLog = (await debug.ControlAsync("select note from trig_log where id = 10 and note starting with 'after '", Token)).Rows[0][0];
        Assert.Equal(realAfterLog, debugAfterLog);
        await debug.StopAsync();
    }
}
