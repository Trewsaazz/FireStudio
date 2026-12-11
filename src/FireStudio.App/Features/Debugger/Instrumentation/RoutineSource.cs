using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Debugger.Instrumentation;

// Loads what the generator needs to know about the database: the procedures a routine calls (and they call, however
// deep: Firebird 3 cannot clone the deeper ones, but the trace names them), parsed, and the type of every declaration in all of them. A callee FireStudio cannot read or
// debug is kept with its reason, so the trace can say "called X (not instrumented: ...)".
public sealed class RoutineSource(IDatabaseSession session)
{
    // More clones than this make a block too big for Firebird (plan section 15); the rest run for real.
    public const int MaxCallees = 40;

    private readonly TypeResolver _types = new(session);

    public async Task<InstrumentationPlan> PrepareAsync(DebugTarget entry, CancellationToken cancellationToken = default)
    {
        var routine = PsqlParser.ParseBody(entry.Body, entry.Kind);
        var callees = new Dictionary<string, CalleeInfo>(StringComparer.Ordinal);
        await LoadCalleesAsync(routine, callees, cancellationToken);

        var types = new Dictionary<string, ResolvedType>(StringComparer.OrdinalIgnoreCase);
        var declared = PsqlInstrumenter.RequiredTypes(entry, routine)
            .Concat(callees.Values.Where(c => c.Routine is not null).SelectMany(c => PsqlInstrumenter.RequiredTypes(c.Target, c.Routine!)));
        foreach (var type in declared.Distinct(StringComparer.OrdinalIgnoreCase))
            types[type] = await _types.ResolveAsync(type, cancellationToken);
        return new InstrumentationPlan(entry, routine, callees, types);
    }

    private async Task LoadCalleesAsync(PsqlRoutine routine, Dictionary<string, CalleeInfo> callees, CancellationToken cancellationToken)
    {
        foreach (var statement in PsqlInstrumenter.AllStatements(routine))
        {
            if (PsqlInstrumenter.CalledProcedure(statement, routine.Source) is not { } name || callees.ContainsKey(name))
                continue;

            var info = await LoadAsync(name, callees.Values.Count(c => c.NotInstrumented != CalleeInfo.NotAProcedure) >= MaxCallees, cancellationToken);
            callees[name] = info;
            if (info.Routine is not null)
                await LoadCalleesAsync(info.Routine, callees, cancellationToken);
        }
    }

    private async Task<CalleeInfo> LoadAsync(string name, bool tooMany, CancellationToken cancellationToken)
    {
        ProcedureDefinition definition;
        try
        {
            definition = await session.DescribeProcedureAsync(name, cancellationToken);
        }
        catch (CoreException)
        {
            return new CalleeInfo(new DebugTarget(PsqlRoutineKind.Procedure, name, [], [], string.Empty), null, CalleeInfo.NotAProcedure, false);
        }

        var target = DebugTarget.FromProcedure(definition);
        if (tooMany)
            return new CalleeInfo(target, null, $"the block already holds {MaxCallees} callees", false);
        if (!string.IsNullOrEmpty(definition.EngineName))
            return new CalleeInfo(target, null, "an external routine has no PSQL body", false);

        PsqlRoutine parsed;
        try
        {
            parsed = PsqlParser.ParseBody(target.Body, PsqlRoutineKind.Procedure);
        }
        catch (PsqlSyntaxException ex)
        {
            return new CalleeInfo(target, null, ex.Message, false);
        }

        // A sub-routine of the callee may use its variables, and cloning would take them out of scope.
        if (parsed.SubRoutines.Any())
            return new CalleeInfo(target, null, "it declares sub-routines", false);
        var selectable = PsqlInstrumenter.AllStatements(parsed).OfType<SimpleStatement>().Any(s => s.SimpleKind == StatementKind.Suspend);
        return new CalleeInfo(target, parsed, null, selectable);
    }
}
