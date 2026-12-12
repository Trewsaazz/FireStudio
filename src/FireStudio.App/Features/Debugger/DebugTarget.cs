using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Debugger;

// What is debugged: a routine as the editor shows it (or as the database stores it). Body is the PSQL after AS.
// A trigger is debugged by emulated firing (plan 7.7): its NEW and OLD columns are inputs named "NEW.COL" and "OLD.COL"
// (the NEW ones Writable when a BEFORE trigger may assign them), TriggerEvents are the events it fires on and
// TriggerEvent the one this run emulates (INSERT, UPDATE or DELETE; null for a database trigger).
public sealed record DebugTarget(
    PsqlRoutineKind Kind, string Name, IReadOnlyList<DebugParameter> Inputs, IReadOnlyList<DebugParameter> Outputs, string Body,
    string? TriggerEvent = null, IReadOnlyList<string>? TriggerEvents = null, string? Table = null, string? Package = null,
    bool IsDdlTrigger = false, bool TriggerIsBefore = false, long TriggerPosition = 0, string? DdlEvents = null)
{
    public static readonly IReadOnlyList<string> DdlContextKeys =
        ["EVENT_TYPE", "OBJECT_TYPE", "DDL_EVENT", "OBJECT_NAME", "OLD_OBJECT_NAME", "NEW_OBJECT_NAME", "SQL_TEXT"];

    public string QualifiedName => string.IsNullOrEmpty(Package) ? Name : $"{Package}.{Name}";

    public string StoreKey => Kind switch
    {
        PsqlRoutineKind.Trigger => BreakpointStore.KeyOf("TRIGGER", Name),
        PsqlRoutineKind.Function => BreakpointStore.KeyOf("FUNCTION", Name, Package),
        _ => BreakpointStore.KeyOf("PROCEDURE", Name, Package),
    };
    // A trigger as the form describes it. Columns are the table's (or view's) column names, in order; a database trigger
    // has none. Without an event the target takes the trigger's first (insert, update, delete).
    public static DebugTarget FromTrigger(TriggerDefinition definition, IEnumerable<string> columns, string? body = null, string? triggerEvent = null)
    {
        if (definition.Kind == TriggerKind.Ddl)
            return FromDdlTrigger(definition.Name, definition.DdlEvents, body ?? definition.Source ?? string.Empty);

        var events = new List<string>();
        if (definition.Kind == TriggerKind.Dml)
        {
            if (definition.OnInsert)
                events.Add("INSERT");
            if (definition.OnUpdate)
                events.Add("UPDATE");
            if (definition.OnDelete)
                events.Add("DELETE");
        }

        return FromTrigger(definition.Name, definition.Table, definition.Timing == TriggerTiming.Before, events, columns, body ?? definition.Source ?? string.Empty,
            triggerEvent, definition.Position);
    }

    // The same from the parts an editor holds.
    public static DebugTarget FromTrigger(
        string name, string? table, bool before, IReadOnlyList<string> events, IEnumerable<string> columns, string body,
        string? triggerEvent = null, long position = 0)
    {
        var inputs = new List<DebugParameter>();
        foreach (var column in columns)
        {
            var type = $"TYPE OF COLUMN {Quoted(table!)}.{Quoted(column)}";
            inputs.Add(new DebugParameter($"OLD.{column}", type, false, null));
            inputs.Add(new DebugParameter($"NEW.{column}", type, false, null, Writable: before));
        }

        return new DebugTarget(PsqlRoutineKind.Trigger, name, inputs, [], body, triggerEvent ?? events.FirstOrDefault(), events, table,
            TriggerIsBefore: before, TriggerPosition: position);
    }

    public static DebugTarget FromDdlTrigger(string name, string? ddlEvents, string body)
    {
        var inputs = DdlContextKeys
            .Select(key => new DebugParameter($"DDL.{key}", key == "SQL_TEXT" ? "VARCHAR(4000) CHARACTER SET UTF8" : "VARCHAR(255) CHARACTER SET UTF8", false, null))
            .ToList();
        return new DebugTarget(PsqlRoutineKind.Trigger, name, inputs, [], body, IsDdlTrigger: true, DdlEvents: ddlEvents);
    }

    // Extracts default EVENT_TYPE, OBJECT_TYPE, and DDL_EVENT from the first clause of a DDL trigger's event list.
    public static IReadOnlyDictionary<string, string> ParseDdlDefaults(string? ddlEvents)
    {
        var defaults = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(ddlEvents))
            return defaults;
        var first = ddlEvents.Split(" OR ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0]
            .Trim().ToUpperInvariant();
        if (first == "ANY DDL STATEMENT")
            return defaults;
        defaults["DDL_EVENT"] = first;
        var space = first.IndexOf(' ');
        if (space > 0)
        {
            defaults["EVENT_TYPE"] = first[..space];
            defaults["OBJECT_TYPE"] = first[(space + 1)..].Trim();
        }
        return defaults;
    }

    private static string Quoted(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    public static DebugTarget FromProcedure(ProcedureDefinition definition, string? body = null) => new(
        PsqlRoutineKind.Procedure,
        definition.Name,
        [.. definition.Inputs.Select(p => new DebugParameter(p.Name, p.DataType, p.NotNull, p.DefaultValue))],
        [.. definition.Outputs.Select(p => new DebugParameter(p.Name, p.DataType, p.NotNull, null))],
        body ?? definition.Source ?? string.Empty,
        Package: string.IsNullOrEmpty(definition.Package) ? null : definition.Package);

    public static DebugTarget FromFunction(FunctionDefinition definition, string? body = null) => new(
        PsqlRoutineKind.Function,
        definition.Name,
        [.. definition.Inputs.Select(p => new DebugParameter(p.Name, p.DataType, p.NotNull, string.IsNullOrEmpty(p.DefaultValue) ? null : p.DefaultValue))],
        [new DebugParameter("RESULT", definition.ReturnType, definition.ReturnNotNull, null)],
        body ?? definition.Source ?? string.Empty,
        Package: string.IsNullOrEmpty(definition.Package) ? null : definition.Package);
}
