using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.Bridge;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.App.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.Debugger;

// The Debug panel's view model on a real temporary database (both engines) with fake dialogs: the walkthrough of the plan
// (breakpoints, the launch dialog, stopping at a breakpoint, stepping into a callee and out, changed values, hover, stop,
// restart), without a window.
[Collection(nameof(CoreRuntimeTests))]
public sealed class DebuggerViewModelTests : IDisposable
{
    private const string Calc = """
        create procedure calc (n integer) returns (total integer) as
        declare variable i integer;
        begin
            total = 0;
            i = 1;
            while (i <= n) do
            begin
                execute procedure leaf(:i) returning_values :total;
                i = i + 1;
            end
        end
        """;

    private readonly DebuggerSampleDatabase _database = new();
    private readonly DebuggerService _service = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly string _settingsPath = Path.Combine(Path.GetTempPath(), $"firestudio-debug-settings-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        _service.Dispose();
        _database.Dispose();
    }

    public static TheoryData<string> Engines => DebuggerSampleDatabase.Engines;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The editors the panel can find: the ones opened so far, by routine name.
    private sealed class Host(ActiveConnection connection) : IDebugDocumentHost
    {
        public Dictionary<string, ProcedureEditorViewModel> Open { get; } = [];

        public IDebuggableDocument? ActiveDocument { get; set; }

        public IDebuggableDocument? Find(ActiveConnection c, string routineKey) => Open.Values.FirstOrDefault(e => e.RoutineKey == routineKey);

        public async Task<IDebuggableDocument?> ShowAsync(ActiveConnection c, PsqlRoutineKind kind, string? package, string routineName)
        {
            if (!Open.TryGetValue(routineName, out var editor))
            {
                editor = new ProcedureEditorViewModel(connection, "test.fdb", routineName);
                await editor.LoadAsync();
                Open[routineName] = editor;
            }
            ActiveDocument = editor;
            return editor;
        }
    }

    private sealed record Fixture(DebuggerViewModel Panel, Host Host, ProcedureEditorViewModel Editor, ActiveConnection Connection, BreakpointStore Breakpoints);

    private async Task<Fixture> Open(string engine, bool production = false)
    {
        var session = await _database.Open(engine);
        await session.ExecuteAsync(Calc, cancellationToken: Token);
        var connection = new ActiveConnection(session, savedConnectionId: null, isProduction: production);
        var host = new Host(connection);
        var breakpoints = new BreakpointStore(null);
        var panel = new DebuggerViewModel(_service, _dialogs, breakpoints, new SettingsStore(_settingsPath, NullLogger<SettingsStore>.Instance)) { Host = host };
        var editor = (ProcedureEditorViewModel)(await host.ShowAsync(connection, PsqlRoutineKind.Procedure, null, "CALC"))!;
        panel.Attach(editor);
        _dialogs.DebugLaunchHandler = launch =>
        {
            launch.Inputs[0].Value = "3";
            return true;
        };
        return new Fixture(panel, host, editor, connection, breakpoints);
    }

    private static int LineOf(string body, string text)
    {
        var index = body.IndexOf(text, StringComparison.Ordinal);
        Assert.True(index >= 0, text);
        return body[..index].Count(c => c == '\n') + 1;
    }

    private static string Row(DebuggerViewModel panel, string name) => panel.Variables.Single(v => v.Name == name).Value;

