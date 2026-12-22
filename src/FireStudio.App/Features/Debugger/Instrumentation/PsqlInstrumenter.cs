using System.Text;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Features.TableData;
using SqlStatement = FireStudio.App.Features.Debugger.Psql.SqlStatement;

namespace FireStudio.App.Features.Debugger.Instrumentation;

// A parameter of the routine being debugged: the data type as Firebird stores it ("VARCHAR(40) CHARACTER SET WIN1252",
// "D_AMOUNT", "TYPE OF COLUMN ORDERS.AMOUNT") and the default expression, empty when there is none. Writable marks an
// input the routine may assign and that counts as a result (NEW.col of a BEFORE trigger): it is recorded again at the end.
public sealed record DebugParameter(string Name, string DataType, bool NotNull, string? Default, bool Writable = false);

// The value for one input: Value is bound to the block's `?` (text, or null for NULL); UseDefault puts the parameter's
// default expression into the block instead.
public sealed record DebugInput(string? Value, bool UseDefault = false);

// A variable value override applied at a specific hit of a statement (plan section 7.9, "Set value...").
public sealed record ValueOverride(int StatementId, int HitNumber, string VariableName, string SqlLiteral);

// MaxValueLength is how much of a string or binary value a trace row carries (and the size of its columns).
// ContainAutonomous runs IN AUTONOMOUS TRANSACTION bodies inside the debug transaction, so they roll back and can be
// stepped through. Firebird4OrNewer lets the handler rows carry the error message (RDB$ERROR, which Firebird 3 lacks)
// and lets cloned callees call cloned callees (Firebird 3 sub-routines cannot call each other). Firebird5OrNewer enables
// HEX_ENCODE for binary values in recorded (T2) frames. T2BufferCap limits how many USER_TRANSACTION context variables
// recorded frames may use before emitting a truncation marker.
public sealed record InstrumentOptions(
    int MaxValueLength = 4000,
    bool ContainAutonomous = true,
    bool Firebird4OrNewer = true,
    IReadOnlyList<ValueOverride>? Overrides = null,
    bool Firebird5OrNewer = true,
    int T2BufferCap = 900);

// The routine cannot be instrumented; the message says why, in words for the user.
public sealed class InstrumentationException(string message) : Exception(message);

// Rewrites a routine into a selectable EXECUTE BLOCK that hands out one trace row before each statement and after
// each assignment, in the order the statements run (plan section 7). The user's tokens are copied verbatim; what the
// generator writes uses the prefix FS$ (FS1$, FS2$... when the routine already has names that start so).
// Procedures and single-call functions become sub-procedures ("T1 clones") that relay trace rows live.
// Functions called inside expressions become sub-functions ("T2 recorded frames") that write compact events to
// USER_TRANSACTION context variables, drained after the enclosing statement without touching ROW_COUNT.
public static class PsqlInstrumenter
{
    public readonly record struct ProcedureRef(string? Package, string Name);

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

    // The procedure a statement calls in a shape the relay can follow: EXECUTE PROCEDURE [pkg.]p(...), or
    // FOR SELECT <columns> FROM [pkg.]p(...) INTO ... DO; null for any other statement.
    public static string? CalledProcedure(PsqlStatement statement, PsqlSource source) =>
        CalledProcedureRef(statement, source)?.Name;

    public static ProcedureRef? CalledProcedureRef(PsqlStatement statement, PsqlSource source) => statement switch
    {
        ExecuteProcedureStatement s => new ProcedureRef(s.Package, s.Name),
        ForStatement { IsExecuteStatement: false, CursorName: null } s when PsqlExpressions.SelectFromProcedure(source, s.Sql) is { } select =>
            new ProcedureRef(select.Package, select.Procedure),
        _ => null,
    };

    public static InstrumentedBlock Generate(InstrumentationPlan plan, IReadOnlyList<DebugInput> inputs, InstrumentOptions options)
    {
        if (plan.Entry.Kind is not (PsqlRoutineKind.Procedure or PsqlRoutineKind.Trigger or PsqlRoutineKind.Function))
            throw new InstrumentationException("Only stored procedures, functions, and triggers can be debugged.");
        if (plan.Routine.Body is null)
            throw new InstrumentationException("An external routine has no PSQL body to debug.");
        if (inputs.Count != plan.Entry.Inputs.Count)
            throw new InstrumentationException($"The routine has {plan.Entry.Inputs.Count} inputs, {inputs.Count} values were given.");

        return new Generator(plan, inputs, options).Run();
    }

