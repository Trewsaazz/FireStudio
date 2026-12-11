namespace FireStudio.App.Features.SqlEditor;

public enum StatementMarkKind
{
    Running,
    Succeeded,
    Failed,
    Skipped,
}

public enum ScriptMarkAction
{
    ClearAll,
    ClearFrom,
    Mark,
}

public sealed record ScriptStatementMarkEventArgs(
    ScriptMarkAction Action,
    int Offset = 0,
    StatementMarkKind Kind = StatementMarkKind.Succeeded,
    string? Message = null);

public sealed record PauseEditRange(int Start, int Length);
