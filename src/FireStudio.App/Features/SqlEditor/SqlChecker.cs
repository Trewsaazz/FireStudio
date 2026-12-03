using FireStudio.Bridge;

namespace FireStudio.App.Features.SqlEditor;

// A problem the syntax check found, placed in the editor's text: the token to underline, the
// statement it is in, and Firebird's message without its generic first lines.
public sealed record SqlCheckProblem(int Start, int Length, int StatementStart, int StatementEnd, SqlProblemKind Kind, string Message);

// One pass's outcome. IsComplete is false when the pass stopped at MaxPreparesPerPass: another pass
// goes on with the statements left.
public sealed record SqlCheckResult(IReadOnlyList<SqlCheckProblem> Problems, bool IsComplete);

// Checks a SQL tab's text as the user types: each statement is prepared (never run) on the checker
// connection, the one at the caret first, then outward. What Firebird said about a statement is kept
// by its text, so an unchanged statement is never prepared again (Forget clears that, e.g. after a
// Run changed the schema). Statements the client handles (COMMIT, SET TRANSACTION, isql's SHOW, SET
// TERM, ...) are never prepared.
//
// A script that creates objects and then uses them would otherwise be flagged: those objects do not
// exist yet when the later statements are prepared. So after any DDL statement earlier in the text,
// or after DDL run in the tab's open transaction (which the checker connection cannot see), only
// syntax errors are shown.
public sealed class SqlChecker
{
    public const int MaxPreparesPerPass = 100;
    public const int MaxStatementLength = 64 * 1024;
    public const int MaxTextLength = 1_000_000;

    private static readonly HashSet<string> ClientCommands = new(StringComparer.Ordinal)
    {
        "COMMIT", "ROLLBACK", "SHOW", "INPUT", "OUTPUT", "CONNECT", "QUIT", "EXIT", "HELP", "EDIT", "SHELL",
    };

    // isql's own SET commands, and SET TRANSACTION (which the editor carries out itself).
    private static readonly HashSet<string> ClientSetCommands = new(StringComparer.Ordinal)
    {
        "TRANSACTION", "SQL", "NAMES", "AUTODDL", "AUTO", "TERM", "STATS", "LIST", "COUNT", "ECHO", "HEADING", "PLAN",
        "PLANONLY", "WIDTH", "BLOB", "BLOBDISPLAY", "ROWCOUNT", "WARNINGS", "WNG", "MAXROWS", "EXEC", "PER_TABLE_STATS",
        "KEEP_TRAN_PARAMS", "BAIL", "EXPLAIN",
    };

    private static readonly HashSet<string> DdlCommands = new(StringComparer.Ordinal)
    {
        "CREATE", "ALTER", "RECREATE", "DROP", "DECLARE", "COMMENT",
    };

    // What Firebird said about each statement checked, by its text (null: it prepares).
    private readonly Dictionary<string, SqlProblem?> _results = new(StringComparer.Ordinal);

    // Forgets every answer, so the next pass prepares everything again.
    public void Forget() => _results.Clear();

