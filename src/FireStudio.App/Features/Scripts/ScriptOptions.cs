using FireStudio.Bridge;

namespace FireStudio.App.Features.Scripts;

// How a script's statements share transactions.
public enum ScriptMode
{
    // isql's own way: the script runs in one transaction and DDL commits at once on its own
    // (AUTODDL ON, which SET AUTODDL OFF turns off).
    IsqlCompatible,

    // One transaction for everything, DDL included (AUTODDL OFF unless the script says SET AUTODDL ON).
    OneTransaction,

    // Every statement commits on its own, unless the script opens a transaction with SET TRANSACTION.
    EachStatement,
}

// What happens when a statement fails.
public enum ScriptOnError
{
    Pause,    // Ask what to do: retry with new text, skip, skip all, stop.
    Stop,     // End the run there.
    Continue, // Log it and go on.
}

// What happens to the script's open transaction at the end of the run (isql and one-transaction modes).
public enum ScriptAtEnd
{
    CommitIfNoErrors, // Commit when nothing failed; otherwise ask.
    Ask,              // Always ask.
    LeaveOpen,        // It stays open as the editor tab's transaction.
}

// What a run does, and where it stops. The defaults are the ones the SQL editor offers for a script.
public sealed record ScriptOptions
{
    public const int MaxInputDepth = 32;

    public ScriptMode Mode { get; init; } = ScriptMode.IsqlCompatible;

    public ScriptOnError OnError { get; init; } = ScriptOnError.Pause;

    // DROP (or ALTER TABLE ... DROP) of something that is not there does not count as an error.
    public bool IgnoreHarmlessErrors { get; init; } = true;

    public ScriptAtEnd AtEnd { get; init; } = ScriptAtEnd.CommitIfNoErrors;

    // Commit after this many statements that change data in the script's transaction; 0 is never.
    public int CommitEvery { get; init; }

    // The isolation of the script's transaction (isql's own default is snapshot).
    public TransactionIsolation Isolation { get; init; } = TransactionIsolation.Snapshot;

    // Rows kept of each query's result, and how many results are kept (the most recent ones).
    public int RowsPerResult { get; init; } = 1000;

    public int MaxResults { get; init; } = 20;

    // In one-transaction mode: warn before running a script whose DML uses a table it made itself.
    public bool WarnDmlOnNewObjects { get; init; } = true;

    // The log keeps every failure and skip, and this many successes; after that it only counts them.
    public int LogSuccessLimit { get; init; } = 50_000;

    // How often progress is reported, at most.
    public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(100);
}