    // The statements that give a VAR row for the variable: the columns its type uses, then SUSPEND. Columns another
    // kind uses keep their old values, so the reader looks only at the columns of the variable's type.
    public static string CaptureVar(string prefix, VariableInfo variable, int maxValueLength, string? sqlName = null)
    {
        var n = sqlName ?? Quote(variable.Name);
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
    internal static string Quote(string name) => TableQuery.Quote(name);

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

    // The shape of a T1 call statement: what is called, with which argument texts, and where the results go.
    private sealed record Call(
        PsqlRoutineKind Kind,
        string? Package,
        string Name,
        IReadOnlyList<TextSpan> Arguments,
        IReadOnlyList<Target> Targets,
        ProcedureSelect? Select,
        bool IsReturn = false);

    // A T1 call the relay can follow, resolved: the callee, and for a FOR SELECT which callee output feeds each target.
    private sealed record Relay(CalleeInfo Callee, IReadOnlyList<int> OutputOf);

    private sealed record SpanRewrite(int Start, int End, string Replacement);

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
        private const int T2MaxValueCap = 1500;
        private const int T2BufferLimit = 8000;
        private const int T2FlushThreshold = 7800;

        private readonly InstrumentationPlan _plan;
        private readonly IReadOnlyList<DebugInput> _inputs;
        private readonly InstrumentOptions _options;
        private readonly string _p;
        private readonly List<Frame> _frames = [];
        private readonly Dictionary<string, Frame> _frameByKey = new(StringComparer.Ordinal);
        private readonly HashSet<Frame> _t1Clones = [];
        private readonly HashSet<Frame> _t2Clones = [];
        private readonly Dictionary<object, string> _uncalled = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<object, Relay> _relays = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<object, Call> _relayCalls = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<object, List<SpanRewrite>> _rewritesByStatement = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<object, List<SpanRewrite>> _t2RewritesByStatement = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<object, List<string>> _t2UncalledByStatement = new(ReferenceEqualityComparer.Instance);
        private readonly List<(Frame Frame, bool IsT2)> _emitOrder = [];
        private readonly HashSet<Frame> _activeT1 = [];
        private readonly HashSet<Frame> _activeT2 = [];
        private readonly HashSet<Frame> _discoveredT1 = [];
        private readonly HashSet<Frame> _discoveredT2 = [];
        private StatementTable _table = null!;
        private bool _hasT2Frames;

        // State of the frame being written.
        private Frame _frame = null!;
        private bool _writingT2;
        private bool _frameUsesDrain;
        private Chunk _c = null!;
        private Chunk _variables = null!;
        private int _temps;
        private List<Dictionary<string, VariableInfo>> _scopes = null!;
        private List<SpanRewrite> _currentRewrites = [];

        public Generator(InstrumentationPlan plan, IReadOnlyList<DebugInput> inputs, InstrumentOptions options)
        {
            _plan = plan;
            _inputs = inputs;
            _options = options;
            _p = ChoosePrefix();
        }

        private bool UsesDefault(int input) => _inputs[input].UseDefault && !string.IsNullOrWhiteSpace(_plan.Entry.Inputs[input].Default);

        private PsqlSource Source => _frame.Routine.Source;

        private string Depth => _writingT2 ? $"{_p}MYD" : (_frame.Id == 0 ? "0" : $"{_p}DIN");

        private string DepthPlusOne => _frame.Id == 0 ? "1" : $":{_p}DIN + 1";

        private string CloneName(Frame frame) => $"{_p}P{frame.Id}";

        private string T2CloneName(Frame frame) => $"{_p}F{frame.Id}";

        private string Body => $"{_p}BODY";

        private string SqlNameOf(VariableInfo variable) =>
            variable.Role == VariableRole.Output && _frame.Target.Kind == PsqlRoutineKind.Function ? $"{_p}RES" : Quote(variable.Name);

        public InstrumentedBlock Run()
        {
            if (_plan.TriggerChain is { Count: > 0 } chain)
                return RunTriggerChain(chain);

            var entryFrame = new Frame(0, _plan.Entry.Name, _plan.Entry, _plan.Routine);
            _frames.Add(entryFrame);
            // Frame 0 is the EXECUTE BLOCK itself, never a DECLARE PROCEDURE FS$P0: do not put it in _frameByKey so
            // self-recursion from the entry routine creates a clone frame FS$P1.
            DiscoverT1(entryFrame);
            _table = StatementTable.Build(_frames.Select(f => (f.Id == 0 ? string.Empty : f.Name, f.Routine)));

            var writtenT1 = new Dictionary<Frame, WrittenFrame>();
            var writtenT2 = new Dictionary<Frame, WrittenFrame>();
            foreach (var (frame, isT2) in _emitOrder)
            {
                if (isT2)
                    writtenT2[frame] = WriteT2Frame(frame);
                else
                    writtenT1[frame] = WriteFrame(frame);
            }
            writtenT1[entryFrame] = WriteFrame(entryFrame);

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

            // Firebird wants every DECLARE VARIABLE before the first DECLARE PROCEDURE/FUNCTION, and callees defined
            // before callers.
            var entry = writtenT1[entryFrame];
            all.Add(entry.Variables);
            all.Add(entry.Subs);
            foreach (var (clone, isT2) in _emitOrder)
            {
                var w = isT2 ? writtenT2[clone] : writtenT1[clone];
                all.Line(w.Header);
                all.Line("as");
                all.Add(w.Variables);
                all.Add(w.Body);
            }

            all.Add(entry.Body);

            var frames = _frames.Select(f => new FrameTemplate(f.Id, f.Name, f.Target, f.Routine, f.Variables)).ToList();
            var selectable = _table.Entries.Any(e => e.Kind == StatementKind.Suspend && e.Source == entryFrame.Routine.Source);
            return new InstrumentedBlock(all.Text.ToString(), parameters, _table, frames, _p, all.Segments, selectable, _hasT2Frames);
        }

        // ---- callee discovery (T1 + T2) ----

        private Frame GetOrCreateFrame(string key, CalleeInfo info)
        {
            if (_frameByKey.TryGetValue(key, out var existing))
                return existing;
            var frame = new Frame(_frames.Count, info.Target.Name, info.Target, info.Routine!);
            _frames.Add(frame);
            _frameByKey[key] = frame;
            return frame;
        }

        private (string Key, CalleeInfo? Info) ResolveCallee(DebugTarget caller, PsqlRoutineKind kind, string? writtenPackage, string name)
        {
            var callerPkg = string.IsNullOrEmpty(caller.Package) ? null : caller.Package;
            if (writtenPackage is null && callerPkg is not null)
            {
                var siblingKey = CalleeInfo.KeyOf(kind, callerPkg, name);
                if (_plan.Callees.TryGetValue(siblingKey, out var sibling))
                    return (siblingKey, sibling);
            }
            var key = CalleeInfo.KeyOf(kind, writtenPackage, name);
            return (key, _plan.Callees.GetValueOrDefault(key));
        }

        private Call? CallOf(PsqlStatement statement, Frame frame)
        {
            var source = frame.Routine.Source;
            var subNames = frame.Routine.SubRoutines.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
            switch (statement)
            {
                case ExecuteProcedureStatement s:
                    return new Call(PsqlRoutineKind.Procedure, s.Package, s.Name, s.Arguments, s.Returning, null);
                case ForStatement { IsExecuteStatement: false, CursorName: null } s
                    when PsqlExpressions.SelectFromProcedure(source, s.Sql) is { } select:
                    return new Call(PsqlRoutineKind.Procedure, select.Package, select.Procedure, select.Arguments, s.Into, select);
                case AssignStatement s when s.Target.Qualifier is null
                    && PsqlExpressions.SingleCall(source, s.Value) is { } fnCall
                    && !(fnCall.Qualifier is null && subNames.Contains(fnCall.Name)):
                {
                    var (_, info) = ResolveCallee(frame.Target, PsqlRoutineKind.Function, fnCall.Qualifier, fnCall.Name);
                    if (info is not null && info.NotInstrumented != CalleeInfo.NotAProcedure)
                        return new Call(PsqlRoutineKind.Function, info.Target.Package, fnCall.Name, fnCall.Arguments, [s.Target], null);
                    return null;
                }
                case SimpleStatement { SimpleKind: StatementKind.Return } s when s.Args.Length > 0
                    && PsqlExpressions.SingleCall(source, s.Args) is { } retCall
                    && !(retCall.Qualifier is null && subNames.Contains(retCall.Name)):
                {
                    var (_, info) = ResolveCallee(frame.Target, PsqlRoutineKind.Function, retCall.Qualifier, retCall.Name);
                    if (info is not null && info.NotInstrumented != CalleeInfo.NotAProcedure)
                        return new Call(PsqlRoutineKind.Function, info.Target.Package, retCall.Name, retCall.Arguments, [], null, IsReturn: true);
                    return null;
                }
                default:
                    return null;
            }
        }

        private bool PackageCallsPrivate(CalleeInfo info)
        {
            var pkg = info.Target.Package;
            if (string.IsNullOrEmpty(pkg) || info.Routine is null)
                return false;
            var source = info.Routine.Source;
            foreach (var stmt in AllStatements(info.Routine))
            {
                if (CalledProcedureRef(stmt, source) is { } pr)
                {
                    var (_, pInfo) = ResolveCallee(info.Target, PsqlRoutineKind.Procedure, pr.Package, pr.Name);
                    if (pInfo is { IsPrivate: true } && pInfo.Target.Package == pkg)
                        return true;
                }
                if (stmt is BlockStatement)
                    continue;
                foreach (var call in PsqlExpressions.FindCalls(source, stmt.Span))
                {
                    var (_, fInfo) = ResolveCallee(info.Target, PsqlRoutineKind.Function, call.Qualifier, call.Name);
                    if (fInfo is { IsPrivate: true } && fInfo.Target.Package == pkg)
                        return true;
                }
            }
            return false;
        }

        private void DiscoverT1(Frame frame)
        {
            if (!_discoveredT1.Add(frame))
                return;
            _activeT1.Add(frame);
            var subNames = frame.Routine.SubRoutines.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);

            foreach (var statement in AllStatements(frame.Routine))
            {
                var call = CallOf(statement, frame);
                if (call is not null && CheckT1(call, frame, statement) is { } relay)
                {
                    _relays[statement] = relay;
                    _relayCalls[statement] = call;
                    var key = CalleeInfo.KeyOf(call.Kind, relay.Callee.Target.Package, call.Name);
                    var clone = GetOrCreateFrame(key, relay.Callee);
                    _t1Clones.Add(clone);
                    DiscoverT1(clone);

                    // Inspect relay arguments for nested T2 function calls (e.g. `return add_two(add_two(n));`).
                    foreach (var arg in call.Arguments)
                        DiscoverT2InSpan(statement, arg, frame, isCallerT2: false, subNames, excludedSelectProc: null);
                    continue;
                }

                // If an unqualified call to a public package sibling fell back to uninstrumented, qualify it so it
                // compiles inside EXECUTE BLOCK (which is outside the package).
                if (call is not null && !string.IsNullOrEmpty(frame.Target.Package) && call.Package is null
                    && statement is ExecuteProcedureStatement { Package: null } ep
                    && ResolveCallee(frame.Target, PsqlRoutineKind.Procedure, null, ep.Name).Info is { IsPrivate: false } sibProc)
                {
                    AddRewrite(_rewritesByStatement, statement, FindProcedureNameSpan(frame.Routine.Source, ep), $"{Quote(sibProc.Target.Package!)}.{Quote(ep.Name)}");
                }

                DiscoverT2InStatement(statement, frame, isCallerT2: false, subNames);
            }

            _activeT1.Remove(frame);
            if (frame.Id > 0)
                _emitOrder.Add((frame, IsT2: false));
        }

