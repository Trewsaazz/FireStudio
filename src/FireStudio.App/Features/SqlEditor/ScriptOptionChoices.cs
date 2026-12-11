using System.Text.Json.Serialization;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SqlEditor;

// Shared choice lists for script options in both Preferences and the SQL editor's options flyout.
public static class ScriptOptionChoices
{
    public static IReadOnlyList<Choice<ScriptMode>> Modes { get; } =
    [
        new(ScriptMode.IsqlCompatible, Strings.Script_ModeIsql),
        new(ScriptMode.OneTransaction, Strings.Script_ModeOneTransaction),
        new(ScriptMode.EachStatement, Strings.Script_ModeEachStatement),
    ];

    public static IReadOnlyList<Choice<ScriptOnError>> OnErrors { get; } =
    [
        new(ScriptOnError.Pause, Strings.Script_OnErrorPause),
        new(ScriptOnError.Stop, Strings.Script_OnErrorStop),
        new(ScriptOnError.Continue, Strings.Script_OnErrorContinue),
    ];

    public static IReadOnlyList<Choice<ScriptAtEnd>> AtEnds { get; } =
    [
        new(ScriptAtEnd.CommitIfNoErrors, Strings.Script_AtEndCommitIfNoErrors),
        new(ScriptAtEnd.Ask, Strings.Script_AtEndAsk),
        new(ScriptAtEnd.LeaveOpen, Strings.Script_AtEndLeaveOpen),
    ];

    public static IReadOnlyList<Choice<TransactionIsolation>> Isolations { get; } =
    [
        new(TransactionIsolation.Snapshot, Strings.SqlEditor_IsolationSnapshot),
        new(TransactionIsolation.ReadCommitted, Strings.SqlEditor_IsolationReadCommitted),
        new(TransactionIsolation.SnapshotTableStability, Strings.SqlEditor_IsolationStable),
    ];

    public static string ShortModeLabel(ScriptMode mode) => mode switch
    {
        ScriptMode.IsqlCompatible => Strings.Script_ModeShortIsql,
        ScriptMode.OneTransaction => Strings.Script_ModeShortOneTx,
        ScriptMode.EachStatement => Strings.Script_ModeShortEach,
        _ => Strings.Script_ModeShortIsql,
    };
}

// Per-tab script options stored in session.json when customized away from Preferences defaults.
public sealed record ScriptTabOptions
{
    [JsonConverter(typeof(JsonStringEnumConverter<ScriptMode>))]
    public ScriptMode Mode { get; init; } = ScriptMode.IsqlCompatible;

    [JsonConverter(typeof(JsonStringEnumConverter<ScriptOnError>))]
    public ScriptOnError OnError { get; init; } = ScriptOnError.Pause;

    public bool IgnoreHarmlessErrors { get; init; } = true;

    [JsonConverter(typeof(JsonStringEnumConverter<ScriptAtEnd>))]
    public ScriptAtEnd AtEnd { get; init; } = ScriptAtEnd.CommitIfNoErrors;

    public int CommitEvery { get; init; }

    [JsonConverter(typeof(JsonStringEnumConverter<TransactionIsolation>))]
    public TransactionIsolation Isolation { get; init; } = TransactionIsolation.Snapshot;

    public int RowsPerResult { get; init; } = AppSettings.DefaultRowsPerResult;

    public ScriptTabOptions Normalized() => this with
    {
        CommitEvery = Math.Clamp(CommitEvery, 0, AppSettings.MaxCommitEvery),
        RowsPerResult = Math.Clamp(RowsPerResult, AppSettings.MinRowsPerResult, AppSettings.MaxRowsPerResult),
    };

    public static ScriptTabOptions From(ScriptOptions options) => new()
    {
        Mode = options.Mode,
        OnError = options.OnError,
        IgnoreHarmlessErrors = options.IgnoreHarmlessErrors,
        AtEnd = options.AtEnd,
        CommitEvery = options.CommitEvery,
        Isolation = options.Isolation,
        RowsPerResult = options.RowsPerResult,
    };

    public ScriptOptions ToScriptOptions()
    {
        var normalized = Normalized();
        return new ScriptOptions
        {
            Mode = normalized.Mode,
            OnError = normalized.OnError,
            IgnoreHarmlessErrors = normalized.IgnoreHarmlessErrors,
            AtEnd = normalized.AtEnd,
            CommitEvery = normalized.CommitEvery,
            Isolation = normalized.Isolation,
            RowsPerResult = normalized.RowsPerResult,
        };
    }
}
