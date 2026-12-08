using FireStudio.Bridge;

namespace FireStudio.App.Features.Scripts;

// What one statement of a script is: SQL for Firebird, or one of isql's own commands, which the
// runner carries out, notes or refuses itself instead of sending it to Firebird.
public abstract record ScriptCommand
{
    private ScriptCommand() { }

    // Sent to Firebird.
    public sealed record Sql : ScriptCommand;

    // SET TERM x. The reader applies it as it reads; Classify reports it for completeness.
    public sealed record SetTerm(string Terminator) : ScriptCommand;

    // COMMIT [WORK] [RETAIN].
    public sealed record Commit(bool Retain) : ScriptCommand;

    // ROLLBACK [WORK] [RETAIN] (not ROLLBACK TO SAVEPOINT, which is Sql).
    public sealed record Rollback(bool Retain) : ScriptCommand;

    // SET TRANSACTION with its isolation, and the options FireStudio cannot honour (as written,
    // upper case); empty when every option is honoured.
    public sealed record SetTransaction(TransactionIsolation Isolation, IReadOnlyList<string> Unsupported) : ScriptCommand;

    // SET AUTODDL / SET AUTO [ON|OFF]; bare means ON.
    public sealed record SetAutoDdl(bool On) : ScriptCommand;

    // SET BAIL [ON|OFF]; bare means ON.
    public sealed record SetBail(bool On) : ScriptCommand;

    // SET NAMES charset.
    public sealed record SetNames(string Charset) : ScriptCommand;

    // SET SQL DIALECT n.
    public sealed record SetSqlDialect(int Dialect) : ScriptCommand;

    // SET ROWCOUNT n / SET MAXROWS n; 0 goes back to the options' default.
    public sealed record SetMaxRows(int Rows) : ScriptCommand;

    // INPUT 'file' / INPUT file.
    public sealed record Input(string Path) : ScriptCommand;

    // OUTPUT [file]: noted until Run Script File can write one.
    public sealed record Output(string? Path) : ScriptCommand;

    // CREATE DATABASE 'location' with its clauses. Charset is the SET NAMES clause (the connection's),
    // DefaultCharset the DEFAULT CHARACTER SET clause (the database's). Unsupported lists clauses
    // FireStudio cannot honour (secondary files, LENGTH, COLLATION ...), as written.
    public sealed record CreateDatabase(
        DatabaseLocation Location, string? User, string? Password, string? Role, int? PageSize, string? Charset,
        string? DefaultCharset, IReadOnlyList<string> Unsupported) : ScriptCommand;

    // CONNECT 'location' [USER u] [PASSWORD p] [ROLE r] [CACHE n] (CACHE is accepted and ignored).
    public sealed record Connect(DatabaseLocation Location, string? User, string? Password, string? Role) : ScriptCommand;

    // DROP DATABASE.
    public sealed record DropDatabase : ScriptCommand;

    // EXIT: commits, then ends the script.
    public sealed record Exit : ScriptCommand;

    // QUIT: rolls back, then ends the script.
    public sealed record Quit : ScriptCommand;

    // SHOW ..., SET LIST / WIDTH / ECHO ...: isql display settings, skipped with a note.
    public sealed record Display(string Command) : ScriptCommand;

    // SHELL, EDIT, HELP: never carried out.
    public sealed record Refused(string Command) : ScriptCommand;

    // A client command whose arguments cannot be read.
    public sealed record Malformed(string Command, string Reason) : ScriptCommand;
}
