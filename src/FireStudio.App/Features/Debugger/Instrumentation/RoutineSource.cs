using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Debugger.Instrumentation;

// Loads what the generator needs to know about the database: the procedures and functions a routine calls (including
// packaged and private package routines), parsed, and the type of every declaration in all of them. A callee FireStudio
// cannot read or debug is kept with its reason, so the trace can say "called X (not instrumented: ...)".
public sealed class RoutineSource(IDatabaseSession session)
{
    // More clones than this make a block too big for Firebird (plan section 15); the rest run for real.
    public const int MaxCallees = 40;

    private readonly TypeResolver _types = new(session);
    private readonly Dictionary<string, (PackageDefinition Def, IReadOnlyDictionary<(PsqlRoutineKind Kind, string Name), string> Bodies)> _packages
        = new(StringComparer.Ordinal);
    private SchemaOutline? _outline;

    // Extracts each routine's body text (declarations + BEGIN ... END) from a package body so RoutineSource and
    // PsqlSourceDocumentViewModel share exact line numbers and DebugBody.
    public static IReadOnlyDictionary<(PsqlRoutineKind Kind, string Name), string> ExtractPackageBodies(PackageDefinition package)
    {
        var bodies = new Dictionary<(PsqlRoutineKind Kind, string Name), string>();
        if (string.IsNullOrWhiteSpace(package.BodySource))
            return bodies;

        PsqlCreate parsed;
        try
        {
            parsed = PsqlParser.ParseCreate($"create package body {PsqlInstrumenter.Quote(package.Name)} as\n{package.BodySource}");
        }
        catch (PsqlSyntaxException)
        {
            return bodies;
        }

        foreach (var r in parsed.Routines)
        {
            if (r.Body is null)
                continue;
            var start = r.Declarations.Count > 0 ? r.Declarations[0].Span.Start : r.Body.Span.Start;
            bodies[(r.Kind, r.Name)] = parsed.Source.Text[start..r.Body.Span.End];
        }
        return bodies;
    }

    public Task<InstrumentationPlan> PrepareAsync(DebugTarget entry, CancellationToken cancellationToken = default) =>
        PrepareAsync(entry, fireAllTriggers: false, cancellationToken);

    public async Task<InstrumentationPlan> PrepareAsync(DebugTarget entry, bool fireAllTriggers, CancellationToken cancellationToken = default)
    {
        var routine = PsqlParser.ParseBody(entry.Body, entry.Kind);
        var callees = new Dictionary<string, CalleeInfo>(StringComparer.Ordinal);
        try
        {
            _outline = await session.GetSchemaOutlineAsync(cancellationToken);
        }
        catch (CoreException)
        {
            _outline = null;
        }

        if (!string.IsNullOrEmpty(entry.Package))
            await GetPackageAsync(entry.Package, cancellationToken);

        IReadOnlyList<TriggerChainStep>? chain = null;
        if (fireAllTriggers && entry.Kind == PsqlRoutineKind.Trigger && !entry.IsDdlTrigger && !string.IsNullOrEmpty(entry.Table))
        {
            var loaded = await Triggers.TriggerFiringPlanner.LoadChainAsync(session, entry, cancellationToken);
            if (loaded.Count > 1)
            {
                chain = loaded;
                foreach (var step in chain.Where(s => s.Routine is not null))
                    await LoadCalleesAsync(step.Target, step.Routine!, callees, cancellationToken);
            }
        }

        if (chain is null)
            await LoadCalleesAsync(entry, routine, callees, cancellationToken);

        var types = new Dictionary<string, ResolvedType>(StringComparer.OrdinalIgnoreCase);
        var declared = PsqlInstrumenter.RequiredTypes(entry, routine)
            .Concat(chain is null ? [] : chain.Where(s => s.Routine is not null).SelectMany(s => PsqlInstrumenter.RequiredTypes(s.Target, s.Routine!)))
            .Concat(callees.Values.Where(c => c.Routine is not null).SelectMany(c => PsqlInstrumenter.RequiredTypes(c.Target, c.Routine!)));
        foreach (var type in declared.Distinct(StringComparer.OrdinalIgnoreCase))
            types[type] = await _types.ResolveAsync(type, cancellationToken);
        return new InstrumentationPlan(entry, routine, callees, types, chain);
    }

    private async Task<(PackageDefinition Def, IReadOnlyDictionary<(PsqlRoutineKind Kind, string Name), string> Bodies)?> GetPackageAsync(
        string packageName, CancellationToken cancellationToken)
    {
        if (_packages.TryGetValue(packageName, out var cached))
            return cached;
        try
        {
            var def = await session.DescribePackageAsync(packageName, cancellationToken);
            var entry = (def, ExtractPackageBodies(def));
            _packages[packageName] = entry;
            return entry;
        }
        catch (Exception ex) when (ex is CoreException or NotSupportedException)
        {
            return null;
        }
    }

