using System.Globalization;
using System.Text.Json.Serialization;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Resources;

namespace FireStudio.App.Features.History;

public enum QueryOutcome
{
    Rows,      // Returned rows: Count is how many were read
    Affected,  // INSERT, UPDATE, DELETE, ...: Count is how many rows they changed
    Executed,  // DDL and other statements without a count, and COMMIT / ROLLBACK
    Failed,    // Error holds Firebird's message
    Cancelled, // Stopped by the user
}

// One statement the SQL editor ran (history.jsonl keeps one per line, passwords hidden).
public sealed record QueryHistoryEntry
{
    public DateTimeOffset At { get; init; }

    public required string Sql { get; init; }

    public required string DatabaseName { get; init; }

    public SqlEditorTarget? Target { get; init; }

    public long DurationMs { get; init; }

    [JsonConverter(typeof(JsonStringEnumConverter<QueryOutcome>))]
    public QueryOutcome Outcome { get; init; }

    public long? Count { get; init; }

    public string? Error { get; init; }

    // "12 rows · 4 ms", "Failed · 1.2 s", ...
    [JsonIgnore]
    public string Summary => string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_SummaryWithTime, Outcome switch
    {
        QueryOutcome.Rows => string.Format(CultureInfo.CurrentCulture, Count == 1 ? Strings.History_Row : Strings.History_Rows, Count ?? 0),
        QueryOutcome.Affected => string.Format(CultureInfo.CurrentCulture, Count == 1 ? Strings.History_RowAffected : Strings.History_RowsAffected, Count ?? 0),
        QueryOutcome.Failed => Strings.History_Failed,
        QueryOutcome.Cancelled => Strings.History_Cancelled,
        _ => Strings.History_Executed,
    }, SqlEditorViewModel.FormatElapsed(TimeSpan.FromMilliseconds(DurationMs)));

    [JsonIgnore]
    public bool IsFailed => Outcome == QueryOutcome.Failed;

    // The statement on one line, for the list (the full text shows in its tooltip).
    [JsonIgnore]
    public string OneLine
    {
        get
        {
            var flat = string.Join(' ', Sql.Split(LineBreaks, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            return flat.Length > 300 ? flat[..300] + "…" : flat;
        }
    }

    private static readonly char[] LineBreaks = ['\r', '\n', '\t'];

    [JsonIgnore]
    public string When => At.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
}
