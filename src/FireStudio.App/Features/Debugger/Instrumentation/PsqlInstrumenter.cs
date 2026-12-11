using System.Text;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.App.Features.SqlEditor;
using SqlStatement = FireStudio.App.Features.Debugger.Psql.SqlStatement;

namespace FireStudio.App.Features.Debugger.Instrumentation;

// A parameter of the routine being debugged: the data type as Firebird stores it ("VARCHAR(40) CHARACTER SET WIN1252",
// "D_AMOUNT", "TYPE OF COLUMN ORDERS.AMOUNT") and the default expression, empty when there is none. Writable marks an
// input the routine may assign and that counts as a result (NEW.col of a BEFORE trigger): it is recorded again at the end.
public sealed record DebugParameter(string Name, string DataType, bool NotNull, string? Default, bool Writable = false);

// The value for one input: Value is bound to the block's `?` (text, or null for NULL); UseDefault puts the parameter's
// default expression into the block instead.
public sealed record DebugInput(string? Value, bool UseDefault = false);

// MaxValueLength is how much of a string or binary value a trace row carries (and the size of its columns).
// ContainAutonomous runs IN AUTONOMOUS TRANSACTION bodies inside the debug transaction, so they roll back and can be
// stepped through. Firebird4OrNewer lets the handler rows carry the error message (RDB$ERROR, which Firebird 3 lacks)
// and lets cloned callees call cloned callees (Firebird 3 sub-routines cannot call each other).
public sealed record InstrumentOptions(int MaxValueLength = 4000, bool ContainAutonomous = true, bool Firebird4OrNewer = true);

// The routine cannot be instrumented; the message says why, in words for the user.
public sealed class InstrumentationException(string message) : Exception(message);