        private void DiscoverT2(Frame frame)
        {
            if (!_discoveredT2.Add(frame))
                return;
            _activeT2.Add(frame);
            var subNames = frame.Routine.SubRoutines.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);

            foreach (var statement in AllStatements(frame.Routine))
            {
                if (statement is ExecuteProcedureStatement or ForStatement { IsExecuteStatement: false, CursorName: null }
                    && CalledProcedureRef(statement, frame.Routine.Source) is { } pr
                    && ResolveCallee(frame.Target, PsqlRoutineKind.Procedure, pr.Package, pr.Name).Info is { NotInstrumented: not CalleeInfo.NotAProcedure })
                {
                    AddUncalled(_t2UncalledByStatement, statement, "procedure calls inside expression functions are not instrumented");
                }

                DiscoverT2InStatement(statement, frame, isCallerT2: true, subNames);
            }

            _activeT2.Remove(frame);
            _emitOrder.Add((frame, IsT2: true));
        }

        private void DiscoverT2InStatement(PsqlStatement statement, Frame frame, bool isCallerT2, HashSet<string> subNames)
        {
            if (statement is BlockStatement or AutonomousStatement)
                return;

            var source = frame.Routine.Source;
            ProcedureSelect? excludedSelect = statement is ForStatement { IsExecuteStatement: false, CursorName: null } f
                ? PsqlExpressions.SelectFromProcedure(source, f.Sql)
                : null;

            IEnumerable<TextSpan> spans = statement switch
            {
                IfStatement s => [s.Condition],
                WhileStatement s => [s.Condition],
                ForStatement s => [s.Sql],
                ExecuteProcedureStatement s => s.Arguments,
                AssignStatement s => [s.Value],
                SimpleStatement { SimpleKind: StatementKind.Return } s when s.Args.Length > 0 => [s.Args],
                _ => [statement.Span],
            };

            foreach (var span in spans)
                DiscoverT2InSpan(statement, span, frame, isCallerT2, subNames, excludedSelect);
        }

        private void DiscoverT2InSpan(
            PsqlStatement statement, TextSpan span, Frame frame, bool isCallerT2, HashSet<string> subNames, ProcedureSelect? excludedSelectProc)
        {
            if (span.Length <= 0)
                return;

            var source = frame.Routine.Source;
            foreach (var call in PsqlExpressions.FindCalls(source, span))
            {
                if (call.Qualifier is null && subNames.Contains(call.Name))
                    continue;
                if (excludedSelectProc is not null && call.Name == excludedSelectProc.Procedure && call.Qualifier == excludedSelectProc.Package
                    && !excludedSelectProc.Arguments.Any(a => call.Span.Start >= a.Start && call.Span.End <= a.End))
                    continue;

                var (key, info) = ResolveCallee(frame.Target, PsqlRoutineKind.Function, call.Qualifier, call.Name);
                if (info is null || info.NotInstrumented == CalleeInfo.NotAProcedure)
                    continue;

                var targetDict = isCallerT2 ? _t2UncalledByStatement : null;
                string? reason = null;
                if ((frame.Id > 0 || isCallerT2) && !_options.Firebird4OrNewer)
                    reason = "nested calls are not instrumented on Firebird 3";
                else if (info.NotInstrumented is not null || info.Routine is null)
                    reason = info.NotInstrumented ?? "no source";
                else if (!string.IsNullOrEmpty(info.Target.Package) && !_options.Firebird4OrNewer && PackageCallsPrivate(info))
                    reason = "package routine calls a private routine (not supported on Firebird 3)";
                else if (_frameByKey.TryGetValue(key, out var known) && _activeT2.Contains(known))
                    reason = "the functions call each other in a circle";
                else if (call.Arguments.Count > info.Target.Inputs.Count)
                    reason = "more arguments than the function has inputs";

                if (reason is not null)
                {
                    if (isCallerT2)
                        AddUncalled(targetDict!, statement, reason);
                    else
                        _uncalled[statement] = reason;

                    if (call.Qualifier is null && !string.IsNullOrEmpty(frame.Target.Package) && !info.IsPrivate && info.Target.Package == frame.Target.Package)
                        AddRewrite(_rewritesByStatement, statement, call.NameSpan, $"{Quote(info.Target.Package)}.{Quote(call.Name)}");
                    continue;
                }

                var clone = GetOrCreateFrame(key, info);
                _t2Clones.Add(clone);
                _hasT2Frames = true;
                DiscoverT2(clone);

                var replaceSpan = new TextSpan(call.Span.Start, call.NameSpan.End);
                AddRewrite(_t2RewritesByStatement, statement, replaceSpan, T2CloneName(clone));
            }
        }

        private static TextSpan FindProcedureNameSpan(PsqlSource source, ExecuteProcedureStatement ep)
        {
            var tokens = source.CodeTokens.Where(t => t.Start >= ep.Span.Start && t.End <= ep.Span.End).ToList();
            if (tokens.Count >= 3)
                return new TextSpan(tokens[2].Start, tokens[2].End);
            return ep.Span;
        }

        private static void AddRewrite(Dictionary<object, List<SpanRewrite>> map, object statement, TextSpan span, string replacement)
        {
            if (!map.TryGetValue(statement, out var list))
                map[statement] = list = [];
            if (!list.Any(r => r.Start == span.Start && r.End == span.End))
                list.Add(new SpanRewrite(span.Start, span.End, replacement));
        }

        private static void AddUncalled(Dictionary<object, List<string>> map, object statement, string reason)
        {
            if (!map.TryGetValue(statement, out var list))
                map[statement] = list = [];
            if (!list.Contains(reason))
                list.Add(reason);
        }

        // The relay for a call, or null with the reason in _uncalled[statement]: the call then runs for real, as written.
        private Relay? CheckT1(Call call, Frame frame, PsqlStatement statement)
        {
            var reason = ReasonT1(call, frame, out var relay);
            if (!string.IsNullOrEmpty(reason))
                _uncalled[statement] = reason;
            return relay;
        }

        private string? ReasonT1(Call call, Frame frame, out Relay? relay)
        {
            relay = null;

            var (key, info) = ResolveCallee(frame.Target, call.Kind, call.Package, call.Name);
            if (info is null || info.NotInstrumented == CalleeInfo.NotAProcedure)
                return string.Empty;
            if (frame.Id > 0 && !_options.Firebird4OrNewer)
                return "nested calls are not instrumented on Firebird 3";
            if (_frameByKey.TryGetValue(key, out var known) && known != frame && _activeT1.Contains(known))
                return call.Kind == PsqlRoutineKind.Function ? "the functions call each other in a circle" : "the procedures call each other in a circle";
            if (info.NotInstrumented is not null || info.Routine is null)
                return info.NotInstrumented ?? "no source";
            if (!string.IsNullOrEmpty(info.Target.Package) && !_options.Firebird4OrNewer && PackageCallsPrivate(info))
                return "package routine calls a private routine (not supported on Firebird 3)";
            if (call.Arguments.Count > info.Target.Inputs.Count)
                return call.Kind == PsqlRoutineKind.Function ? "more arguments than the function has inputs" : "more arguments than the procedure has inputs";
            if (call.Targets.Any(t => t.Qualifier is not null))
                return "the results go to NEW or OLD";

            if (call.Kind == PsqlRoutineKind.Function)
            {
                relay = new Relay(info, [0]);
                return null;
            }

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

        private void EnsureFrameVariables(Frame frame)
        {
            if (frame.Variables.Count > 0)
                return;
            foreach (var input in frame.Target.Inputs)
                Add(frame, input.Name, input.DataType, input.Writable ? VariableRole.Output : VariableRole.Input);
            foreach (var output in frame.Target.Outputs)
                Add(frame, output.Name, output.DataType, VariableRole.Output);
        }

        private bool FrameNeedsDrain(Frame frame) =>
            _hasT2Frames && AllStatements(frame.Routine).Any(s =>
                _t2RewritesByStatement.ContainsKey(s)
                || (s is BlockStatement b && b.Handlers.Count > 0));

        private WrittenFrame WriteFrame(Frame frame)
        {
            _frame = frame;
            _writingT2 = false;
            _scopes = [[]];
            var variables = new Chunk();
            var subs = new Chunk();
            _variables = variables;
            _temps = 0;
            _frameUsesDrain = FrameNeedsDrain(frame);
            var isClone = frame.Id > 0;

            var hadVars = frame.Variables.Count > 0;
            if (!hadVars)
            {
                foreach (var input in frame.Target.Inputs)
                    Add(input.Name, input.DataType, input.Writable ? VariableRole.Output : VariableRole.Input);
                foreach (var output in frame.Target.Outputs)
                    Add(output.Name, output.DataType, VariableRole.Output);
            }
            else
            {
                foreach (var v in frame.Variables.Where(v => v.Role is VariableRole.Input or VariableRole.Output))
                    _scopes[^1][v.Name] = v;
            }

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
                {
                    var varName = frame.Target.Kind == PsqlRoutineKind.Function ? $"{_p}RES" : Quote(output.Name);
                    variables.Line($"declare variable {varName} {output.DataType};");
                }
            }

            if (_frameUsesDrain)
            {
                variables.Line($"declare variable {_p}DI integer;");
                variables.Line($"declare variable {_p}DN integer;");
                variables.Line($"declare variable {_p}DS varchar({T2BufferLimit}) character set utf8;");
                variables.Line($"declare variable {_p}DP integer;");
                variables.Line($"declare variable {_p}CD integer;");
            }

            var defaulted = new List<VariableInfo>();
            foreach (var declaration in frame.Routine.Declarations)
            {
                _c = declaration is SubRoutineDeclaration ? subs : variables;
                Declare(declaration, defaulted, register: !hadVars);
            }
            if (hadVars)
                RegisterExistingLocals(frame);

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
            {
                if (frame.Target.Kind == PsqlRoutineKind.Trigger)
                {
                    var writableList = frame.Target.Inputs.Where(i => i.Writable).ToList();
                    for (var i = 0; i < writableList.Count; i++)
                        body.Line($"{_p}O{i} = {Quote(writableList[i].Name)};");
                }
                body.Line($"{_p}K = 9; suspend;");
            }
            body.Line("end");
            return new WrittenFrame(header, variables, subs, body);
        }

        private WrittenFrame WriteT2Frame(Frame frame)
        {
            _frame = frame;
            _writingT2 = true;
            _scopes = [[]];
            var variables = new Chunk();
            _variables = variables;
            _temps = 0;
            _frameUsesDrain = false;

            var hadVars = frame.Variables.Count > 0;
            if (!hadVars)
            {
                foreach (var input in frame.Target.Inputs)
                    Add(input.Name, input.DataType, VariableRole.Input);
                foreach (var output in frame.Target.Outputs)
                    Add(output.Name, output.DataType, VariableRole.Output);
            }
            else
            {
                foreach (var v in frame.Variables.Where(v => v.Role is VariableRole.Input or VariableRole.Output))
                    _scopes[^1][v.Name] = v;
            }

            var returnType = frame.Target.Outputs[0].DataType;
            var inputs = frame.Target.Inputs.Select(i =>
                $"{Quote(i.Name)} {i.DataType}{(i.NotNull ? " not null" : "")}{(string.IsNullOrWhiteSpace(i.Default) ? "" : " = " + i.Default)}");
            var header = $"declare function {T2CloneName(frame)} ({string.Join(", ", inputs)}) returns {returnType}";

            variables.Line($"declare variable {_p}MYD integer;");
            variables.Line($"declare variable {_p}BC varchar({T2BufferLimit}) character set utf8 = '';");
            variables.Line($"declare variable {_p}BL varchar(4200) character set utf8;");
            variables.Line($"declare variable {_p}BN integer;");
            variables.Line($"declare variable {_p}CD integer;");
            variables.Line($"declare variable {_p}RES {returnType};");

            var defaulted = new List<VariableInfo>();
            foreach (var declaration in frame.Routine.Declarations)
            {
                _c = variables;
                Declare(declaration, defaulted, register: !hadVars);
            }
            if (hadVars)
                RegisterExistingLocals(frame);

            var body = new Chunk();
            _c = body;
            body.Line("begin");
            body.Line($"{_p}MYD = coalesce(cast(rdb$get_context('USER_TRANSACTION', '{_p}BD') as integer), 0) + 1;");
            body.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}BD', cast({_p}MYD as varchar(16)));");
            EmitT2Line($"'E|' || {_p}MYD || '|{frame.Id}' || ascii_char(10)");
            foreach (var variable in frame.Variables.Where(v => v.Role == VariableRole.Input).Concat(defaulted))
                EmitT2Var(variable);

            body.Line("begin");
            EmitT2Block(frame.Routine.Body!);
            body.Line("when any do\nbegin");
            EmitT2Flush();
            body.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}BD', cast({_p}MYD - 1 as varchar(16)));");
            body.Line("exception;\nend\nend");

            EmitT2Flush();
            body.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}BD', cast({_p}MYD - 1 as varchar(16)));");
            body.Line("return null;");
            body.Line("end");
            return new WrittenFrame(header, variables, new Chunk(), body);
        }

        private void RegisterExistingLocals(Frame frame)
        {
            foreach (var v in frame.Variables.Where(v => v.Role == VariableRole.Local))
                _scopes[^1][v.Name] = v;
        }

        private InstrumentedBlock RunTriggerChain(IReadOnlyList<TriggerChainStep> chain)
        {
            var driverInputs = _plan.Entry.Inputs
                .Select(i => i.Name.StartsWith("NEW.", StringComparison.Ordinal) && _plan.Entry.TriggerEvent is "INSERT" or "UPDATE"
                    ? i with { Writable = true }
                    : i)
                .ToList();
            var driverTarget = _plan.Entry with { Name = $"CHAIN:{_plan.Entry.Table}", Inputs = driverInputs, Outputs = [] };
            var driverRoutine = PsqlParser.ParseBody("begin end", PsqlRoutineKind.Procedure);
            var entryFrame = new Frame(0, driverTarget.Name, driverTarget, driverRoutine);
            _frames.Add(entryFrame);

            var stepFrames = new List<(TriggerChainStep Step, Frame? Frame)>();
            foreach (var step in chain)
            {
                if (step.Routine is null || step.NotInstrumented is not null)
                {
                    stepFrames.Add((step, null));
                    continue;
                }
                var frame = new Frame(_frames.Count, step.Name, step.Target, step.Routine);
                _frames.Add(frame);
                _frameByKey[CalleeInfo.KeyOf(step.Target.Kind, step.Target.Package, step.Name)] = frame;
                _t1Clones.Add(frame);
                DiscoverT1(frame);
                stepFrames.Add((step, frame));
            }

            _table = StatementTable.Build(_frames.Select(f => (f.Id == 0 ? string.Empty : f.Name, f.Routine)));

            var writtenT1 = new Dictionary<Frame, WrittenFrame>();
            var writtenT2 = new Dictionary<Frame, WrittenFrame>();
            foreach (var (frame, isT2) in _emitOrder)
            {
                if (isT2)
                    writtenT2[frame] = WriteT2Frame(frame);
                else
                    writtenT1[frame] = WriteFrame(frame);
            }

            // Build driver frame 0 variables (OLD.* / NEW.*).
            foreach (var input in driverInputs)
                Add(entryFrame, input.Name, input.DataType, input.Writable ? VariableRole.Output : VariableRole.Input);

            var parameters = new List<object?>();
            var header = new List<string>();
            for (var i = 0; i < driverInputs.Count; i++)
            {
                var input = driverInputs[i];
                header.Add($"{Quote(input.Name)} {input.DataType}{(input.NotNull ? " not null" : "")} = ?");
                parameters.Add(_inputs[i].Value);
            }

            var driverVars = new Chunk();
            var driverBody = new Chunk();
            var trace = $"{_p}K, {_p}D, {_p}S, {_p}V, {_p}T, {_p}B, {_p}N, {_p}L";
            var tempIdx = 0;

            driverBody.Line("begin");
            driverBody.Line($"{_p}D = 0;");
            driverBody.Line($"{_p}K = 1; {_p}S = 0; suspend;");
            foreach (var v in entryFrame.Variables)
                driverBody.Line(CaptureVar(_p, v, _options.MaxValueLength));

            void EmitChainHalf(bool before)
            {
                foreach (var (step, frame) in stepFrames.Where(s => s.Step.IsBefore == before))
                {
                    if (frame is null)
                    {
                        var msg = $"Trigger {step.Name} (not instrumented: {step.NotInstrumented ?? "no source"})".Replace("'", "''");
                        driverBody.Line($"{_p}K = 7; {_p}D = 0; {_p}S = 0; {_p}T = '{msg}'; suspend;");
                        continue;
                    }

                    var writable = step.Target.Inputs.Where(i => i.Writable).ToList();
                    var temps = writable.Select(_ => $"{_p}TR{tempIdx++}").ToList();
                    for (var i = 0; i < writable.Count; i++)
                        driverVars.Line($"declare variable {temps[i]} {writable[i].DataType};");

                    var inArgs = string.Join(", ", new[] { "1" }.Concat(step.Target.Inputs.Select(i => ":" + Quote(i.Name))));
                    var outCols = string.Concat(writable.Select((_, i) => $", {_p}O{i}"));
                    var outInto = string.Concat(temps.Select(t => ", :" + t));
                    driverBody.Line($"for select {trace}{outCols} from {CloneName(frame)}({inArgs}) into :{trace.Replace(", ", ", :")}{outInto} do");
                    driverBody.Line($"if ({_p}K = 9) then\nbegin");
                    for (var i = 0; i < writable.Count; i++)
                        driverBody.Line($"{Quote(writable[i].Name)} = {temps[i]};");
                    driverBody.Line("end\nelse suspend;");
                    driverBody.Line($"{_p}D = 0;");
                    foreach (var w in writable)
                    {
                        var drvVar = entryFrame.Variables.First(v => v.Name == w.Name);
                        driverBody.Line(CaptureVar(_p, drvVar, _options.MaxValueLength));
                    }
                }
            }

            EmitChainHalf(before: true);
            driverBody.Line($"{_p}K = 7; {_p}D = 0; {_p}S = 0; {_p}T = 'Row write (skipped in emulated firing)'; suspend;");
            EmitChainHalf(before: false);

            foreach (var v in entryFrame.Variables.Where(v => v.Role == VariableRole.Output))
                driverBody.Line(CaptureVar(_p, v, _options.MaxValueLength));
            driverBody.Line($"{_p}K = 4; {_p}S = {_table.EndIdOf(driverRoutine)}; suspend;");
            driverBody.Line("end");

            var all = new Chunk();
            var m = _options.MaxValueLength;
            all.Line($"execute block{(header.Count > 0 ? " (" + string.Join(", ", header) + ")" : "")}");
            all.Line($"returns ({_p}K smallint, {_p}D integer, {_p}S integer, {_p}V smallint, {_p}T varchar({m}) character set utf8, "
                + $"{_p}B varchar({m}) character set octets, {_p}N double precision, {_p}L bigint)");
            all.Line("as");
            all.Add(driverVars);
            foreach (var (clone, isT2) in _emitOrder)
            {
                var w = isT2 ? writtenT2[clone] : writtenT1[clone];
                all.Line(w.Header);
                all.Line("as");
                all.Add(w.Variables);
                all.Add(w.Body);
            }
            all.Add(driverBody);

            var frames = _frames.Select(f => new FrameTemplate(f.Id, f.Name, f.Target, f.Routine, f.Variables)).ToList();
            return new InstrumentedBlock(all.Text.ToString(), parameters, _table, frames, _p, all.Segments, false, _hasT2Frames);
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
            if (frame.Target.Kind == PsqlRoutineKind.Function)
                returns.Add($"{_p}RES {frame.Target.Outputs[0].DataType}");
            else if (frame.Target.Kind == PsqlRoutineKind.Trigger)
            {
                var idx = 0;
                returns.AddRange(frame.Target.Inputs.Where(i => i.Writable).Select(i => $"{_p}O{idx++} {i.DataType}"));
            }
            else
                returns.AddRange(frame.Target.Outputs.Select(o => $"{Quote(o.Name)} {o.DataType}"));
            return $"declare procedure {CloneName(frame)} ({string.Join(", ", inputs)}) returns ({string.Join(", ", returns)})";
        }

        private string ChoosePrefix()
        {
            var words = new List<string>();
            var sources = new List<(DebugTarget Target, PsqlSource Source)> { (_plan.Entry, _plan.Routine.Source) };
            if (_plan.TriggerChain is { Count: > 0 } chain)
                sources.AddRange(chain.Where(s => s.Routine is not null).Select(s => (s.Target, s.Routine!.Source)));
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

        private VariableInfo Add(string name, string typeText, VariableRole role) => Add(_frame, name, typeText, role);

        private VariableInfo Add(Frame frame, string name, string typeText, VariableRole role)
        {
            var key = TypeResolver.Clean(typeText);
            if (!_plan.Types.TryGetValue(key, out var type))
                throw new InstrumentationException($"The type '{key}' of {name} was not resolved.");
            var info = new VariableInfo(frame.Variables.Count, name, type, role);
            frame.Variables.Add(info);
            if (ReferenceEquals(frame, _frame) && _scopes is { Count: > 0 })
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

        private void Declare(PsqlDeclaration declaration, List<VariableInfo> defaulted, bool register = true)
        {
            switch (declaration)
            {
                case VariableDeclaration v:
                    var info = register
                        ? Add(v.Name, Source.TextOf(v.Type), VariableRole.Local)
                        : Lookup(v.Name) ?? _frame.Variables.FirstOrDefault(x => x.Name == v.Name && x.Role == VariableRole.Local);
                    if (!register && info is not null)
                        _scopes[^1][v.Name] = info;
                    User(v.Span);
                    _c.Append(";\n");
                    if (v.Default is not null && info is not null)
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

        private void EmitVar(VariableInfo variable) => _c.Line(CaptureVar(_p, variable, _options.MaxValueLength, SqlNameOf(variable)));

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
                {
                    if (_writingT2)
                        EmitT2Var(variable);
                    else
                        EmitVar(variable);
                }
            }
        }

        // ---- T2 helpers ----

        private void EmitT2Flush()
        {
            _c.Line($"if (octet_length({_p}BC) > 0) then\nbegin");
            _c.Line($"{_p}BN = coalesce(cast(rdb$get_context('USER_TRANSACTION', '{_p}BN') as integer), 0);");
            _c.Line($"if ({_p}BN < {_options.T2BufferCap}) then\nbegin");
            _c.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}B' || {_p}BN, {_p}BC);");
            _c.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}BN', cast({_p}BN + 1 as varchar(16)));");
            _c.Line("end\nelse");
            _c.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}BT', '1');");
            _c.Line($"{_p}BC = '';\nend");
        }

        private void EmitT2Line(string expression)
        {
            _c.Line($"{_p}BL = {expression};");
            _c.Line($"if (char_length({_p}BC) + char_length({_p}BL) > {T2FlushThreshold}) then\nbegin");
            EmitT2Flush();
            _c.Line("end");
            _c.Line($"{_p}BC = {_p}BC || {_p}BL;");
        }

        private static string T2EscapeExpr(string expr) =>
            $"replace(replace(replace(replace({expr}, '\\', '\\\\'), '|', '\\|'), ascii_char(13), '\\r'), ascii_char(10), '\\n')";

        private void EmitT2Var(VariableInfo variable)
        {
            var n = SqlNameOf(variable);
            var m2 = Math.Min(_options.MaxValueLength, T2MaxValueCap);
            var head = $"'V|' || {_p}MYD || '|{variable.Index}|'";
            string expr;
            switch (variable.Type.Kind)
            {
                case CaptureKind.Scalar:
                    expr = $"{head} || iif({n} is null, '1||', '0||' || {T2EscapeExpr($"cast({n} as varchar(64))")})";
                    break;
                case CaptureKind.Double:
                    expr = $"{head} || iif({n} is null, '1||', '0||#' || cast({n} as varchar(64)))";
                    break;
                case CaptureKind.String or CaptureKind.BlobText:
                    expr = $"{head} || iif({n} is null, '1||', '0|' || char_length({n}) || '|' || {T2EscapeExpr($"substring({n} from 1 for {m2})")})";
                    break;
                case CaptureKind.Bytes or CaptureKind.BlobBytes:
                    expr = _options.Firebird5OrNewer
                        ? $"{head} || iif({n} is null, '1||', '0|' || octet_length({n}) || '|0x' || hex_encode(cast(substring({n} from 1 for {m2}) as varchar({m2}) character set octets)))"
                        : $"{head} || iif({n} is null, '1||', '0|' || octet_length({n}) || '|:' || cast(octet_length({n}) as varchar(16)))";
                    break;
                default:
                    return;
            }
            EmitT2Line($"{expr} || ascii_char(10)");
        }

        private void EmitDrain()
        {
            var m = _options.MaxValueLength;
            _c.Line($"{_p}DN = coalesce(cast(rdb$get_context('USER_TRANSACTION', '{_p}BN') as integer), 0);");
            _c.Line($"if ({_p}DN > 0) then\nbegin");
            _c.Line($"{_p}DI = 0;");
            _c.Line($"while ({_p}DI < {_p}DN) do\nbegin");
            _c.Line($"{_p}DS = rdb$get_context('USER_TRANSACTION', '{_p}B' || {_p}DI);");
            _c.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}B' || {_p}DI, null);");
            _c.Line($"{_p}DP = 1;");
            _c.Line($"while ({_p}DS is not null and {_p}DP <= char_length({_p}DS)) do\nbegin");
            _c.Line($"{_p}K = 8; {_p}D = {Depth}; {_p}S = 0; {_p}T = substring({_p}DS from {_p}DP for {m}); suspend;");
            _c.Line($"{_p}DP = {_p}DP + {m};");
            _c.Line("end");
            _c.Line($"{_p}DI = {_p}DI + 1;");
            _c.Line("end");
            _c.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}BN', null);");
            _c.Line("end");
            _c.Line($"if (rdb$get_context('USER_TRANSACTION', '{_p}BT') = '1') then\nbegin");
            _c.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}BT', null);");
            _c.Line($"{_p}K = 8; {_p}D = {Depth}; {_p}S = -1; {_p}T = 'T'; suspend;");
            _c.Line("end");
            _c.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}BD', null);");
        }

        private void Step(object node)
        {
            var id = _table.IdOf(node);
            if (_options.Overrides is { Count: > 0 } all)
            {
                var matching = all.Where(o => o.StatementId == id).ToList();
                if (matching.Count > 0)
                {
                    var counter = $"{_p}H_{id}";
                    _variables.Line($"declare variable {counter} integer = 0;");
                    _c.Line($"{counter} = {counter} + 1;");
                    foreach (var ov in matching)
                    {
                        var variable = Lookup(ov.VariableName)
                            ?? throw new InstrumentationException($"Variable '{ov.VariableName}' is not in scope at statement {id}.");
                        _c.Line($"if ({counter} = {ov.HitNumber}) then\nbegin");
                        _c.Line($"{SqlNameOf(variable)} = {ov.SqlLiteral};");
                        EmitVar(variable);
                        _c.Line("end");
                    }
                }
            }
            _c.Line($"{_p}K = 2; {_p}S = {id}; suspend;");
            if (_uncalled.TryGetValue(node, out var reason))
                _c.Line($"{_p}K = 7; {_p}S = {id}; {_p}T = '{reason.Replace("'", "''")}'; suspend;");
        }

        private void T2Step(object node)
        {
            var id = _table.IdOf(node);
            EmitT2Line($"'S|' || {_p}MYD || '|{id}' || ascii_char(10)");
            if (_t2UncalledByStatement.TryGetValue(node, out var reasons))
            {
                foreach (var reason in reasons)
                {
                    var safe = reason.Replace("'", "''").Replace("\\", "\\\\").Replace("|", "\\|");
                    EmitT2Line($"'U|' || {_p}MYD || '|{id}|{safe}' || ascii_char(10)");
                }
            }
        }

        private static string Label(string label) => Quote(label) + ":";

        private List<SpanRewrite> RewritesFor(object statement)
        {
            var combined = new List<SpanRewrite>();
            if (_rewritesByStatement.TryGetValue(statement, out var plain))
                combined.AddRange(plain);
            if (_t2RewritesByStatement.TryGetValue(statement, out var t2))
                combined.AddRange(t2);
            return combined;
        }

        // ---- live statements ----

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
            _currentRewrites = [];
            _c.Append("when ");
            User(handler.Conditions);
            _c.Append(" do\nbegin\n");
            if (_frameUsesDrain)
                EmitDrain();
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
                EmitRelay(statement, _relayCalls[statement], relay);
                return;
            }

            var hasT2 = _t2RewritesByStatement.ContainsKey(statement);
            _currentRewrites = RewritesFor(statement);

            switch (statement)
            {
                case BlockStatement block:
                    EmitBlock(block);
                    return;
                case IfStatement s:
                    Step(s);
                    if (hasT2)
                        _c.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}BD', cast({Depth} as varchar(16)));");
                    _c.Append("if (");
                    User(s.Condition);
                    _c.Append(") then\nbegin\n");
                    if (hasT2)
                        EmitDrain();
                    EmitStatement(s.Then);
                    _c.Line("end");
                    if (s.Else is { } otherwise)
                    {
                        _c.Line("else\nbegin");
                        if (hasT2)
                            EmitDrain();
                        EmitStatement(otherwise);
                        _c.Line("end");
                    }
                    else if (hasT2)
                    {
                        _c.Line("else\nbegin");
                        EmitDrain();
                        _c.Line("end");
                    }
                    return;
                case WhileStatement s:
                    if (s.Label is { } whileLabel)
                        _c.Line(Label(whileLabel));
                    _c.Line("while (true) do\nbegin");
                    Step(s);
                    if (hasT2)
                        _c.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}BD', cast({Depth} as varchar(16)));");
                    _c.Append("if (");
                    User(s.Condition);
                    _c.Append(") then\nbegin\n");
                    if (hasT2)
                        EmitDrain();
                    EmitStatement(s.Body);
                    if (hasT2)
                    {
                        _c.Line("end\nelse\nbegin");
                        EmitDrain();
                        _c.Line("leave;\nend\nend");
                    }
                    else
                    {
                        _c.Line("end\nelse leave;\nend");
                    }
                    return;
                case ForStatement s:
                    EmitFor(s, hasT2);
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
                    if (hasT2)
                        _c.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}BD', cast({Depth} as varchar(16)));");
                    UserStatement(s);
                    if (hasT2)
                        EmitDrain();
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
                case SimpleStatement { SimpleKind: StatementKind.Return } s:
                    Step(s);
                    if (s.Args.Length > 0)
                    {
                        if (hasT2)
                            _c.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}BD', cast({Depth} as varchar(16)));");
                        _c.Append($"{_p}RES = ");
                        User(s.Args);
                        _c.Append(";\n");
                        if (hasT2)
                            EmitDrain();
                    }
                    EmitOutputs();
                    _c.Line($"{_p}K = 10; {_p}S = {_table.IdOf(s)}; suspend;");
                    _c.Line(_frame.Id == 0 ? "exit;" : $"leave {Body};");
                    return;
                case SqlStatement s:
                    Step(s);
                    if (hasT2)
                        _c.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}BD', cast({Depth} as varchar(16)));");
                    UserStatement(s);
                    if (hasT2)
                        EmitDrain();
                    EmitVars(s.Into);
                    return;
                case ExecuteProcedureStatement s:
                    Step(s);
                    if (hasT2)
                        _c.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}BD', cast({Depth} as varchar(16)));");
                    UserStatement(s);
                    if (hasT2)
                        EmitDrain();
                    EmitVars(s.Returning);
                    return;
                case ExecuteStatementStatement s:
                    Step(s);
                    if (hasT2)
                        _c.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}BD', cast({Depth} as varchar(16)));");
                    UserStatement(s);
                    if (hasT2)
                        EmitDrain();
                    EmitVars(s.Into);
                    return;
                case CursorStatement s:
                    Step(s);
                    if (hasT2)
                        _c.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}BD', cast({Depth} as varchar(16)));");
                    UserStatement(s);
                    if (hasT2)
                        EmitDrain();
                    EmitVars(s.Into);
                    return;
                default:
                    Step(statement);
                    if (hasT2)
                        _c.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}BD', cast({Depth} as varchar(16)));");
                    UserStatement(statement);
                    if (hasT2)
                        EmitDrain();
                    return;
            }
        }

        // ---- T2 recorded statements ----

        private void EmitT2Block(BlockStatement block)
        {
            _scopes.Add([]);
            _c.Line("begin");
            var defaulted = new List<VariableInfo>();
            foreach (var declaration in block.Declarations)
                Declare(declaration, defaulted);
            foreach (var variable in defaulted)
                EmitT2Var(variable);
            foreach (var statement in block.Statements)
                EmitT2Statement(statement);
            foreach (var handler in block.Handlers)
                EmitT2Handler(handler);
            _c.Line("end");
            _scopes.RemoveAt(_scopes.Count - 1);
        }

        private void EmitT2Handler(WhenHandler handler)
        {
            _currentRewrites = [];
            _c.Append("when ");
            User(handler.Conditions);
            _c.Append(" do\nbegin\n");
            var msg = _options.Firebird4OrNewer ? " || '|' || coalesce(rdb$error(message), '')" : string.Empty;
            EmitT2Line($"'H|' || {_p}MYD || '|{_table.IdOf(handler)}|' || gdscode || '|' || {T2EscapeExpr($"cast(sqlstate as varchar(5)){msg}")} || ascii_char(10)");
            EmitT2Statement(handler.Body);
            _c.Line("end");
        }

        private void EmitT2Statement(PsqlStatement statement)
        {
            var hasT2 = _t2RewritesByStatement.ContainsKey(statement);
            _currentRewrites = RewritesFor(statement);

            switch (statement)
            {
                case BlockStatement block:
                    EmitT2Block(block);
                    return;
                case IfStatement s:
                    T2Step(s);
                    if (hasT2)
                        EmitT2Flush();
                    _c.Append("if (");
                    User(s.Condition);
                    _c.Append(") then\nbegin\n");
                    EmitT2Statement(s.Then);
                    _c.Line("end");
                    if (s.Else is { } otherwise)
                    {
                        _c.Line("else\nbegin");
                        EmitT2Statement(otherwise);
                        _c.Line("end");
                    }
                    return;
                case WhileStatement s:
                    if (s.Label is { } whileLabel)
                        _c.Line(Label(whileLabel));
                    _c.Line("while (true) do\nbegin");
                    T2Step(s);
                    if (hasT2)
                        EmitT2Flush();
                    _c.Append("if (");
                    User(s.Condition);
                    _c.Append(") then\nbegin\n");
                    EmitT2Statement(s.Body);
                    _c.Line("end\nelse leave;\nend");
                    return;
                case ForStatement s:
                    T2Step(s);
                    if (hasT2)
                        EmitT2Flush();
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
                    EmitT2Statement(s.Body);
                    _c.Line("end");
                    return;
                case AssignStatement s:
                    T2Step(s);
                    if (hasT2)
                        EmitT2Flush();
                    UserStatement(s);
                    EmitVars([s.Target]);
                    return;
                case SimpleStatement { SimpleKind: StatementKind.Return } s:
                    T2Step(s);
                    if (hasT2)
                        EmitT2Flush();
                    if (s.Args.Length > 0)
                    {
                        _c.Append($"{_p}RES = ");
                        User(s.Args);
                        _c.Append(";\n");
                    }
                    else
                    {
                        _c.Line($"{_p}RES = null;");
                    }
                    EmitT2Var(_frame.Variables.First(v => v.Role == VariableRole.Output));
                    EmitT2Line($"'X|' || {_p}MYD || '|{_table.IdOf(s)}' || ascii_char(10)");
                    EmitT2Flush();
                    _c.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}BD', cast({_p}MYD - 1 as varchar(16)));");
                    _c.Line($"return {_p}RES;");
                    return;
                case SqlStatement s:
                    T2Step(s);
                    if (hasT2)
                        EmitT2Flush();
                    UserStatement(s);
                    EmitVars(s.Into);
                    return;
                case ExecuteProcedureStatement s:
                    T2Step(s);
                    if (hasT2)
                        EmitT2Flush();
                    UserStatement(s);
                    EmitVars(s.Returning);
                    return;
                case ExecuteStatementStatement s:
                    T2Step(s);
                    if (hasT2)
                        EmitT2Flush();
                    UserStatement(s);
                    EmitVars(s.Into);
                    return;
                case CursorStatement s:
                    T2Step(s);
                    if (hasT2)
                        EmitT2Flush();
                    UserStatement(s);
                    EmitVars(s.Into);
                    return;
                default:
                    T2Step(statement);
                    if (hasT2)
                        EmitT2Flush();
                    UserStatement(statement);
                    return;
            }
        }

        // ---- triggers: NEW, OLD and the event ----

        private bool IsTrigger => _frame.Target.Kind == PsqlRoutineKind.Trigger;

        private bool IsDdlTrigger => _frame.Target.IsDdlTrigger;

        private static string BuildDdlContextCase(string keyExpr)
        {
            var cases = string.Join(" ", DebugTarget.DdlContextKeys.Select(k => $"when '{k}' then :{Quote("DDL." + k)}"));
            return $"(case upper({keyExpr}) {cases} else null end)";
        }

        // User text into the block. Applies trigger NEW/OLD/INSERTING rewrites, DDL_TRIGGER context rewrites, and any
        // span rewrites (T2 clone names, package sibling qualifications) in a single sorted, non-overlapping pass.
        private void User(TextSpan span)
        {
            var rewrites = new List<SpanRewrite>();
            if (_currentRewrites.Count > 0)
            {
                foreach (var r in _currentRewrites)
                {
                    if (r.Start >= span.Start && r.End <= span.End)
                        rewrites.Add(r);
                }
            }

            if (IsTrigger)
            {
                var tokens = Source.CodeTokens.Where(t => t.Start >= span.Start && t.End <= span.End).ToList();
                var emulated = _frame.Target.TriggerEvent ?? _plan.Entry.TriggerEvent;
                for (var i = 0; i < tokens.Count; i++)
                {
                    if (i > 0 && IsDot(tokens[i - 1]))
                        continue;
                    var word = WordOf(tokens[i]);
                    var start = tokens[i].Start;
                    var end = tokens[i].End;
                    if (IsDdlTrigger && word == "RDB$GET_CONTEXT" && i + 1 < tokens.Count
                        && tokens[i + 1].Kind == SqlTokenKind.Operator && Source.Text[tokens[i + 1].Start] == '(')
                    {
                        var depth = 0;
                        var close = -1;
                        var comma = -1;
                        for (var k = i + 1; k < tokens.Count; k++)
                        {
                            var ch = tokens[k].Kind == SqlTokenKind.Operator ? Source.Text[tokens[k].Start] : '\0';
                            if (ch == '(') depth++;
                            else if (ch == ')')
                            {
                                depth--;
                                if (depth == 0)
                                {
                                    close = k;
                                    break;
                                }
                            }
                            else if (ch == ',' && depth == 1 && comma < 0)
                            {
                                comma = k;
                            }
                        }
                        if (close > comma && comma > i + 2 && tokens[i + 2].Kind == SqlTokenKind.String
                            && string.Equals(Source.Text.Substring(tokens[i + 2].Start, tokens[i + 2].Length).Trim('\''), "DDL_TRIGGER", StringComparison.OrdinalIgnoreCase))
                        {
                            string replacement;
                            if (close == comma + 2 && tokens[comma + 1].Kind == SqlTokenKind.String)
                            {
                                var key = Source.Text.Substring(tokens[comma + 1].Start, tokens[comma + 1].Length).Trim('\'').ToUpperInvariant();
                                replacement = DebugTarget.DdlContextKeys.Contains(key, StringComparer.Ordinal)
                                    ? ":" + Quote($"DDL.{key}")
                                    : "cast(null as varchar(255))";
                            }
                            else
                            {
                                var keyExpr = Source.Text[tokens[comma + 1].Start..tokens[close - 1].End];
                                replacement = BuildDdlContextCase(keyExpr);
                            }
                            rewrites.Add(new SpanRewrite(start, tokens[close].End, replacement));
                            i = close;
                            continue;
                        }
                    }

                    if (word is "NEW" or "OLD" && i + 2 < tokens.Count && IsDot(tokens[i + 1]) && ColumnOf(tokens[i + 2]) is { } column)
                    {
                        var name = $"{word}.{column}";
                        if (Lookup(name) is null)
                            throw new InstrumentationException($"Line {Source.Lines.LineOf(start)}: {name} is not a column of the table.");
                        var replacement = (start == span.Start ? "" : ":") + Quote(name);
                        rewrites.Add(new SpanRewrite(start, tokens[i + 2].End, replacement));
                        i += 2;
                    }
                    else if (word is "INSERTING" or "UPDATING" or "DELETING")
                    {
                        var replacement = (word == "INSERTING" && emulated == "INSERT" || word == "UPDATING" && emulated == "UPDATE" || word == "DELETING" && emulated == "DELETE")
                            ? "true" : "false";
                        rewrites.Add(new SpanRewrite(start, end, replacement));
                    }
                }
            }

            if (rewrites.Count == 0)
            {
                _c.User(Source, span);
                return;
            }

            rewrites.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.End.CompareTo(a.End));
            var at = span.Start;
            foreach (var r in rewrites)
            {
                if (r.Start < at)
                    continue;
                if (r.Start > at)
                    _c.User(Source, new TextSpan(at, r.Start));
                _c.Append(r.Replacement);
                at = r.End;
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

        private void EmitFor(ForStatement s, bool hasT2)
        {
            Step(s);
            if (hasT2)
                _c.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}BD', cast({Depth} as varchar(16)));");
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
            if (hasT2)
                EmitDrain();
            EmitVars(s.Into);
            EmitStatement(s.Body);
            _c.Line("end");
            if (hasT2)
                EmitDrain();
        }

        // A call whose callee is a frame: the call runs the clone, and the rows the clone gives pass through to the client.
        private void EmitRelay(PsqlStatement statement, Call call, Relay relay)
        {
            var key = CalleeInfo.KeyOf(call.Kind, relay.Callee.Target.Package, call.Name);
            var callee = _frameByKey[key];
            var outputs = relay.Callee.Target.Outputs;
            var trace = $"{_p}K, {_p}D, {_p}S, {_p}V, {_p}T, {_p}B, {_p}N, {_p}L";
            var temps = outputs.Select(_ => $"{_p}R{_temps++}").ToList();

            Step(statement);
            _c.Line("begin");
            for (var i = 0; i < outputs.Count; i++)
                _variables.Line($"declare variable {temps[i]} {outputs[i].DataType};");

            // Pre-evaluate any relay argument that contains a T2 call so recorded events stay in chronological order.
            _currentRewrites = RewritesFor(statement);
            var argExprs = new List<TextSpan?>(call.Arguments.Count);
            var preArgVars = new List<string?>(call.Arguments.Count);
            for (var i = 0; i < call.Arguments.Count; i++)
            {
                var arg = call.Arguments[i];
                var argHasT2 = _t2RewritesByStatement.TryGetValue(statement, out var t2List)
                    && t2List.Any(r => r.Start >= arg.Start && r.End <= arg.End);
                // Function relay arguments come from PSQL expressions where bare variable names have no leading ':';
                // evaluate them into a temp first so SELECT ... FROM FS$P<id>(..., :FS$A) never treats them as columns.
                if (argHasT2 || call.Kind == PsqlRoutineKind.Function)
                {
                    var tempArg = $"{_p}A{_temps++}";
                    _variables.Line($"declare variable {tempArg} {relay.Callee.Target.Inputs[i].DataType};");
                    if (argHasT2)
                        _c.Line($"{_p}CD = rdb$set_context('USER_TRANSACTION', '{_p}BD', cast({Depth} as varchar(16)));");
                    _c.Append($"{tempArg} = ");
                    User(arg);
                    _c.Append(";\n");
                    if (argHasT2)
                        EmitDrain();
                    argExprs.Add(null);
                    preArgVars.Add($":{tempArg}");
                }
                else
                {
                    argExprs.Add(arg);
                    preArgVars.Add(null);
                }
            }

            if (call.Select is not null && ((ForStatement)statement).Label is { } label)
                _c.Line(Label(label));
            var outCols = call.Kind == PsqlRoutineKind.Function
                ? $", {_p}RES"
                : string.Concat(outputs.Select(o => ", " + Quote(o.Name)));
            _c.Append($"for select {trace}{outCols} from {CloneName(callee)}({DepthPlusOne}");
            for (var i = 0; i < call.Arguments.Count; i++)
            {
                _c.Append(", ");
                if (preArgVars[i] is { } preVar)
                    _c.Append(preVar);
                else
                    User(argExprs[i]!.Value);
            }

            _c.Line($") into :{trace.Replace(", ", ", :")}{string.Concat(temps.Select(t => ", :" + t))} do");

            if (call.Select is null)
            {
                _c.Line($"if ({_p}K = 9) then\nbegin");
                if (call.IsReturn)
                {
                    _c.Line($"{_p}RES = {temps[0]};");
                }
                else
                {
                    for (var i = 0; i < call.Targets.Count; i++)
                        _c.Line($"{Quote(call.Targets[i].Name)} = {temps[i]};");
                }
                _c.Line("end\nelse suspend;");
                _c.Line($"{_p}D = {Depth};");
                _c.Line("end");
                if (call.IsReturn)
                {
                    EmitOutputs();
                    _c.Line($"{_p}K = 10; {_p}S = {_table.IdOf(statement)}; suspend;");
                    _c.Line(_frame.Id == 0 ? "exit;" : $"leave {Body};");
                }
                else
                {
                    EmitVars(call.Targets);
                }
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
