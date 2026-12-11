using System.IO;
using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Features.Scripts;

// What a script holds, counted up front: for the production confirmation ("412 statements: 30 DDL,
// 380 DML") and for the progress total. Statements counts every statement, isql commands too.
// Ddl: CREATE, ALTER, RECREATE, DROP, DECLARE, COMMENT, GRANT, REVOKE, SET GENERATOR and SET
// STATISTICS. Dml: INSERT, UPDATE, DELETE, MERGE, EXECUTE PROCEDURE and EXECUTE BLOCK. Queries:
// SELECT and WITH. Commands: every isql command. ChangingData: statements that change data or the
// schema (see ScriptCommands.ChangesData).
public sealed record ScriptCounts(int Statements, int Ddl, int Dml, int Queries, int Commands, int ChangingData);

// A statement that uses a table or view created or altered earlier in the same transaction. Firebird
// refuses it there ("Table unknown": measured on both engines, 335544580 / -204): it can only see
// the change after a commit.
public sealed record DmlOnNewObject(string ObjectName, string? CreatedInFile, int CreatedAtLine, string? UsedInFile, int UsedAtLine);

public sealed record ScriptAnalysis(ScriptCounts Counts, IReadOnlyList<DmlOnNewObject> DmlOnNewObjects);

public static class ScriptAnalyzer
{
    private static readonly HashSet<string> DdlWords = new(StringComparer.Ordinal)
    {
        "CREATE", "ALTER", "RECREATE", "DROP", "DECLARE", "COMMENT", "GRANT", "REVOKE",
    };

    private static readonly HashSet<string> DmlWords = new(StringComparer.Ordinal)
    {
        "INSERT", "UPDATE", "DELETE", "MERGE", "EXECUTE",
    };

    // Statements that read or change rows: the ones that fail on an object still waiting to commit.
    private static readonly HashSet<string> RowWords = new(StringComparer.Ordinal)
    {
        "INSERT", "UPDATE", "DELETE", "MERGE", "SELECT", "WITH",
    };

    // Reads the whole script once, following INPUT through openInput (a file that cannot be opened,
    // a relative path with nowhere to look and an INPUT loop are skipped here: the run reports them).
    // trackNewObjects: look for DML on tables and views made in the same transaction, as when
    // running in one transaction with AUTODDL off.
    public static async Task<ScriptAnalysis> AnalyzeAsync(
        ScriptSource source, Func<string, CancellationToken, Task<TextReader>> openInput, bool trackNewObjects,
        CancellationToken cancellationToken, ScriptPosition? startAt = null)
    {
        int statements = 0, ddl = 0, dml = 0, queries = 0, commands = 0, changing = 0;
        List<DmlOnNewObject> risks = [];
        Dictionary<string, (string? File, int Line)> pending = new(StringComparer.Ordinal); // Created or altered, not committed.
        HashSet<string> reported = new(StringComparer.Ordinal);
        var autoDdl = false;

        Stack<StatementFeed> feeds = new();
        try
        {
            if (startAt is { Frames.Count: > 0 } pos)
            {
                feeds.Push(await StatementFeed.OpenAsync(source, openInput, cancellationToken, pos.Frames[0]));
                for (var i = 1; i < pos.Frames.Count; i++)
                {
                    try
                    {
                        feeds.Push(await StatementFeed.OpenFrameAsync(pos.Frames[i], openInput, cancellationToken));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // A missing INPUT file is skipped during analysis; the run reports it.
                    }
                }
            }
            else
            {
                feeds.Push(await StatementFeed.OpenAsync(source, openInput, cancellationToken));
            }
            while (feeds.Count > 0)
            {
                var feed = feeds.Peek();
                if (await feed.ReadAsync(cancellationToken) is not { } statement)
                {
                    feeds.Pop().Dispose();
                    continue;
                }

                statements++;
                var command = ScriptCommands.Classify(statement.Text);
                if (command is not ScriptCommand.Sql)
                {
                    commands++;
                    switch (command)
                    {
                        case ScriptCommand.Input input:
                            if (await OpenInputAsync(input.Path, feed, feeds, openInput, cancellationToken) is { } opened)
                                feeds.Push(opened);
                            else if (source is ScriptSource.File { AnalyzeBeforeRun: true })
                                throw new IOException(string.Format(FireStudio.App.Resources.Strings.Script_IncludeUnavailable,
                                    statement.File, statement.Line, input.Path));
                            break;
                        case ScriptCommand.SetAutoDdl set:
                            autoDdl = set.On;
                            if (set.On)
                                pending.Clear(); // The next DDL commits what is waiting.
                            break;
                        case ScriptCommand.Commit or ScriptCommand.Rollback or ScriptCommand.Connect
                            or ScriptCommand.CreateDatabase or ScriptCommand.DropDatabase:
                            pending.Clear();
                            break;
                    }
                    continue;
                }

                var words = FirstWords(statement.Text);
                if (words.Count == 0)
                    continue;

                if (ScriptCommands.ChangesData(statement.Text))
                    changing++;
                if (DdlWords.Contains(words[0]) || words is ["SET", "GENERATOR" or "STATISTICS", ..])
                    ddl++;
                else if (words[0] is "SELECT" or "WITH")
                    queries++;
                else if (DmlWords.Contains(words[0]))
                    dml++;

                if (!trackNewObjects)
                    continue;

                if (!autoDdl && NewObject(statement.Text, words) is { } name)
                {
                    pending[name] = (feed.File, statement.Line);
                }
                else if (autoDdl && DdlWords.Contains(words[0]))
                {
                    pending.Clear();
                }
                else if (pending.Count > 0 && RowWords.Contains(words[0]))
                {
                    foreach (var used in NamesUsed(statement.Text))
                    {
                        if (pending.TryGetValue(used, out var created) && reported.Add(used))
                            risks.Add(new DmlOnNewObject(used, created.File, created.Line, feed.File, statement.Line));
                    }
                }
            }
        }
        finally
        {
            foreach (var feed in feeds)
                feed.Dispose();
        }

        return new ScriptAnalysis(new ScriptCounts(statements, ddl, dml, queries, commands, changing), risks);
    }

