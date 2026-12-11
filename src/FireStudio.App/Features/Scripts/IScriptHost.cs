using System.IO;

namespace FireStudio.App.Features.Scripts;

// What the user decides when a statement fails and the run is paused.
public abstract record ErrorDecision
{
    private ErrorDecision() { }

    // Run this text in the failed statement's place.
    public sealed record Retry(string Text) : ErrorDecision;

    // Leave the statement out and go on.
    public sealed record Skip : ErrorDecision;

    // As Skip, and skip later failures too, without asking.
    public sealed record SkipAll : ErrorDecision;

    // End the run.
    public sealed record Stop : ErrorDecision;
}

// What to do with a transaction left open at the end of a run.
public enum EndChoice { Commit, Rollback, LeaveOpen }

// What to do about a script whose DML uses tables it makes itself, in one transaction.
public enum OneTransactionChoice { RunAnyway, UseIsqlCompatible, Cancel }

// A CONNECT in a script. Current is the database the script was on (its settings are the defaults for
// what the script leaves out); Charset is what SET NAMES chose.
public sealed record ScriptConnectRequest(
    DatabaseLocation Location, string? User, string? Password, string? Role, string Charset, IScriptConnection? Current);

// A CREATE DATABASE in a script.
public sealed record ScriptCreateRequest(
    DatabaseLocation Location, string? User, string? Password, string? Role, int PageSize, string? DefaultCharset, string Charset,
    IScriptConnection? Current);

// What the runner needs from whoever shows it: questions, databases, files and reports. The runner
// calls it on the context RunAsync was called from (for the SQL editor, the UI thread). A question
// may throw OperationCanceledException: the run is then stopped.
public interface IScriptHost
{
    // On a production database, before the run: true to go ahead.
    Task<bool> ConfirmProductionRunAsync(IScriptConnection connection, ScriptAnalysis analysis, CancellationToken cancellationToken);

    // On a production database, before a commit the script asks for: true to commit.
    Task<bool> ConfirmProductionCommitAsync(IScriptConnection connection, CancellationToken cancellationToken);

    Task<OneTransactionChoice> ConfirmOneTransactionAsync(IReadOnlyList<DmlOnNewObject> risks, CancellationToken cancellationToken);

    // The run is paused on a failure: what to do. failure.Error and failure.Message say what went wrong.
    Task<ErrorDecision> DecideOnErrorAsync(ScriptLogEntry failure, CancellationToken cancellationToken);

    // A transaction is open at the end (or before a CONNECT, CREATE DATABASE or DROP DATABASE): what
    // to do with it, or null to leave it as it is. allowLeaveOpen is false before a move to another
    // database, where the transaction cannot stay behind.
    Task<EndChoice?> ChooseAtEndAsync(IScriptConnection connection, int failures, bool allowLeaveOpen, CancellationToken cancellationToken);

    // CONNECT: asks first, then connects; null when the user declined. Throws CoreException when
    // Firebird refuses.
    Task<IScriptConnection?> ConnectAsync(ScriptConnectRequest request, CancellationToken cancellationToken);

    // CREATE DATABASE: asks first, then creates and connects; null when declined. Throws CoreException.
    Task<IScriptConnection?> CreateDatabaseAsync(ScriptCreateRequest request, CancellationToken cancellationToken);

    // DROP DATABASE: asks for the name to be typed, then drops; false when declined. Throws CoreException.
    Task<bool> DropDatabaseAsync(IScriptConnection connection, CancellationToken cancellationToken);

    // Opens a script file for INPUT or a file run. Throws IOException (or UnauthorizedAccessException).
    Task<TextReader> OpenInputAsync(string fullPath, CancellationToken cancellationToken);

    // Null when replacement was declined. The runner owns and closes the writer.
    Task<TextWriter?> OpenOutputAsync(string fullPath, CancellationToken cancellationToken);

    Task<TextWriter> ResumeOutputAsync(ScriptOutputCheckpoint checkpoint, CancellationToken cancellationToken) =>
        Task.FromException<TextWriter>(new IOException(checkpoint.Path));

    // Called immediately before a statement runs (ordinal is 1-based; the same statement may start
    // again after Pause -> Retry). Default is a no-op for hosts that do not track live starts.
    void OnStatementStarting(int ordinal, ScriptStatement statement) { }

    // Reports, in order, as the run goes.
    void OnStatement(ScriptLogEntry entry);

    void OnResult(ScriptResultSet result);

    void OnProgress(ScriptProgress progress);
}