// Rewrites a routine into a selectable EXECUTE BLOCK that hands out one trace row before each statement and after
// each assignment, in the order the statements run (plan section 7). The user's tokens are copied verbatim; what the
// generator writes uses the prefix FS$ (FS1$, FS2$... when the routine already has names that start so).
// Procedures it calls become sub-procedures of the block ("clones", with their own frame template) that give the
// same rows one level deeper, and the call statement relays their rows.
public static class PsqlInstrumenter
{
    // The types of everything the block records in a routine: inputs, outputs and every variable declared in it
    // (nested blocks included).
    public static IReadOnlyList<string> RequiredTypes(DebugTarget target, PsqlRoutine routine)
    {
        var types = new List<string>();
        types.AddRange(target.Inputs.Select(p => TypeResolver.Clean(p.DataType)));
        types.AddRange(target.Outputs.Select(p => TypeResolver.Clean(p.DataType)));
        CollectDeclared(routine.Declarations, routine.Source, types);
        foreach (var block in AllStatements(routine).OfType<BlockStatement>())
            CollectDeclared(block.Declarations, routine.Source, types);
        return [.. types.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    // Every statement of the routine's body and handlers, each before the statements inside it.
    public static IEnumerable<PsqlStatement> AllStatements(PsqlRoutine routine) =>
        routine.Body is { } body ? AllStatements(body) : [];

    // The procedure a statement calls in a shape the relay can follow: EXECUTE PROCEDURE p(...), or
    // FOR SELECT <columns> FROM p(...) INTO ... DO; null for any other statement.
    public static string? CalledProcedure(PsqlStatement statement, PsqlSource source) => CallOf(statement, source)?.Procedure;

    public static InstrumentedBlock Generate(InstrumentationPlan plan, IReadOnlyList<DebugInput> inputs, InstrumentOptions options)
    {
        if (plan.Entry.Kind is not (PsqlRoutineKind.Procedure or PsqlRoutineKind.Trigger))
            throw new InstrumentationException("Only stored procedures and triggers can be debugged so far.");
        if (plan.Routine.Body is null)
            throw new InstrumentationException("An external routine has no PSQL body to debug.");
        if (inputs.Count != plan.Entry.Inputs.Count)
            throw new InstrumentationException($"The routine has {plan.Entry.Inputs.Count} inputs, {inputs.Count} values were given.");

        return new Generator(plan, inputs, options).Run();
    }

    // The statements that give a VAR row for the variable: the columns its type uses, then SUSPEND. Columns another
    // kind uses keep their old values, so the reader looks only at the columns of the variable's type.
    public static string CaptureVar(string prefix, VariableInfo variable, int maxValueLength)
    {
        var n = Quote(variable.Name);
        var m = maxValueLength;
        var head = $"{prefix}K = 3; {prefix}V = {variable.Index};";
        return variable.Type.Kind switch
        {
            CaptureKind.Scalar => $"{head} {prefix}T = cast({n} as varchar(64)); suspend;",
            CaptureKind.Double => $"{head} {prefix}N = {n}; suspend;",
            CaptureKind.String or CaptureKind.BlobText =>
                $"{head} {prefix}T = substring({n} from 1 for {m}); {prefix}L = char_length({n}); suspend;",
            CaptureKind.Bytes or CaptureKind.BlobBytes =>
                $"{head} {prefix}B = cast(substring({n} from 1 for {m}) as varchar({m}) character set octets); {prefix}L = octet_length({n}); suspend;",
            _ => string.Empty,
        };
    }

    // A name as the generated SQL writes it: always quoted, so reserved words work. The AST keeps names as the engine
    // stores them, so quoting an unquoted (upper-case) name means the same.
    internal static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    private static IEnumerable<PsqlStatement> AllStatements(PsqlStatement statement)
    {
        yield return statement;
        IEnumerable<PsqlStatement> inner = statement switch
        {
            BlockStatement b => b.Statements.Concat(b.Handlers.Select(h => h.Body)),
            IfStatement s => s.Else is null ? [s.Then] : [s.Then, s.Else],
            WhileStatement s => [s.Body],
            ForStatement s => [s.Body],
            AutonomousStatement s => [s.Body],
            _ => [],
        };
        foreach (var child in inner)
        {
            foreach (var found in AllStatements(child))
                yield return found;
        }
    }

    private static void CollectDeclared(IEnumerable<PsqlDeclaration> declarations, PsqlSource source, List<string> types)
    {
        foreach (var declaration in declarations.OfType<VariableDeclaration>())
            types.Add(TypeResolver.Clean(source.TextOf(declaration.Type)));
    }

    // The shape of a call statement: what is called, with which argument texts, and where the results go.
    private sealed record Call(string Procedure, IReadOnlyList<TextSpan> Arguments, IReadOnlyList<Target> Targets, ProcedureSelect? Select);

    private static Call? CallOf(PsqlStatement statement, PsqlSource source) => statement switch
    {
        ExecuteProcedureStatement { Package: null } s => new Call(s.Name, s.Arguments, s.Returning, null),
        ForStatement { IsExecuteStatement: false, CursorName: null } s when PsqlExpressions.SelectFromProcedure(source, s.Sql) is { } select =>
            new Call(select.Procedure, select.Arguments, s.Into, select),
        _ => null,
    };

    // A call the relay can follow, resolved: the callee, and for a FOR SELECT which callee output feeds each target.
    private sealed record Relay(CalleeInfo Callee, IReadOnlyList<int> OutputOf);

    private sealed class Frame(int id, string name, DebugTarget target, PsqlRoutine routine)
    {
        public int Id { get; } = id;
        public string Name { get; } = name;
        public DebugTarget Target { get; } = target;
        public PsqlRoutine Routine { get; } = routine;
        public List<VariableInfo> Variables { get; } = [];
    }

    // A piece of the generated text with the user text inside it, so the pieces can be put together later.
    private sealed class Chunk
    {
        public StringBuilder Text { get; } = new();
        public List<GeneratedSegment> Segments { get; } = [];

        public void Append(string text) => Text.Append(text);

        public void Line(string text) => Text.Append(text).Append('\n');

        public void User(PsqlSource source, TextSpan span)
        {
            var start = Text.Length;
            Text.Append(source.TextOf(span));
            Segments.Add(new GeneratedSegment(start, Text.Length, source, span.Start));
        }

        public void Add(Chunk other)
        {
            var shift = Text.Length;
            Text.Append(other.Text);
            foreach (var s in other.Segments)
                Segments.Add(s with { GeneratedStart = s.GeneratedStart + shift, GeneratedEnd = s.GeneratedEnd + shift });
        }
    }

    private sealed class Generator
    {
        private readonly InstrumentationPlan _plan;
        private readonly IReadOnlyList<DebugInput> _inputs;
        private readonly InstrumentOptions _options;
        private readonly string _p;
        private readonly List<Frame> _frames = [];
        private readonly Dictionary<string, Frame> _cloneOf = new(StringComparer.Ordinal);
        private readonly Dictionary<object, string> _uncalled = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<object, Relay> _relays = new(ReferenceEqualityComparer.Instance);
        private readonly List<Frame> _emitOrder = [];
        private readonly HashSet<Frame> _active = [];
        private StatementTable _table = null!;

        // State of the frame being written.
        private Frame _frame = null!;
        private Chunk _c = null!;
        private Chunk _variables = null!;
        private int _temps;
        private List<Dictionary<string, VariableInfo>> _scopes = null!;

        public Generator(InstrumentationPlan plan, IReadOnlyList<DebugInput> inputs, InstrumentOptions options)
        {
            _plan = plan;
            _inputs = inputs;
            _options = options;
            _p = ChoosePrefix();
        }

        private bool UsesDefault(int input) => _inputs[input].UseDefault && !string.IsNullOrWhiteSpace(_plan.Entry.Inputs[input].Default);

        private PsqlSource Source => _frame.Routine.Source;

        private string Depth => _frame.Id == 0 ? "0" : $"{_p}DIN";

        private string DepthPlusOne => _frame.Id == 0 ? "1" : $":{_p}DIN + 1";

        private string CloneName(Frame frame) => $"{_p}P{frame.Id}";

        private string Body => $"{_p}BODY";

        public InstrumentedBlock Run()
        {
            _frames.Add(new Frame(0, _plan.Entry.Name, _plan.Entry, _plan.Routine));
            Discover(_frames[0]);
            _table = StatementTable.Build(_frames.Select(f => (f.Id == 0 ? string.Empty : f.Name, f.Routine)));

            var written = _frames.ToDictionary(f => f, WriteFrame);

            var parameters = new List<object?>();
            var header = new List<string>();
            for (var i = 0; i < _plan.Entry.Inputs.Count; i++)
            {
                // A default cannot be written in the block's header (only `?` can), so it becomes a local variable.
                if (UsesDefault(i))
                    continue;
                var input = _plan.Entry.Inputs[i];
                header.Add($"{Quote(input.Name)} {input.DataType}{(input.NotNull ? " not null" : "")} = ?");
                parameters.Add(_inputs[i].Value);
            }

            var all = new Chunk();
            var m = _options.MaxValueLength;
            all.Line($"execute block{(header.Count > 0 ? " (" + string.Join(", ", header) + ")" : "")}");
            all.Line($"returns ({_p}K smallint, {_p}D integer, {_p}S integer, {_p}V smallint, {_p}T varchar({m}) character set utf8, "
                + $"{_p}B varchar({m}) character set octets, {_p}N double precision, {_p}L bigint)");
            all.Line("as");

            // Firebird wants every DECLARE VARIABLE before the first DECLARE PROCEDURE, and a procedure defined before
            // the ones that call it (a forward declaration after a variable is refused).
            var entryFrame = written[_frames[0]];
            all.Add(entryFrame.Variables);
            all.Add(entryFrame.Subs);
            foreach (var clone in _emitOrder)
            {
                var w = written[clone];
                all.Line(w.Header);
                all.Line("as");
                all.Add(w.Variables);
                all.Add(w.Body);
            }

            all.Add(entryFrame.Body);

            var entry = _frames[0];
            var frames = _frames.Select(f => new FrameTemplate(f.Id, f.Name, f.Target, f.Routine, f.Variables)).ToList();
            var selectable = _table.Entries.Any(e => e.Kind == StatementKind.Suspend && e.Source == entry.Routine.Source);
            return new InstrumentedBlock(all.Text.ToString(), parameters, _table, frames, _p, all.Segments, selectable);
        }

        // ---- which callees become frames ----

        // Walks the statements of a frame and gives every callee the relay can follow a frame of its own. The frames are
        // listed callee first, because Firebird takes a sub-procedure only after the ones it calls.
        private void Discover(Frame frame)
        {
            _active.Add(frame);
            foreach (var statement in AllStatements(frame.Routine))
            {
                if (CallOf(statement, frame.Routine.Source) is not { } call || Check(call, frame, statement) is not { } relay)
                    continue;
                _relays[statement] = relay;
                if (!_cloneOf.ContainsKey(call.Procedure))
                {
                    var clone = new Frame(_frames.Count, relay.Callee.Target.Name, relay.Callee.Target, relay.Callee.Routine!);
                    _frames.Add(clone);
                    _cloneOf[call.Procedure] = clone;
                    Discover(clone);
                }
            }

            _active.Remove(frame);
            if (frame.Id > 0)
                _emitOrder.Add(frame);
        }

        // The relay for a call, or null with the reason in _uncalled[statement]: the call then runs for real, as written.
        private Relay? Check(Call call, Frame frame, PsqlStatement statement)
        {
            var reason = Reason(call, frame, out var relay);
            if (!string.IsNullOrEmpty(reason))
                _uncalled[statement] = reason;
            return relay;
        }

        private string? Reason(Call call, Frame frame, out Relay? relay)
        {
            relay = null;

            // A name that is no procedure (a table after FROM) is not a call: no relay and nothing to say.
            if (!_plan.Callees.TryGetValue(call.Procedure, out var info) || info.NotInstrumented == CalleeInfo.NotAProcedure)
                return string.Empty;
            if (frame.Id > 0 && !_options.Firebird4OrNewer)
                return "nested calls are not instrumented on Firebird 3";
            if (_cloneOf.TryGetValue(call.Procedure, out var known) && known != frame && _active.Contains(known))
                return "the procedures call each other in a circle";
            if (info.NotInstrumented is not null || info.Routine is null)
                return info.NotInstrumented ?? "no source";
            if (call.Arguments.Count > info.Target.Inputs.Count)
                return "more arguments than the procedure has inputs";
            if (call.Targets.Any(t => t.Qualifier is not null))
                return "the results go to NEW or OLD";

            var outputs = info.Target.Outputs;
            if (call.Select is null)
            {
                if (info.Selectable)
                    return "a selectable procedure run with EXECUTE PROCEDURE returns its first row only";
                if (call.Targets.Count != outputs.Count)
                    return "the number of RETURNING_VALUES differs from the outputs";
                relay = new Relay(info, [.. Enumerable.Range(0, outputs.Count)]);
                return null;
            }

            if (!info.Selectable)
                return "the procedure is not selectable";
            var map = new List<int>();
            foreach (var (_, column) in call.Select.Items)
            {
                if (column == "*")
                    map.AddRange(Enumerable.Range(0, outputs.Count));
                else
                {
                    var index = outputs.ToList().FindIndex(o => o.Name == column);
                    if (index < 0)
                        return $"the procedure has no output {column}";
                    map.Add(index);
                }
            }

            if (map.Count != call.Targets.Count)
                return "the number of columns differs from the INTO list";
            relay = new Relay(info, map);
            return null;
        }

        // ---- frames ----

        private sealed record WrittenFrame(string Header, Chunk Variables, Chunk Subs, Chunk Body);

        private WrittenFrame WriteFrame(Frame frame)
        {
            _frame = frame;
            _scopes = [[]];
            var variables = new Chunk();
            var subs = new Chunk();
            _variables = variables;
            _temps = 0;
            var isClone = frame.Id > 0;

            // Parameters first, so the variable indexes run inputs, outputs, locals.
            foreach (var input in frame.Target.Inputs)
                Add(input.Name, input.DataType, input.Writable ? VariableRole.Output : VariableRole.Input);
            foreach (var output in frame.Target.Outputs)
                Add(output.Name, output.DataType, VariableRole.Output);

            var header = isClone ? CloneHeader(frame) : string.Empty;
            if (!isClone)
            {
                for (var i = 0; i < frame.Target.Inputs.Count; i++)
                {
                    if (UsesDefault(i))
                    {
                        var input = frame.Target.Inputs[i];
                        variables.Line($"declare variable {Quote(input.Name)} {input.DataType}{(input.NotNull ? " not null" : "")} = {input.Default};");
                    }
                }

                // The block returns the trace, so the routine's own outputs are plain variables.
                foreach (var output in frame.Target.Outputs)
                    variables.Line($"declare variable {Quote(output.Name)} {output.DataType};");
            }

            var defaulted = new List<VariableInfo>();
            foreach (var declaration in frame.Routine.Declarations)
            {
                _c = declaration is SubRoutineDeclaration ? subs : variables;
                Declare(declaration, defaulted);
            }

            var body = new Chunk();
            _c = body;
            body.Line("begin");
            body.Line($"{_p}D = {Depth};");
            body.Line($"{_p}K = 1; {_p}S = {frame.Id}; suspend;");
            var writable = frame.Target.Inputs.Where(i => i.Writable).Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var variable in frame.Variables.Where(v => v.Role == VariableRole.Input || writable.Contains(v.Name)).Concat(defaulted))
                EmitVar(variable);

            if (isClone)
                body.Line($"{Body}: while (true) do\nbegin");
            EmitBlock(frame.Routine.Body!);
            if (isClone)
                body.Line($"leave {Body};\nend");
            EmitOutputs();
            body.Line($"{_p}K = 4; {_p}S = {_table.EndIdOf(frame.Routine)}; suspend;");
            if (isClone)
                body.Line($"{_p}K = 9; suspend;");
            body.Line("end");
            return new WrittenFrame(header, variables, subs, body);
        }

        private string CloneHeader(Frame frame)
        {
            var inputs = new List<string> { $"{_p}DIN integer" };
            inputs.AddRange(frame.Target.Inputs.Select(i =>
                $"{Quote(i.Name)} {i.DataType}{(i.NotNull ? " not null" : "")}{(string.IsNullOrWhiteSpace(i.Default) ? "" : " = " + i.Default)}"));
            var m = _options.MaxValueLength;
            var returns = new List<string>
            {
                $"{_p}K smallint", $"{_p}D integer", $"{_p}S integer", $"{_p}V smallint", $"{_p}T varchar({m}) character set utf8",
                $"{_p}B varchar({m}) character set octets", $"{_p}N double precision", $"{_p}L bigint",
            };
            returns.AddRange(frame.Target.Outputs.Select(o => $"{Quote(o.Name)} {o.DataType}"));
            return $"declare procedure {CloneName(frame)} ({string.Join(", ", inputs)}) returns ({string.Join(", ", returns)})";
        }

        private string ChoosePrefix()
        {
            var words = new List<string>();
            var sources = new List<(DebugTarget Target, PsqlSource Source)> { (_plan.Entry, _plan.Routine.Source) };
            sources.AddRange(_plan.Callees.Values.Where(c => c.Routine is not null).Select(c => (c.Target, c.Routine!.Source)));
            foreach (var (target, source) in sources)
            {
                words.AddRange(target.Inputs.Select(p => p.Name));
                words.AddRange(target.Outputs.Select(p => p.Name));
                words.Add(target.Name);
                foreach (var token in source.Tokens)
                {
                    if (token.Kind is SqlTokenKind.Identifier or SqlTokenKind.Keyword or SqlTokenKind.Type or SqlTokenKind.BuiltIn or SqlTokenKind.Function
                        or SqlTokenKind.QuotedIdentifier or SqlTokenKind.Parameter)
                        words.Add(source.Text.Substring(token.Start, token.Length).TrimStart(':', '"'));
                }
            }

            for (var i = 0; ; i++)
            {
                var candidate = i == 0 ? "FS$" : $"FS{i}$";
                if (!words.Any(w => w.StartsWith(candidate, StringComparison.OrdinalIgnoreCase)))
                    return candidate;
            }
        }

        // ---- variables ----

        private VariableInfo Add(string name, string typeText, VariableRole role)
        {
            var key = TypeResolver.Clean(typeText);
            if (!_plan.Types.TryGetValue(key, out var type))
                throw new InstrumentationException($"The type '{key}' of {name} was not resolved.");
            var info = new VariableInfo(_frame.Variables.Count, name, type, role);
            _frame.Variables.Add(info);
            _scopes[^1][name] = info;
            return info;
        }

        private VariableInfo? Lookup(string name)
        {
            for (var i = _scopes.Count - 1; i >= 0; i--)
            {
                if (_scopes[i].TryGetValue(name, out var found))
                    return found;
            }
            return null;
        }

        private void Declare(PsqlDeclaration declaration, List<VariableInfo> defaulted)
        {
            switch (declaration)
            {
                case VariableDeclaration v:
                    var info = Add(v.Name, Source.TextOf(v.Type), VariableRole.Local);
                    User(v.Span);
                    _c.Append(";\n");
                    if (v.Default is not null)
                        defaulted.Add(info);
                    break;
                case CursorDeclaration c:
                    User(c.Span);
                    _c.Append(";\n");
                    break;
                default:
                    User(declaration.Span);
                    _c.Append("\n");
                    break;
            }
        }

        private void EmitVar(VariableInfo variable) => _c.Line(CaptureVar(_p, variable, _options.MaxValueLength));

        // The outputs go out again before a result row, an EXIT and the end, so a row is complete whatever the routine
        // assigned in ways the generator does not follow.
        private void EmitOutputs()
        {
            foreach (var output in _frame.Variables.Where(v => v.Role == VariableRole.Output))
                EmitVar(output);
        }

        private void EmitVars(IEnumerable<Target> targets)
        {
            foreach (var target in targets)
            {
                if (Lookup(target.Qualifier is null ? target.Name : $"{target.Qualifier}.{target.Name}") is { } variable)
                    EmitVar(variable);
            }
        }

        private void Step(object node)
        {
            _c.Line($"{_p}K = 2; {_p}S = {_table.IdOf(node)}; suspend;");
            if (_uncalled.TryGetValue(node, out var reason))
                _c.Line($"{_p}K = 7; {_p}S = {_table.IdOf(node)}; {_p}T = '{reason.Replace("'", "''")}'; suspend;");
        }

        private static string Label(string label) => Quote(label) + ":";

        // ---- statements ----

        private void EmitBlock(BlockStatement block)
        {
            _scopes.Add([]);
            _c.Line("begin");
            var defaulted = new List<VariableInfo>();
            foreach (var declaration in block.Declarations)
                Declare(declaration, defaulted);
            foreach (var variable in defaulted)
                EmitVar(variable);
            foreach (var statement in block.Statements)
                EmitStatement(statement);
            foreach (var handler in block.Handlers)
                EmitHandler(handler);
            _c.Line("end");
            _scopes.RemoveAt(_scopes.Count - 1);
        }

        private void EmitHandler(WhenHandler handler)
        {
            _c.Append("when ");
            User(handler.Conditions);
            _c.Append(" do\nbegin\n");
            var message = _options.Firebird4OrNewer ? " || '|' || coalesce(rdb$error(message), '')" : string.Empty;
            _c.Line($"{_p}K = 6; {_p}D = {Depth}; {_p}S = {_table.IdOf(handler)}; {_p}L = gdscode; "
                + $"{_p}T = cast(sqlstate as varchar(5)){message}; suspend;");
            EmitStatement(handler.Body);
            _c.Line("end");
        }

        private void EmitStatement(PsqlStatement statement)
        {
            if (_relays.TryGetValue(statement, out var relay))
            {
                EmitRelay(statement, CallOf(statement, Source)!, relay);
                return;
            }

            switch (statement)
            {
                case BlockStatement block:
                    EmitBlock(block);
                    return;
                case IfStatement s:
                    Step(s);
                    _c.Append("if (");
                    User(s.Condition);
                    _c.Append(") then\nbegin\n");
                    EmitStatement(s.Then);
                    _c.Line("end");
                    if (s.Else is { } otherwise)
                    {
                        _c.Line("else\nbegin");
                        EmitStatement(otherwise);
                        _c.Line("end");
                    }
                    return;
                case WhileStatement s:
                    if (s.Label is { } whileLabel)
                        _c.Line(Label(whileLabel));
                    _c.Line("while (true) do\nbegin");
                    Step(s);
                    _c.Append("if (");
                    User(s.Condition);
                    _c.Append(") then\nbegin\n");
                    EmitStatement(s.Body);
                    _c.Line("end\nelse leave;\nend");
                    return;
                case ForStatement s:
                    EmitFor(s);
                    return;
                case AutonomousStatement s:
                    Step(s);
                    if (_options.ContainAutonomous)
                    {
                        _c.Line("begin");
                        EmitStatement(s.Body);
                        _c.Line("end");
                    }
                    else
                        UserStatement(s);
                    return;
                case AssignStatement s:
                    Step(s);
                    UserStatement(s);
                    EmitVars([s.Target]);
                    return;
                case SimpleStatement { SimpleKind: StatementKind.Suspend } s:
                    Step(s);
                    EmitOutputs();
                    _c.Line($"{_p}K = 5; {_p}S = {_table.IdOf(s)}; suspend;");
                    return;
                case SimpleStatement { SimpleKind: StatementKind.Exit } s:
                    Step(s);
                    EmitOutputs();
                    _c.Line($"{_p}K = 10; {_p}S = {_table.IdOf(s)}; suspend;");
                    _c.Line(_frame.Id == 0 ? "exit;" : $"leave {Body};");
                    return;
                case SqlStatement s:
                    Step(s);
                    UserStatement(s);
                    EmitVars(s.Into);
                    return;
                case ExecuteProcedureStatement s:
                    Step(s);
                    UserStatement(s);
                    EmitVars(s.Returning);
                    return;
                case ExecuteStatementStatement s:
                    Step(s);
                    UserStatement(s);
                    EmitVars(s.Into);
                    return;
                case CursorStatement s:
                    Step(s);
                    UserStatement(s);
                    EmitVars(s.Into);
                    return;
                default:
                    Step(statement);
                    UserStatement(statement);
                    return;
            }
        }

        // ---- triggers: NEW, OLD and the event ----

        private bool IsTrigger => _frame.Id == 0 && _plan.Entry.Kind == PsqlRoutineKind.Trigger;

        // User text into the block. In a trigger NEW.col and OLD.col become the block's variables "NEW.COL" and "OLD.COL"
        // (a colon in front, except where the text starts with it: an assignment target takes none), and INSERTING,
        // UPDATING and DELETING become the literals of the event being emulated.
        private void User(TextSpan span)
        {
            if (!IsTrigger)
            {
                _c.User(Source, span);
                return;
            }

            var tokens = Source.CodeTokens.Where(t => t.Start >= span.Start && t.End <= span.End).ToList();
            var at = span.Start;
            for (var i = 0; i < tokens.Count; i++)
            {
                if (i > 0 && IsDot(tokens[i - 1]))
                    continue;
                var word = WordOf(tokens[i]);
                var start = tokens[i].Start;
                var end = tokens[i].End;
                string replacement;
                if (word is "NEW" or "OLD" && i + 2 < tokens.Count && IsDot(tokens[i + 1]) && ColumnOf(tokens[i + 2]) is { } column)
                {
                    var name = $"{word}.{column}";
                    if (Lookup(name) is null)
                        throw new InstrumentationException($"Line {Source.Lines.LineOf(start)}: {name} is not a column of the table.");
                    replacement = (start == span.Start ? "" : ":") + Quote(name);
                    end = tokens[i + 2].End;
                    i += 2;
                }
                else if (word is "INSERTING" or "UPDATING" or "DELETING")
                {
                    var emulated = _plan.Entry.TriggerEvent;
                    replacement = (word == "INSERTING" && emulated == "INSERT" || word == "UPDATING" && emulated == "UPDATE" || word == "DELETING" && emulated == "DELETE")
                        ? "true" : "false";
                }
                else
                    continue;

                if (start > at)
                    _c.User(Source, new TextSpan(at, start));
                _c.Append(replacement);
                at = end;
            }

            if (span.End > at)
                _c.User(Source, new TextSpan(at, span.End));
        }

        // NEW or OLD (also as the parameter token ":new"), INSERTING... in upper case; null for any other token.
        private string? WordOf(SqlToken token)
        {
            if (token.Kind is not (SqlTokenKind.Identifier or SqlTokenKind.Keyword or SqlTokenKind.BuiltIn or SqlTokenKind.Parameter))
                return null;
            return Source.Text.Substring(token.Start, token.Length).TrimStart(':').ToUpperInvariant();
        }

        private bool IsDot(SqlToken token) => token.Kind == SqlTokenKind.Operator && Source.Text[token.Start] == '.';

        // The stored name of a column written as a name or a quoted name.
        private string? ColumnOf(SqlToken token)
        {
            var text = Source.Text.Substring(token.Start, token.Length);
            return token.Kind switch
            {
                SqlTokenKind.QuotedIdentifier => text.Trim('"').Replace("\"\"", "\""),
                SqlTokenKind.Identifier or SqlTokenKind.Keyword or SqlTokenKind.Type or SqlTokenKind.BuiltIn or SqlTokenKind.Function => text.ToUpperInvariant(),
                _ => null,
            };
        }

        // A user statement followed by its semicolon.
        private void UserStatement(PsqlStatement statement)
        {
            User(statement.Span);
            _c.Append(";\n");
        }

        private void EmitFor(ForStatement s)
        {
            Step(s);
            if (s.Label is { } label)
                _c.Line(Label(label));
            _c.Append("for ");
            User(s.Sql);
            if (s.Into.Count > 0)
            {
                _c.Append(" into ");
                for (var i = 0; i < s.Into.Count; i++)
                {
                    if (i > 0)
                        _c.Append(", ");
                    User(s.Into[i].Span);
                }
            }

            if (s.CursorName is { } cursor)
                _c.Append(" as cursor " + Quote(cursor));
            _c.Append(" do\nbegin\n");
            EmitVars(s.Into);
            EmitStatement(s.Body);
            _c.Line("end");
        }

        // A call whose callee is a frame: the call runs the clone, and the rows the clone gives pass through to the client.
        private void EmitRelay(PsqlStatement statement, Call call, Relay relay)
        {
            var callee = _cloneOf[call.Procedure];
            var outputs = relay.Callee.Target.Outputs;
            var trace = $"{_p}K, {_p}D, {_p}S, {_p}V, {_p}T, {_p}B, {_p}N, {_p}L";
            var temps = outputs.Select(_ => $"{_p}R{_temps++}").ToList();

            Step(statement);
            _c.Line("begin");
            for (var i = 0; i < outputs.Count; i++)
                _variables.Line($"declare variable {temps[i]} {outputs[i].DataType};");

            if (call.Select is not null && ((ForStatement)statement).Label is { } label)
                _c.Line(Label(label));
            _c.Append($"for select {trace}{string.Concat(outputs.Select(o => ", " + Quote(o.Name)))} from {CloneName(callee)}({DepthPlusOne}");
            foreach (var argument in call.Arguments)
            {
                _c.Append(", ");
                User(argument);
            }

            _c.Line($") into :{trace.Replace(", ", ", :")}{string.Concat(temps.Select(t => ", :" + t))} do");

            if (call.Select is null)
            {
                _c.Line($"if ({_p}K = 9) then\nbegin");
                for (var i = 0; i < call.Targets.Count; i++)
                    _c.Line($"{Quote(call.Targets[i].Name)} = {temps[i]};");
                _c.Line("end\nelse suspend;");
                _c.Line($"{_p}D = {Depth};");
                _c.Line("end");
                EmitVars(call.Targets);
                return;
            }

            var loop = (ForStatement)statement;
            _c.Line($"begin\nif ({_p}K = 5) then\nbegin");
            _c.Line($"{_p}D = {Depth};");
            for (var i = 0; i < call.Targets.Count; i++)
                _c.Line($"{Quote(call.Targets[i].Name)} = {temps[relay.OutputOf[i]]};");
            EmitVars(call.Targets);
            EmitStatement(loop.Body);
            _c.Line($"end\nelse if ({_p}K <> 9) then suspend;\nend");
            _c.Line($"{_p}D = {Depth};");
            _c.Line("end");
        }
    }
}