    // The feed for an INPUT, or null when it is skipped: nowhere to look for a relative path, a loop,
    // too deep, or a file that cannot be opened.
    internal static async Task<StatementFeed?> OpenInputAsync(
        string path, StatementFeed current, IEnumerable<StatementFeed> stack, Func<string, CancellationToken, Task<TextReader>> openInput,
        CancellationToken cancellationToken)
    {
        string full;
        if (Path.IsPathRooted(path))
            full = Path.GetFullPath(path);
        else if (current.BaseDirectory is { } folder)
            full = Path.GetFullPath(Path.Combine(folder, path));
        else
            return null;

        var depth = 0;
        foreach (var feed in stack)
        {
            depth++;
            if (feed.File is { } open && string.Equals(open, full, StringComparison.OrdinalIgnoreCase))
                return null;
        }
        if (depth >= ScriptOptions.MaxInputDepth)
            return null;

        try
        {
            return StatementFeed.OfFile(await openInput(full, cancellationToken), full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The first words of a statement, upper case, comments skipped.
    private static List<string> FirstWords(string sql)
    {
        List<string> words = [];
        foreach (var token in SqlLexer.Tokenize(sql))
        {
            if (token.Kind == SqlTokenKind.Comment)
                continue;
            words.Add(SqlLexer.Word(sql, token));
            if (words.Count == 6)
                break;
        }
        return words;
    }

    // The table or view a CREATE, RECREATE or ALTER statement makes or changes, as Firebird names it
    // (bare names upper case, quoted ones as written); null for any other statement.
    private static string? NewObject(string sql, List<string> words)
    {
        var i = 0;
        if (words[i] is not ("CREATE" or "RECREATE" or "ALTER"))
            return null;
        i++;
        if (i + 1 < words.Count && words[i] == "OR" && words[i + 1] == "ALTER")
            i += 2;
        if (i + 1 < words.Count && words[i] == "GLOBAL" && words[i + 1] == "TEMPORARY")
            i += 2;
        if (i >= words.Count || words[i] is not ("TABLE" or "VIEW"))
            return null;
        i++;

        // The name is the next token that is not a comment (words skips comments too).
        var tokens = SqlLexer.Tokenize(sql).Where(token => token.Kind != SqlTokenKind.Comment).ToList();
        return i < tokens.Count && NameOf(sql, tokens[i]) is { } name ? name : null;
    }

    // Every name in a statement, as Firebird would name it.
    private static IEnumerable<string> NamesUsed(string sql) =>
        SqlLexer.Tokenize(sql)
            .Select(token => NameOf(sql, token))
            .OfType<string>();

    // The name a token spells: upper case when bare, as written when quoted; null for anything else.
    private static string? NameOf(string sql, SqlToken token)
    {
        switch (token.Kind)
        {
            case SqlTokenKind.Identifier or SqlTokenKind.Function:
                return sql.Substring(token.Start, token.Length).ToUpperInvariant();
            case SqlTokenKind.QuotedIdentifier when token.Length >= 2:
                return sql.Substring(token.Start + 1, token.Length - 2).Replace("\"\"", "\"", StringComparison.Ordinal);
            default:
                return null;
        }
    }
}