    private async Task LoadCalleesAsync(DebugTarget caller, PsqlRoutine routine, Dictionary<string, CalleeInfo> callees, CancellationToken cancellationToken)
    {
        var subNames = routine.SubRoutines.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        var callerPkg = string.IsNullOrEmpty(caller.Package) ? null : caller.Package;

        foreach (var statement in PsqlInstrumenter.AllStatements(routine))
        {
            if (PsqlInstrumenter.CalledProcedureRef(statement, routine.Source) is { } procRef)
            {
                var (pkg, name) = await ResolveProcedurePackageAsync(callerPkg, procRef.Package, procRef.Name, cancellationToken);
                var key = CalleeInfo.KeyOf(PsqlRoutineKind.Procedure, pkg, name);
                if (!callees.ContainsKey(key))
                {
                    var tooMany = callees.Values.Count(c => c.NotInstrumented != CalleeInfo.NotAProcedure) >= MaxCallees;
                    var info = await LoadProcedureAsync(pkg, name, tooMany, cancellationToken);
                    callees[key] = info;
                    if (info.Routine is not null)
                        await LoadCalleesAsync(info.Target, info.Routine, callees, cancellationToken);
                }
            }

            foreach (var call in FunctionCallSites(statement, routine.Source, subNames))
            {
                var resolvedPkg = await ResolveFunctionPackageAsync(callerPkg, call.Qualifier, call.Name, cancellationToken);
                if (resolvedPkg is { Exists: false })
                    continue;

                var key = CalleeInfo.KeyOf(PsqlRoutineKind.Function, resolvedPkg.Package, call.Name);
                if (callees.ContainsKey(key))
                    continue;

                var tooMany = callees.Values.Count(c => c.NotInstrumented != CalleeInfo.NotAProcedure) >= MaxCallees;
                var info = await LoadFunctionAsync(resolvedPkg.Package, call.Name, tooMany, cancellationToken);
                callees[key] = info;
                if (info.Routine is not null)
                    await LoadCalleesAsync(info.Target, info.Routine, callees, cancellationToken);
            }
        }
    }

    private async Task<(string? Package, string Name)> ResolveProcedurePackageAsync(
        string? callerPkg, string? writtenPkg, string name, CancellationToken cancellationToken)
    {
        if (writtenPkg is not null)
            return (writtenPkg, name);
        if (callerPkg is not null && await GetPackageAsync(callerPkg, cancellationToken) is { } pkg
            && pkg.Def.Routines.Any(r => r.Kind == OutlineRoutineKind.Procedure && r.Name == name))
            return (callerPkg, name);
        return (null, name);
    }

    private readonly record struct ResolvedFunction(bool Exists, string? Package);

    private async Task<ResolvedFunction> ResolveFunctionPackageAsync(
        string? callerPkg, string? qualifier, string name, CancellationToken cancellationToken)
    {
        if (callerPkg is not null && (qualifier is null || qualifier == callerPkg)
            && await GetPackageAsync(callerPkg, cancellationToken) is { } pkg
            && pkg.Def.Routines.Any(r => r.Kind == OutlineRoutineKind.Function && r.Name == name))
            return new ResolvedFunction(true, callerPkg);

        if (_outline is not null)
        {
            var expectedPkg = qualifier ?? string.Empty;
            var match = _outline.Routines.Any(r =>
                r.Kind == OutlineRoutineKind.Function && r.Package == expectedPkg && r.Name == name);
            return new ResolvedFunction(match, qualifier);
        }

        return new ResolvedFunction(false, null);
    }

    private static IEnumerable<CallSite> FunctionCallSites(PsqlStatement statement, PsqlSource source, HashSet<string> subNames)
    {
        if (statement is BlockStatement)
            return [];

        IEnumerable<TextSpan> spans = statement switch
        {
            IfStatement s => [s.Condition],
            WhileStatement s => [s.Condition],
            ForStatement s => [s.Sql],
            AutonomousStatement => [],
            ExecuteProcedureStatement s => s.Arguments,
            AssignStatement s => [s.Value],
            SimpleStatement { SimpleKind: StatementKind.Return } s when s.Args.Length > 0 => [s.Args],
            _ => [statement.Span],
        };

        var result = new List<CallSite>();
        var selectProc = statement is ForStatement { IsExecuteStatement: false, CursorName: null } f
            ? PsqlExpressions.SelectFromProcedure(source, f.Sql)
            : null;

        foreach (var span in spans)
        {
            if (span.Length <= 0)
                continue;
            foreach (var call in PsqlExpressions.FindCalls(source, span))
            {
                if (call.Qualifier is null && subNames.Contains(call.Name))
                    continue;
                if (selectProc is not null && call.Name == selectProc.Procedure && call.Qualifier == selectProc.Package
                    && !selectProc.Arguments.Any(a => call.Span.Start >= a.Start && call.Span.End <= a.End))
                    continue;
                result.Add(call);
            }
        }
        return result;
    }

