using FireStudio.Bridge;

namespace FireStudio.App.Features.Scripts;

// How a statement ended.
public enum ScriptEntryStatus
{
    Succeeded,
    Failed,
    Ignored,   // A harmless error (DROP of something that is not there): not counted as a failure.
    Skipped,   // Failed, and the user chose to skip it: counted as a failure.
    Noted,     // A client command that was not carried out (display settings, SHOW, OUTPUT, a COMMIT with nothing open).
    Refused,   // A command FireStudio never carries out (SHELL, EDIT, HELP, DROP DATABASE on production).
    Declined,  // The user said no to a question the statement asked (a production commit, CONNECT ...).
    Cancelled, // The run was stopped while it ran.
}

// What a statement did, when it succeeded.
public enum ScriptEntryOutcome
{
    None,
    Rows,
    Affected,
    Executed,
    Committed,
    RolledBack,
    TransactionStarted,
    NothingToEnd, // COMMIT or ROLLBACK with no transaction open (auto-commit already ended each statement).
    Command,      // An isql command carried out (SET AUTODDL, INPUT, CONNECT ...).
}

// One line of a script's log. Ordinal counts every entry of the run, INPUT files included, from 1.
// Statement is null for the runner's own commits (COMMIT EVERY). Count is the rows read or
// affected. Message is Firebird's message, or the engine's note or reason. Error is Firebird's error
// (null for failures the engine decided itself: refusals, unsupported options, files that cannot be
// opened); ErrorOffset is where in the source Firebird's "line x, column y" points.
public sealed record ScriptLogEntry(
    int Ordinal,
    ScriptStatement? Statement,
    ScriptCommand? Command,
    ScriptEntryStatus Status,
    ScriptEntryOutcome Outcome,
    long? Count,
    ResultStatementType? StatementType,
    TimeSpan Elapsed,
    string? Message,
    CoreException? Error,
    long? ErrorOffset);

// A query's rows kept from a run, by the order the queries ran in.
public sealed record ScriptResultSet(int Ordinal, ScriptStatement Statement, QueryResultData Data);

// How far a run is: statements done and failed, out of Total when it is known (counted before the
// run), the time so far, and the file and line it is at.
public sealed record ScriptProgress(int Done, int Failed, int? Total, TimeSpan Elapsed, string? File, int Line)
{
    public long? RootBytesConsumed { get; init; }
}

// One source being read when a run stopped: its file (null for editor text), where the statement to
// run next begins, its line and column, and the terminator in force there.
public sealed record ScriptFrame(string? File, long Offset, int Line, int Column, string Terminator);

// Where to start a run again: one frame per source, outermost first (the top source, then each
// INPUT file open at that point).
internal sealed record ScriptResumeSettings(ScriptMode Mode, bool AutoDdl, ScriptOnError OnError,
    bool SkipAll, int MaxRows, string? Charset, int ChangesSinceCommit);

public sealed record ScriptOutputCheckpoint(string Path, long Length, string Digest);

internal interface IScriptOutputCheckpointSource
{
    Task<ScriptOutputCheckpoint> CheckpointAsync(CancellationToken token);
}

public sealed record ScriptPosition(IReadOnlyList<ScriptFrame> Frames)
{
    internal ScriptResumeSettings? Settings { get; init; }
    internal ScriptOutputCheckpoint? Output { get; init; }
}