    // Checks the statements of text not checked yet (at most MaxPreparesPerPass) with prepare, and
    // returns the problems of all of them. Null when the pass was cancelled (between prepares).
    public async Task<SqlCheckResult?> CheckAsync(
        string text, int caret, bool ddlInTransaction, Func<string, CancellationToken, Task<SqlProblem?>> prepare,
        CancellationToken cancellationToken)
    {
        if (text.Length > MaxTextLength)
            return new SqlCheckResult([], IsComplete: true);

        var statements = SqlScript.Split(text);
        Prune(statements);

        var afterDdl = new bool[statements.Count];
        var seenDdl = ddlInTransaction;
        for (var i = 0; i < statements.Count; i++)
        {
            afterDdl[i] = seenDdl;
            seenDdl |= IsDdl(statements[i].Text);
        }

        var prepares = 0;
        var complete = true;
        foreach (var index in CheckOrder(statements, caret))
        {
            var sql = statements[index].Text;
            if (sql.Length > MaxStatementLength || IsClientStatement(sql) || _results.ContainsKey(sql))
                continue;
            if (prepares == MaxPreparesPerPass)
            {
                complete = false;
                break;
            }
            if (cancellationToken.IsCancellationRequested)
                return null;

            SqlProblem? problem;
            try
            {
                problem = await prepare(sql, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            prepares++;
            _results[sql] = problem;
            if (cancellationToken.IsCancellationRequested)
                return null;
        }

        List<SqlCheckProblem> problems = [];
        for (var i = 0; i < statements.Count; i++)
        {
            if (_results.TryGetValue(statements[i].Text, out var problem) && problem is not null
                && (problem.Kind == SqlProblemKind.Syntax || !afterDdl[i]))
                problems.Add(Place(statements[i], problem));
        }
        return new SqlCheckResult(problems, complete);
    }

    // Drops answers for statements no longer in the text once there are many of them, so the cache
    // stays about the size of the text.
    private void Prune(IReadOnlyList<SqlStatement> statements)
    {
        if (_results.Count <= statements.Count + 500)
            return;
        var current = statements.Select(statement => statement.Text).ToHashSet(StringComparer.Ordinal);
        foreach (var sql in _results.Keys.Where(sql => !current.Contains(sql)).ToList())
            _results.Remove(sql);
    }

    // The statement at the caret, then the ones before and after it, nearest first.
    private static IEnumerable<int> CheckOrder(IReadOnlyList<SqlStatement> statements, int caret)
    {
        if (statements.Count == 0)
            yield break;
        var at = SqlScript.StatementAt(statements, caret) is { } statement ? IndexOf(statements, statement) : 0;
        yield return at;
        for (var distance = 1; at - distance >= 0 || at + distance < statements.Count; distance++)
        {
            if (at - distance >= 0)
                yield return at - distance;
            if (at + distance < statements.Count)
                yield return at + distance;
        }
    }

    private static int IndexOf(IReadOnlyList<SqlStatement> statements, SqlStatement statement)
    {
        for (var i = 0; i < statements.Count; i++)
        {
            if (ReferenceEquals(statements[i], statement))
                return i;
        }
        return 0;
    }

    // The first words of a statement, upper case, comments skipped.
    private static List<string> FirstWords(string sql, int count)
    {
        List<string> words = [];
        foreach (var token in SqlLexer.Tokenize(sql))
        {
            if (token.Kind == SqlTokenKind.Comment)
                continue;
            words.Add(SqlLexer.Word(sql, token));
            if (words.Count == count)
                break;
        }
        return words;
    }

    public static bool IsClientStatement(string sql)
    {
        var words = FirstWords(sql, 3);
        if (words.Count == 0)
            return true;
        if (ClientCommands.Contains(words[0]))
            return true;
        if (words is ["CREATE" or "DROP", "DATABASE" or "SCHEMA", ..])
            return true;
        if (words is ["SET", var second, ..])
            return ClientSetCommands.Contains(second) || second == "TIME" && (words.Count < 3 || words[2] != "ZONE");
        return false;
    }

    public static bool IsDdl(string sql) => FirstWords(sql, 1) is [var first] && DdlCommands.Contains(first);

    private static SqlCheckProblem Place(SqlStatement statement, SqlProblem problem)
    {
        var tokens = SqlLexer.Tokenize(statement.Text).Where(token => token.Kind != SqlTokenKind.Comment).ToList();
        SqlToken? found = null;
        if (problem.Line > 0)
        {
            var offset = SqlScript.OffsetOf(statement.Text, problem.Line, problem.Column);
            found = tokens.FirstOrDefault(token => token.Start <= offset && offset < token.End) is { Length: > 0 } inside
                ? inside
                : tokens.FirstOrDefault(token => token.Start >= offset) is { Length: > 0 } next ? next : null;
            if (found is null)
            {
                // Past the last token ("Unexpected end of command"): mark the last one.
                found = tokens.Count > 0 ? tokens[^1] : null;
            }
        }
        found ??= tokens.Count > 0 ? tokens[0] : null;

        var start = statement.Start + (found?.Start ?? 0);
        var length = Math.Max(1, found?.Length ?? statement.Text.Length);
        return new SqlCheckProblem(start, length, statement.Start, statement.End, problem.Kind, CleanMessage(problem.Message));
    }

    // Firebird's message without the lines every DSQL error starts with.
    public static string CleanMessage(string message)
    {
        var lines = message.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
            .Where(line => !line.Equals("Dynamic SQL Error", StringComparison.OrdinalIgnoreCase)
                && !line.StartsWith("SQL error code", StringComparison.OrdinalIgnoreCase))
            .ToList();
        return lines.Count == 0 ? message : string.Join("\n", lines);
    }
}