    private static string TextOf(ProcedureEditorViewModel editor, FireStudio.App.Features.Debugger.Psql.TextSpan span) => editor.Body[span.Start..span.End];

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task ABreakpointOnALineWithoutAStatement_MovesToTheNextStatement(string engine)
    {
        var f = await Open(engine);
        var declare = LineOf(f.Editor.Body, "declare variable i");
        var firstStatement = LineOf(f.Editor.Body, "total = 0;");

        Assert.Null(((IDebuggableDocument)f.Editor).ToggleBreakpoint(declare));
        Assert.Equal([firstStatement], f.Editor.BreakpointLines);
        Assert.Equal([firstStatement], f.Breakpoints.Get(f.Connection, "PROCEDURE:CALC"));

        // The same click again removes it; a line below the last statement has none to land on.
        Assert.Null(((IDebuggableDocument)f.Editor).ToggleBreakpoint(declare));
        Assert.Empty(f.Editor.BreakpointLines);
        Assert.NotNull(((IDebuggableDocument)f.Editor).ToggleBreakpoint(f.Editor.Body.Count(c => c == '\n') + 40));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Start_StopsAtTheBreakpoint_AndShowsStackVariablesAndTheCurrentStatement(string engine)
    {
        var f = await Open(engine);
        var line = LineOf(f.Editor.Body, "i = i + 1;");
        ((IDebuggableDocument)f.Editor).ToggleBreakpoint(line);
        Assert.False(f.Panel.IsVisible); // out of the way until a run starts
        var changed = new List<string?>();
        f.Panel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        await f.Panel.StartOrContinueCommand.ExecuteAsync(null);

        Assert.True(f.Panel.IsVisible);
        Assert.Contains(nameof(DebuggerViewModel.IsSessionActive), changed); // the status bar follows this
        var launch = Assert.Single(_dialogs.DebugLaunches);
        Assert.Equal(["N"], launch.Inputs.Select(i => i.Name));
        Assert.True(f.Panel.IsPaused);
        Assert.Equal(DebugState.Paused, f.Panel.Session!.State);
        Assert.Equal(["CALC"], f.Panel.CallStack.Select(s => s.Routine));
        Assert.Equal(line, f.Panel.CallStack[0].Line);
        Assert.Equal("3", Row(f.Panel, "N"));
        Assert.Equal("1", Row(f.Panel, "I"));
        Assert.Equal("2", Row(f.Panel, "TOTAL"));
        Assert.Equal("i = i + 1", TextOf(f.Editor, f.Editor.Presentation!.Current!.Value));
        Assert.False(f.Editor.CanEditBody);

        // The next stop changes I; the unchanged N is not marked.
        await f.Panel.ContinueCommand.ExecuteAsync(null);
        Assert.Equal("2", Row(f.Panel, "I"));
        Assert.True(f.Panel.Variables.Single(v => v.Name == "I").Changed);
        Assert.False(f.Panel.Variables.Single(v => v.Name == "N").Changed);

        // Hover reads the value of a variable of the statement the run is at.
        Assert.Equal("2", f.Editor.ValueLookup!("i"));
        Assert.Null(f.Editor.ValueLookup("nothing"));

        await f.Panel.StopCommand.ExecuteAsync(null);
        Assert.False(f.Panel.IsSessionActive);
        Assert.Null(f.Editor.Presentation);
        Assert.Null(f.Editor.ValueLookup);
        Assert.True(f.Editor.CanEditBody);
        Assert.Contains(f.Panel.Log, l => l.Contains("rolled back", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Stepping_IntoACalleeOpensItsEditor_AndOutComesBack(string engine)
    {
        var f = await Open(engine);

        // With no run yet, Step into starts one that pauses on the first statement.
        await f.Panel.StepIntoCommand.ExecuteAsync(null);
        Assert.Equal("total = 0", TextOf(f.Editor, f.Editor.Presentation!.Current!.Value));

        await f.Panel.StepOverCommand.ExecuteAsync(null);
        await f.Panel.StepOverCommand.ExecuteAsync(null);
        await f.Panel.StepIntoCommand.ExecuteAsync(null);
        Assert.Equal("execute procedure leaf(:i) returning_values :total", TextOf(f.Editor, f.Editor.Presentation!.Current!.Value));

        await f.Panel.StepIntoCommand.ExecuteAsync(null);
        Assert.Equal(["LEAF", "CALC"], f.Panel.CallStack.Select(s => s.Routine));
        var leaf = f.Host.Open["LEAF"];
        Assert.Same(leaf, f.Host.ActiveDocument);
        Assert.Equal("y = x * 2", TextOf(leaf, leaf.Presentation!.Current!.Value));
        // The caller waits, marked with its own statement.
        Assert.Null(f.Editor.Presentation!.Current);
        Assert.Equal("execute procedure leaf(:i) returning_values :total", TextOf(f.Editor, Assert.Single(f.Editor.Presentation.Callers)));
        Assert.False(leaf.CanEditBody);

        await f.Panel.StepOutCommand.ExecuteAsync(null);
        Assert.Equal(["CALC"], f.Panel.CallStack.Select(s => s.Routine));
        Assert.Same(f.Editor, f.Host.ActiveDocument);
        Assert.NotNull(f.Editor.Presentation!.Current);
        Assert.Null(leaf.Presentation);
        Assert.True(leaf.CanEditBody);

        await f.Panel.StopCommand.ExecuteAsync(null);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Restart_RunsAgainWithTheSameValuesAndWithoutAskingAgain(string engine)
    {
        var f = await Open(engine);
        ((IDebuggableDocument)f.Editor).ToggleBreakpoint(LineOf(f.Editor.Body, "i = i + 1;"));
        await f.Panel.StartOrContinueCommand.ExecuteAsync(null);
        await f.Panel.ContinueCommand.ExecuteAsync(null);
        Assert.Equal("2", Row(f.Panel, "I"));

        await f.Panel.RestartCommand.ExecuteAsync(null);

        Assert.Single(_dialogs.DebugLaunches);
        Assert.True(f.Panel.IsPaused);
        Assert.Equal("1", Row(f.Panel, "I"));
        Assert.Equal("3", Row(f.Panel, "N"));
        await f.Panel.StopCommand.ExecuteAsync(null);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task ARunThatEnds_ShowsItsResultAndLeavesTheEditorEditable(string engine)
    {
        var f = await Open(engine);

        await f.Panel.StartOrContinueCommand.ExecuteAsync(null);

        Assert.False(f.Panel.IsSessionActive);
        Assert.Equal(DebugState.Ended, f.Panel.Session!.State);
        Assert.Null(f.Editor.Presentation);
        Assert.True(f.Editor.CanEditBody);
        Assert.Equal("6", f.Panel.Session.Trace.FinalOutputs![0].Display());
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task TheLaunchDialog_NamesWhatTheRollbackCannotUndo_AndWarnsAboutUnappliedText(string engine)
    {
        var f = await Open(engine);
        await f.Connection.Session.ExecuteAsync(
            "create procedure noted (s varchar(10)) as begin in autonomous transaction do insert into audit values (1, :s); end".Replace("noted", "NOTED2"),
            cancellationToken: Token);
        var noted = new ProcedureEditorViewModel(f.Connection, "test.fdb", "NOTED2");
        await noted.LoadAsync();
        f.Host.ActiveDocument = noted;
        _dialogs.DebugLaunchHandler = launch =>
        {
            launch.Inputs[0].Value = "x";
            return false;
        };

        await f.Panel.StartOrContinueCommand.ExecuteAsync(null);

        var launch = Assert.Single(_dialogs.DebugLaunches);
        var finding = Assert.Single(launch.Findings);
        Assert.Equal(SideEffectKind.AutonomousTransaction, finding.Kind);
        Assert.Contains("rolled back", finding.Message);
        launch.ContainAutonomous = false;
        Assert.Contains("commits for real", Assert.Single(launch.Findings).Message);
        Assert.Null(launch.Banner);

        noted.Body = noted.Body.Replace("insert", "insert  ", StringComparison.Ordinal);
        Assert.True(noted.DiffersFromDatabase);
        var edited = new DebugLaunchViewModel(noted.DebugTarget!, noted.DiffersFromDatabase, isProduction: false);
        Assert.False(string.IsNullOrEmpty(edited.Banner));
        Assert.False(f.Panel.IsSessionActive);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task AProductionConnection_AsksFirst_AndStartsReadOnly(string engine)
    {
        var f = await Open(engine, production: true);
        _dialogs.ConfirmAnswer = false;

        await f.Panel.StartOrContinueCommand.ExecuteAsync(null);
        Assert.Empty(_dialogs.DebugLaunches);
        Assert.Single(_dialogs.ConfirmMessages);

        _dialogs.ConfirmAnswer = true;
        await f.Panel.StartOrContinueCommand.ExecuteAsync(null);

        Assert.True(Assert.Single(_dialogs.DebugLaunches).ReadOnlyTransaction);
        Assert.Equal(DebugState.Ended, f.Panel.Session!.State);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Watches_AreEvaluatedAtEveryPause_AndInTheFrameSelectedInTheStack(string engine)
    {
        var f = await Open(engine);
        ((IDebuggableDocument)f.Editor).ToggleBreakpoint(LineOf(f.Editor.Body, "execute procedure leaf"));

        // A watch can be written before the run; it has no value until the run pauses.
        f.Panel.NewWatch = "n * 10 + i";
        await f.Panel.AddWatchCommand.ExecuteAsync(null);
        f.Panel.NewWatch = "n * 10 + i"; // the same text again is not added twice
        await f.Panel.AddWatchCommand.ExecuteAsync(null);
        f.Panel.NewWatch = "i / 0";
        await f.Panel.AddWatchCommand.ExecuteAsync(null);
        f.Panel.NewWatch = "1; delete from rdb$database";
        await f.Panel.AddWatchCommand.ExecuteAsync(null);
        Assert.Equal(3, f.Panel.Watches.Count);
        Assert.All(f.Panel.Watches, w => Assert.Equal(string.Empty, w.Value));

        await f.Panel.StartOrContinueCommand.ExecuteAsync(null);

        Assert.Equal("31", f.Panel.Watches[0].Value);
        Assert.False(f.Panel.Watches[0].IsError);
        Assert.True(f.Panel.Watches[1].IsError); // division by zero: Firebird's message, not a crash
        Assert.True(f.Panel.Watches[2].IsError);
        Assert.Contains(";", f.Panel.Watches[2].Value);

        await f.Panel.ContinueCommand.ExecuteAsync(null);
        Assert.Equal("32", f.Panel.Watches[0].Value);

        // Picking the frame of the callee evaluates the watches there; it has no N, so the expression is an error.
        await f.Panel.StepIntoCommand.ExecuteAsync(null);
        Assert.Equal(2, f.Panel.CallStack.Count);
        Assert.True(f.Panel.Watches[0].IsError); // the callee's own frame is the one shown
        f.Panel.SelectedFrame = f.Panel.CallStack.Last();
        await f.Panel.WatchesEvaluated;
        Assert.Equal("32", f.Panel.Watches[0].Value);
        Assert.False(f.Panel.Watches[0].IsError);

        f.Panel.RemoveWatchCommand.Execute(f.Panel.Watches[1]);
        Assert.Equal(2, f.Panel.Watches.Count);

        await f.Panel.StopCommand.ExecuteAsync(null);
        Assert.All(f.Panel.Watches, w => Assert.Equal(string.Empty, w.Value));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task ANewProcedure_CannotBeDebuggedYet_AndTheLogSaysWhy(string engine)
    {
        var f = await Open(engine);
        var created = new ProcedureEditorViewModel(f.Connection, "test.fdb", name: null);
        await created.LoadAsync();
        f.Host.ActiveDocument = created;

        Assert.True(f.Panel.CanStartHere); // the key is taken, the log says why nothing starts
        await f.Panel.StepIntoCommand.ExecuteAsync(null);

        Assert.Empty(_dialogs.DebugLaunches);
        Assert.True(f.Panel.IsVisible); // the reason is not left in a hidden panel
        Assert.Contains(f.Panel.Log, l => l.Contains("Apply the procedure first", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task TextFirebirdCannotBeInstrumented_IsReportedAtItsPosition_AndNothingStarts(string engine)
    {
        var f = await Open(engine);
        f.Editor.Body = "begin\n  total = ;\n  while\nend";
        int? shown = null;
        f.Editor.ErrorPositionFound += (_, offset) => shown = offset;

        await f.Panel.StartOrContinueCommand.ExecuteAsync(null);

        Assert.False(f.Panel.IsSessionActive);
        Assert.True(f.Panel.IsVisible);
        Assert.NotNull(shown);
        Assert.Contains(f.Panel.Log, l => l.Contains("cannot be debugged", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task ClosingTheEditor_AsksToStopTheRun(string engine)
    {
        var f = await Open(engine);
        ((IDebuggableDocument)f.Editor).ToggleBreakpoint(LineOf(f.Editor.Body, "i = i + 1;"));
        await f.Panel.StartOrContinueCommand.ExecuteAsync(null);

        _dialogs.ConfirmAnswer = false;
        Assert.False(await f.Panel.ConfirmCloseAsync(f.Editor));
        Assert.True(f.Panel.IsSessionActive);

        _dialogs.ConfirmAnswer = true;
        Assert.True(await f.Panel.ConfirmCloseAsync(f.Editor));
        Assert.False(f.Panel.IsSessionActive);
        Assert.True(f.Editor.CanEditBody);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Disconnecting_AsksToStopTheRun_AndOnlyAConnectionWithARunAsks(string engine)
    {
        var f = await Open(engine);
        var other = new ActiveConnection(new FakeSession(), null);
        ((IDebuggableDocument)f.Editor).ToggleBreakpoint(LineOf(f.Editor.Body, "i = i + 1;"));
        Assert.True(await f.Panel.ConfirmDisconnectAsync(f.Connection)); // no run yet: nothing to ask
        await f.Panel.StartOrContinueCommand.ExecuteAsync(null);
        var asked = _dialogs.ConfirmMessages.Count;

        Assert.True(await f.Panel.ConfirmDisconnectAsync(other));
        Assert.Equal(asked, _dialogs.ConfirmMessages.Count);

        _dialogs.ConfirmAnswer = false;
        Assert.False(await f.Panel.ConfirmDisconnectAsync(f.Connection));
        Assert.True(f.Panel.IsSessionActive);

        _dialogs.ConfirmAnswer = true;
        Assert.True(await f.Panel.ConfirmDisconnectAsync(f.Connection));
        Assert.False(f.Panel.IsSessionActive);
        Assert.True(f.Editor.CanEditBody);
    }

    // A trigger editor: F5 loads the table's columns itself, the launch dialog offers the events the trigger fires on,
    // OLD rows for an insert are hidden, and the run stops at a breakpoint in the trigger body with NEW as variables.
    [Theory]
    [MemberData(nameof(Engines))]
    public async Task ATrigger_StartsFromItsEditor_WithTheEventsAndNewValuesOfTheLaunchDialog(string engine)
    {
        var f = await Open(engine);
        foreach (var statement in new[]
        {
            "create table dbg_orders (id integer, qty integer, note varchar(30))",
            """
            create trigger orders_biu for dbg_orders active before insert or update position 0 as
            begin
                new.note = iif(inserting, 'ins', 'upd');
                new.qty = coalesce(new.qty, 0) * 2;
            end
            """,
        })
        {
            await f.Connection.Session.ExecuteAsync(statement, cancellationToken: Token);
        }

        var trigger = new TriggerEditorViewModel(f.Connection, "test.fdb", "ORDERS_BIU");
        await trigger.LoadAsync();
        f.Panel.Attach(trigger);
        f.Host.ActiveDocument = trigger;
        Assert.Equal("TRIGGER:ORDERS_BIU", trigger.RoutineKey);
        ((IDebuggableDocument)trigger).ToggleBreakpoint(LineOf(trigger.Body, "new.qty ="));
        DebugLaunchViewModel? seen = null;
        _dialogs.DebugLaunchHandler = launch =>
        {
            seen = launch;
            Assert.Equal(["INSERT", "UPDATE"], launch.Events);
            Assert.Equal(["NEW.ID", "NEW.QTY", "NEW.NOTE"], launch.Inputs.Select(i => i.Name)); // INSERT: no OLD rows
            var qty = launch.Inputs.Single(i => i.Name == "NEW.QTY");
            Assert.True(qty.IsNull);
            qty.IsNull = false;
            qty.Value = "21";
            return true;
        };

        await f.Panel.StartOrContinueCommand.ExecuteAsync(null);

        Assert.NotNull(seen);
        Assert.True(f.Panel.IsPaused, string.Join(" | ", f.Panel.Log));
        Assert.Equal(["ORDERS_BIU"], f.Panel.CallStack.Select(s => s.Routine));
        Assert.Equal("21", Row(f.Panel, "NEW.QTY"));
        Assert.Equal("ins", Row(f.Panel, "NEW.NOTE"));
        Assert.False(trigger.CanEditDefinition); // read-only while the run is paused in it

        await f.Panel.ContinueCommand.ExecuteAsync(null);
        Assert.Contains(f.Panel.Results, r => r.Contains("NEW.QTY", StringComparison.Ordinal) && r.Contains("42", StringComparison.Ordinal));
        Assert.True(trigger.CanEditDefinition);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task LoadARow_FillsOldAndNew_ForAnUpdate(string engine)
    {
        var f = await Open(engine);
        await f.Connection.Session.ExecuteAsync("create table parts (id integer, qty integer, note varchar(30))", cancellationToken: Token);
        await f.Connection.Session.ExecuteAsync("insert into parts values (5, 12, 'old note')", cancellationToken: Token);
        await f.Connection.Session.ExecuteAsync("insert into parts values (6, null, null)", cancellationToken: Token);
        await f.Connection.Session.ExecuteAsync(
            "create trigger parts_bu for parts active before update position 0 as begin new.note = 'x'; end", cancellationToken: Token);
        var trigger = new TriggerEditorViewModel(f.Connection, "test.fdb", "PARTS_BU");
        await trigger.LoadAsync();
        f.Panel.Attach(trigger);
        f.Host.ActiveDocument = trigger;
        _dialogs.DebugLaunchHandler = launch =>
        {
            Assert.True(launch.CanLoadRow);
            Assert.Equal(6, launch.Inputs.Count);
            launch.RowFilter = "id = 5";
            launch.LoadRowCommand.Execute(null);
            Task.Delay(500, Token).GetAwaiter().GetResult(); // the loader runs on the session, off this thread
            return false;
        };

        await f.Panel.StartOrContinueCommand.ExecuteAsync(null);

        var shown = Assert.Single(_dialogs.DebugLaunches);
        Assert.Equal("12", shown.Inputs.Single(i => i.Name == "OLD.QTY").Value);
        Assert.Equal("old note", shown.Inputs.Single(i => i.Name == "NEW.NOTE").Value);
        shown.RowFilter = "id = 404";
        await shown.LoadRowCommand.ExecuteAsync(null);
        Assert.Equal(FireStudio.App.Resources.Strings.Debug_LoadRowNone, shown.RowMessage);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task ADdlTrigger_CanBeDebugged_AndSchemaFindingsReportDbAndTableTriggers(string engine)
    {
        var f = await Open(engine);
        await f.Connection.Session.ExecuteAsync("create table audit_t (id integer generated by default as identity, n integer)", cancellationToken: Token);
        await f.Connection.Session.ExecuteAsync(
            "create trigger audit_bi for audit_t active before insert position 0 as begin end", cancellationToken: Token);
        await f.Connection.Session.ExecuteAsync(
            "create trigger ddl_chk active before create table position 0 as begin if (rdb$get_context('DDL_TRIGGER', 'EVENT_TYPE') = 'CREATE') then insert into audit_t (n) values (1); end",
            cancellationToken: Token);

        var ddl = new TriggerEditorViewModel(f.Connection, "test.fdb", "DDL_CHK");
        await ddl.LoadAsync();
        f.Panel.Attach(ddl);
        f.Host.ActiveDocument = ddl;

        DebugLaunchViewModel? seen = null;
        _dialogs.DebugLaunchHandler = launch =>
        {
            seen = launch;
            Assert.Equal(7, launch.Inputs.Count);
            Assert.Equal("CREATE", launch.Inputs.Single(i => i.Name == "DDL.EVENT_TYPE").Value);
            Assert.Contains(launch.Findings, x => x.Kind == FireStudio.App.Features.Debugger.Instrumentation.SideEffectKind.TableTrigger && x.Message.Contains("AUDIT_BI"));
            Assert.Contains(launch.Findings, x => x.Kind == SideEffectKind.IdentityInsert && x.Message.Contains("AUDIT_T"));
            return true;
        };

        await f.Panel.StartOrContinueCommand.ExecuteAsync(null);
        Assert.NotNull(seen);
        Assert.Equal(DebugState.Ended, f.Panel.Session!.State);
    }

    [Fact]
    public void DebugErrorExplainer_ExplainsKnownGdsCodes()
    {
        var timeout = new CoreException("timeout", CoreErrorKind.Database, [DebugErrorExplainer.ConfigStatementTimeout], -901, "HY008");
        var priv = new CoreException("no priv", CoreErrorKind.Database, [DebugErrorExplainer.NoPrivilege], -551, "28000");
        var lockErr = new CoreException("conflict", CoreErrorKind.Database, [DebugErrorExplainer.UpdateConflict], -913, "40001");
        var other = new CoreException("other", CoreErrorKind.Database, [335544569], -104, "42000");

        Assert.Contains("firebird.conf", DebugErrorExplainer.Explain(timeout), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("caller's privileges", DebugErrorExplainer.Explain(priv), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("NOWAIT", DebugErrorExplainer.Explain(lockErr), StringComparison.OrdinalIgnoreCase);
        Assert.Null(DebugErrorExplainer.Explain(other));
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 12, 0, 0, 0, TimeSpan.Zero);
        private readonly List<(TimerCallback Callback, object? State)> _timers = [];

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var entry = (callback, state);
            _timers.Add(entry);
            return new ManualTimer(() => _timers.Remove(entry));
        }

        public void Advance(TimeSpan delta)
        {
            _now += delta;
            foreach (var (callback, state) in _timers.ToList())
                callback(state);
        }

        private sealed class ManualTimer(Action onDispose) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() => onDispose();
            public ValueTask DisposeAsync()
            {
                onDispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task ElapsedTimer_UpdatesStatus_AndIdleAutoStopRollsBack(string engine)
    {
        var clock = new ManualTimeProvider();
        var session = await _database.Open(engine);
        await session.ExecuteAsync(Calc, cancellationToken: Token);
        var connection = new ActiveConnection(session, savedConnectionId: null, isProduction: false);
        var host = new Host(connection);
        var settings = new SettingsStore(_settingsPath, NullLogger<SettingsStore>.Instance);
        settings.Update(s => s with { DebugAutoStopIdleMinutes = 1 });
        var panel = new DebuggerViewModel(_service, _dialogs, new BreakpointStore(null), settings, clock) { Host = host };
        var editor = (ProcedureEditorViewModel)(await host.ShowAsync(connection, PsqlRoutineKind.Procedure, null, "CALC"))!;
        panel.Attach(editor);
        host.ActiveDocument = editor;
        _dialogs.DebugLaunchHandler = launch =>
        {
            launch.Inputs[0].Value = "3";
            return true;
        };

        await panel.StepIntoCommand.ExecuteAsync(null);
        Assert.True(panel.IsPaused);
        Assert.True(panel.HasGeneratedSql);

        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal("00:05", panel.ElapsedText);

        clock.Advance(TimeSpan.FromMinutes(1));
        for (var i = 0; i < 40 && panel.IsSessionActive; i++)
            await Task.Delay(25, Token);

        Assert.False(panel.IsSessionActive);
        Assert.Contains(panel.Log, l => l.Contains("auto-stopped", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task TraceBudget_PromptCanContinueInRingBufferMode(string engine)
    {
        var session = await _database.Open(engine);
        await session.ExecuteAsync(
            """
            create procedure big_loop returns (s integer) as
            declare variable i integer = 0;
            begin
                s = 0;
                while (i < 3500) do
                begin
                    s = s + 1;
                    i = i + 1;
                end
                suspend;
            end
            """, cancellationToken: Token);
        var connection = new ActiveConnection(session, savedConnectionId: null, isProduction: false);
        var host = new Host(connection);
        var settings = new SettingsStore(_settingsPath, NullLogger<SettingsStore>.Instance);
        settings.Update(s => s with { DebugMaxEvents = AppSettings.MinDebugMaxEvents });
        _dialogs.ChooseAnswers.Enqueue(FireStudio.App.Resources.Strings.Debug_BudgetContinueNoHistory); // Continue without history
        var panel = new DebuggerViewModel(_service, _dialogs, new BreakpointStore(null), settings) { Host = host };
        var editor = (ProcedureEditorViewModel)(await host.ShowAsync(connection, PsqlRoutineKind.Procedure, null, "BIG_LOOP"))!;
        panel.Attach(editor);
        host.ActiveDocument = editor;

        await panel.StartOrContinueCommand.ExecuteAsync(null);
        Assert.True(panel.IsRingBuffer);
        Assert.True(panel.TimelineMax > 1);
        Assert.False(panel.CanBrowseHistory);
        Assert.False(panel.StepBackCommand.CanExecute(null));
        Assert.False(panel.SetValueCommand.CanExecute(null));
        panel.TimelineStep = 1;
        Assert.Equal(panel.TimelineMax, panel.TimelineStep);
        Assert.False(panel.IsViewingPast);
        Assert.Equal(DebugState.Ended, panel.Session!.State);
        Assert.Contains(panel.Log, l => l.Contains("ring-buffer", StringComparison.OrdinalIgnoreCase));
    }
}
