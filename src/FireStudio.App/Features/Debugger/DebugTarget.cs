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
    string? TriggerEvent = null, IReadOnlyList<string>? TriggerEvents = null, string? Table = null)
{
    // A trigger as the form describes it. Columns are the table's (or view's) column names, in order; a database trigger
    // has none. Without an event the target takes the trigger's first (insert, update, delete).
    public static DebugTarget FromTrigger(TriggerDefinition definition, IEnumerable<string> columns, string? body = null, string? triggerEvent = null)
    {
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
            triggerEvent);
    }

    // The same from the parts an editor holds.
    public static DebugTarget FromTrigger(
        string name, string? table, bool before, IReadOnlyList<string> events, IEnumerable<string> columns, string body, string? triggerEvent = null)
    {
        var inputs = new List<DebugParameter>();
        foreach (var column in columns)
        {
            var type = $"TYPE OF COLUMN {Quoted(table!)}.{Quoted(column)}";
            inputs.Add(new DebugParameter($"OLD.{column}", type, false, null));
            inputs.Add(new DebugParameter($"NEW.{column}", type, false, null, Writable: before));
        }

        return new DebugTarget(PsqlRoutineKind.Trigger, name, inputs, [], body, triggerEvent ?? events.FirstOrDefault(), events, table);
    }

    private static string Quoted(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    public static DebugTarget FromProcedure(ProcedureDefinition definition, string? body = null) => new(
        PsqlRoutineKind.Procedure,
        definition.Name,
        [.. definition.Inputs.Select(p => new DebugParameter(p.Name, p.DataType, p.NotNull, p.DefaultValue))],
        [.. definition.Outputs.Select(p => new DebugParameter(p.Name, p.DataType, p.NotNull, null))],
        body ?? definition.Source ?? string.Empty);
}
