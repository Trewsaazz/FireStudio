using FireStudio.App.Connections;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Scripts;

// Where a script run is right now.
public enum ScriptRunState
{
    Idle,
    Running,
    Paused,
    Finished,
}

// How a script run ended.
public enum ScriptRunEnd
{
    Completed,
    Stopped,   // Stopped by an error (OnError.Stop) or a Stop decision from the host.
    Cancelled, // Cancelled by token or a declined prompt during the run.
    Declined,  // Declined before the first statement ran (production confirmation or one-transaction warning).
    Exited,    // Ended by EXIT or QUIT.
}

// What happened to the script's open transaction at the end of the run.
public enum ScriptEndAction
{
    None,
    Committed,
    RolledBack,
    LeftOpen,
    Unknown,
}

// What a completed, stopped, cancelled or declined run produced.
public sealed record ScriptRunOutcome(
    ScriptRunEnd End,
    int Completed,
    int Failed,
    int Total,
    ScriptLogEntry? FirstFailure,
    ScriptLogEntry? LastEntry,
    QueryResultData? LastRows,
    IQueryCursor? OpenCursor,
    ScriptPosition? ContinueAt,
    IScriptConnection? Connection,
    ScriptEndAction EndAction,
    bool DdlCommittedOnItsOwn,
    int SuccessesNotKept,
    TimeSpan Elapsed);