    private async Task<CalleeInfo> LoadProcedureAsync(string? package, string name, bool tooMany, CancellationToken cancellationToken)
    {
        ProcedureDefinition definition;
        try
        {
            definition = await session.DescribeProcedureAsync(name, package, cancellationToken);
        }
        catch (CoreException)
        {
            return new CalleeInfo(new DebugTarget(PsqlRoutineKind.Procedure, name, [], [], string.Empty, Package: package), null, CalleeInfo.NotAProcedure, false);
        }

        string? body = null;
        var isPrivate = false;
        if (!string.IsNullOrEmpty(package) && await GetPackageAsync(package, cancellationToken) is { } pkg)
        {
            isPrivate = pkg.Def.Routines.Any(r => r.Kind == OutlineRoutineKind.Procedure && r.Name == name && r.IsPrivate);
            pkg.Bodies.TryGetValue((PsqlRoutineKind.Procedure, name), out body);
        }

        var target = DebugTarget.FromProcedure(definition, body);
        if (tooMany)
            return new CalleeInfo(target, null, $"the block already holds {MaxCallees} callees", false, isPrivate);
        if (!string.IsNullOrEmpty(definition.EngineName))
            return new CalleeInfo(target, null, "an external routine has no PSQL body", false, isPrivate);

        PsqlRoutine parsed;
        try
        {
            parsed = PsqlParser.ParseBody(target.Body, PsqlRoutineKind.Procedure);
        }
        catch (PsqlSyntaxException ex)
        {
            return new CalleeInfo(target, null, ex.Message, false, isPrivate);
        }

        // A sub-routine of the callee may use its variables, and cloning would take them out of scope.
        if (parsed.SubRoutines.Any())
            return new CalleeInfo(target, null, "it declares sub-routines", false, isPrivate);
        var selectable = PsqlInstrumenter.AllStatements(parsed).OfType<SimpleStatement>().Any(s => s.SimpleKind == StatementKind.Suspend);
        return new CalleeInfo(target, parsed, null, selectable, isPrivate);
    }

    private async Task<CalleeInfo> LoadFunctionAsync(string? package, string name, bool tooMany, CancellationToken cancellationToken)
    {
        FunctionDefinition definition;
        try
        {
            definition = await session.DescribeFunctionAsync(name, package, cancellationToken);
        }
        catch (Exception ex) when (ex is CoreException or NotSupportedException)
        {
            return new CalleeInfo(new DebugTarget(PsqlRoutineKind.Function, name, [], [], string.Empty, Package: package), null, CalleeInfo.NotAProcedure, false);
        }

        string? body = null;
        var isPrivate = false;
        if (!string.IsNullOrEmpty(package) && await GetPackageAsync(package, cancellationToken) is { } pkg)
        {
            isPrivate = pkg.Def.Routines.Any(r => r.Kind == OutlineRoutineKind.Function && r.Name == name && r.IsPrivate);
            pkg.Bodies.TryGetValue((PsqlRoutineKind.Function, name), out body);
        }

        var target = DebugTarget.FromFunction(definition, body);
        if (tooMany)
            return new CalleeInfo(target, null, $"the block already holds {MaxCallees} callees", false, isPrivate);
        if (definition.Legacy)
            return new CalleeInfo(target, null, "a legacy UDF has no PSQL body", false, isPrivate);
        if (!string.IsNullOrEmpty(definition.EngineName))
            return new CalleeInfo(target, null, "an external function has no PSQL body", false, isPrivate);

        PsqlRoutine parsed;
        try
        {
            parsed = PsqlParser.ParseBody(target.Body, PsqlRoutineKind.Function);
        }
        catch (PsqlSyntaxException ex)
        {
            return new CalleeInfo(target, null, ex.Message, false, isPrivate);
        }

        if (parsed.SubRoutines.Any())
            return new CalleeInfo(target, null, "it declares sub-routines", false, isPrivate);
        return new CalleeInfo(target, parsed, null, false, isPrivate);
    }
}
