using System.Globalization;
using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Features.Scripts;

// Tells what a statement of a script is: SQL for Firebird, or one of isql's own commands. The SQL
// editor's checker uses it to skip the commands, the runner to carry them out.
public static class ScriptCommands
{
    // isql's display settings: SET followed by one of these changes how isql prints, which FireStudio
    // has no use for. (SET TIME is one too, unless it is SET TIME ZONE, which is SQL.)
    private static readonly HashSet<string> DisplaySettings = new(StringComparer.Ordinal)
    {
        "STATS", "LIST", "COUNT", "ECHO", "HEADING", "PLAN", "PLANONLY", "WIDTH", "BLOB", "BLOBDISPLAY", "WARNINGS",
        "WNG", "EXEC", "PER_TABLE_STATS", "KEEP_TRAN_PARAMS", "EXPLAIN",
    };

    // What the statement is. Never throws: a command whose arguments cannot be read is Malformed.
    public static ScriptCommand Classify(string statement)
    {
        var tokens = SqlLexer.Tokenize(statement).Where(token => token.Kind != SqlTokenKind.Comment).ToList();
        if (tokens.Count == 0)
            return new ScriptCommand.Sql();

        var words = tokens.Select(token => SqlLexer.Word(statement, token)).ToList();
        var text = Rest(statement, tokens, 0);

        switch (words[0])
        {
            case "COMMIT" or "ROLLBACK":
                return FromTransaction(statement);
            case "SET":
                return ClassifySet(statement, tokens, words, text);
            case "SHOW":
                return new ScriptCommand.Display(text);
            case "INPUT":
                return tokens.Count == 1
                    ? new ScriptCommand.Malformed(text, "INPUT needs a file name.")
                    : new ScriptCommand.Input(PathAfter(statement, tokens, 1));
            case "OUTPUT":
                return new ScriptCommand.Output(tokens.Count == 1 ? null : PathAfter(statement, tokens, 1));
            case "CREATE" when words.Count > 1 && words[1] is "DATABASE" or "SCHEMA":
                return ClassifyCreateDatabase(statement, tokens, words, text);
            case "CONNECT":
                return ClassifyConnect(statement, tokens, text);
            case "DROP" when words.Count > 1 && words[1] is "DATABASE" or "SCHEMA":
                return words.Count == 2
                    ? new ScriptCommand.DropDatabase()
                    : new ScriptCommand.Malformed(text, "DROP DATABASE takes no arguments.");
            case "EXIT":
                return new ScriptCommand.Exit();
            case "QUIT":
                return new ScriptCommand.Quit();
            case "SHELL" or "EDIT" or "HELP" or "?":
                return new ScriptCommand.Refused(text);
            default:
                return new ScriptCommand.Sql();
        }
    }

    // Whether a statement has WITH LOCK (outside comments and strings): in its own transaction it
    // would keep its row locks for as long as its result stays open.
    public static bool TakesRowLocks(string sql)
    {
        var words = SqlLexer.Tokenize(sql)
            .Where(token => token.Kind is SqlTokenKind.Keyword or SqlTokenKind.Identifier)
            .Select(token => SqlLexer.Word(sql, token))
            .ToList();
        for (var i = 1; i < words.Count; i++)
        {
            if (words[i] == "LOCK" && words[i - 1] == "WITH")
                return true;
        }
        return false;
    }

    // Whether the statement changes data or the schema: false for queries, savepoints and every
    // client command (they change no data, so they never need a production confirmation).
    public static bool ChangesData(string statement) =>
        Classify(statement) is ScriptCommand.Sql && TransactionStatement.Classify(statement) is TransactionStatement.Other { ChangesData: true };

    // Statements that Core runs in their own transaction under AUTODDL (StatementType::Ddl and SetGenerator).
    internal static bool IsAutoDdlStatement(string sql)
    {
        string? first = null;
        string? second = null;
        foreach (var token in SqlLexer.Tokenize(sql))
        {
            if (token.Kind == SqlTokenKind.Comment)
                continue;
            var word = SqlLexer.Word(sql, token);
            if (first is null)
            {
                first = word;
                if (first is not "SET")
                    break;
            }
            else
            {
                second = word;
                break;
            }
        }

        return first is "CREATE" or "ALTER" or "RECREATE" or "DROP" or "DECLARE" or "COMMENT" or "GRANT" or "REVOKE"
            || (first == "SET" && second == "GENERATOR");
    }

    private static ScriptCommand FromTransaction(string statement) => TransactionStatement.Classify(statement) switch
    {
        TransactionStatement.Commit commit => new ScriptCommand.Commit(commit.Retain),
        TransactionStatement.Rollback rollback => new ScriptCommand.Rollback(rollback.Retain),
        TransactionStatement.SetTransaction set => new ScriptCommand.SetTransaction(set.Isolation, set.Unsupported),
        _ => new ScriptCommand.Sql(), // ROLLBACK TO SAVEPOINT, COMMIT with words isql does not know
    };

    private static ScriptCommand ClassifySet(string statement, List<SqlToken> tokens, List<string> words, string text)
    {
        if (words.Count == 1)
            return new ScriptCommand.Sql();

        switch (words[1])
        {
            case "TRANSACTION":
                return FromTransaction(statement);
            case "TERM":
                return tokens.Count > 2
                    ? new ScriptCommand.SetTerm(Rest(statement, tokens, 2))
                    : new ScriptCommand.Malformed(text, "SET TERM needs a terminator.");
            case "AUTODDL" or "AUTO":
                return OnOff(words, text) is { } autoDdl ? new ScriptCommand.SetAutoDdl(autoDdl) : MalformedOnOff(text);
            case "BAIL":
                return OnOff(words, text) is { } bail ? new ScriptCommand.SetBail(bail) : MalformedOnOff(text);
            case "NAMES":
                {
                    var i = 2;
                    return TryValue(statement, tokens, ref i, out var charset, out _)
                        ? new ScriptCommand.SetNames(charset)
                        : new ScriptCommand.Malformed(text, "SET NAMES needs a character set.");
                }
            case "SQL":
                return words is ["SET", "SQL", "DIALECT", _]
                    && int.TryParse(words[3], NumberStyles.None, CultureInfo.InvariantCulture, out var dialect)
                    ? new ScriptCommand.SetSqlDialect(dialect)
                    : new ScriptCommand.Malformed(text, "SET SQL DIALECT needs a dialect number.");
            case "ROWCOUNT" or "MAXROWS":
                return words.Count == 3 && tokens[2].Kind == SqlTokenKind.Number
                    && int.TryParse(words[2], NumberStyles.None, CultureInfo.InvariantCulture, out var rows)
                    ? new ScriptCommand.SetMaxRows(rows)
                    : new ScriptCommand.Malformed(text, $"SET {words[1]} needs a number of rows, 0 or more.");
            case "TIME":
                return words.Count > 2 && words[2] == "ZONE" ? new ScriptCommand.Sql() : new ScriptCommand.Display(text);
            default:
                return DisplaySettings.Contains(words[1]) ? new ScriptCommand.Display(text) : new ScriptCommand.Sql();
        }
    }

    // ON / OFF after SET AUTODDL and SET BAIL; no word means ON. Null when something else follows.
    private static bool? OnOff(List<string> words, string text) => words.Count switch
    {
        2 => true,
        3 when words[2] == "ON" => true,
        3 when words[2] == "OFF" => false,
        _ => null,
    };

    private static ScriptCommand.Malformed MalformedOnOff(string text) => new(text, "Expected ON or OFF.");

    private static ScriptCommand ClassifyCreateDatabase(string statement, List<SqlToken> tokens, List<string> words, string text)
    {
        var i = 2;
        if (!(i < tokens.Count && tokens[i].Kind is SqlTokenKind.String or SqlTokenKind.QuotedIdentifier)
            || !TryValue(statement, tokens, ref i, out var spec, out _))
            return new ScriptCommand.Malformed(text, "CREATE DATABASE needs the database's location in quotes.");

        DatabaseLocation location;
        try
        {
            location = DatabaseLocation.Parse(spec);
        }
        catch (FormatException ex)
        {
            return new ScriptCommand.Malformed(text, ex.Message);
        }

        string? user = null, password = null, role = null, charset = null, defaultCharset = null;
        int? pageSize = null;
        List<string> unsupported = [];

        string? Value(ref int at, bool upperWhenBare = false)
        {
            if (!TryValue(statement, tokens, ref at, out var value, out var quoted))
                return null;
            return upperWhenBare && !quoted ? value.ToUpperInvariant() : value;
        }

        while (i < tokens.Count)
        {
            var word = words[i];
            switch (word)
            {
                case "USER":
                    i++;
                    user = Value(ref i, upperWhenBare: true);
                    if (user is null)
                        return new ScriptCommand.Malformed(text, "USER needs a name.");
                    break;
                case "PASSWORD":
                    i++;
                    password = Value(ref i);
                    if (password is null)
                        return new ScriptCommand.Malformed(text, "PASSWORD needs a value.");
                    break;
                case "ROLE":
                    i++;
                    role = Value(ref i, upperWhenBare: true);
                    if (role is null)
                        return new ScriptCommand.Malformed(text, "ROLE needs a name.");
                    break;
                case "PAGE_SIZE":
                    i++;
                    if (i < tokens.Count && tokens[i].Kind == SqlTokenKind.Operator && statement[tokens[i].Start] == '=')
                        i++;
                    if (i < tokens.Count && tokens[i].Kind == SqlTokenKind.Number
                        && int.TryParse(words[i], NumberStyles.None, CultureInfo.InvariantCulture, out var size))
                    {
                        pageSize = size;
                        i++;
                    }
                    else
                    {
                        return new ScriptCommand.Malformed(text, "PAGE_SIZE needs a number.");
                    }
                    break;
                case "SET" when i + 1 < tokens.Count && words[i + 1] == "NAMES":
                    i += 2;
                    charset = Value(ref i);
                    if (charset is null)
                        return new ScriptCommand.Malformed(text, "SET NAMES needs a character set.");
                    break;
                case "DEFAULT" when i + 2 < tokens.Count && words[i + 1] == "CHARACTER" && words[i + 2] == "SET":
                    i += 3;
                    defaultCharset = Value(ref i);
                    if (defaultCharset is null)
                        return new ScriptCommand.Malformed(text, "DEFAULT CHARACTER SET needs a character set.");
                    break;
                default:
                    unsupported.Add(Unsupported(statement, tokens, words, ref i));
                    break;
            }
        }

        return new ScriptCommand.CreateDatabase(location, user, password, role, pageSize, charset, defaultCharset, unsupported);
    }

    // Takes the clause FireStudio cannot honour that starts at i, as written, and moves past it:
    // LENGTH n [PAGES], COLLATION c, FILE ... and DIFFERENCE FILE ... (up to the next known clause).
    private static string Unsupported(string statement, List<SqlToken> tokens, List<string> words, ref int i)
    {
        var start = i;
        i++;
        switch (words[start])
        {
            case "LENGTH":
                if (i < tokens.Count && tokens[i].Kind == SqlTokenKind.Operator && statement[tokens[i].Start] == '=')
                    i++;
                if (i < tokens.Count && tokens[i].Kind == SqlTokenKind.Number)
                    i++;
                if (i < tokens.Count && words[i] is "PAGE" or "PAGES")
                    i++;
                break;
            case "COLLATION":
                if (i < tokens.Count)
                    i++;
                break;
            default:
                while (i < tokens.Count && words[i] is not ("USER" or "PASSWORD" or "ROLE" or "PAGE_SIZE" or "SET" or "DEFAULT"))
                    i++;
                break;
        }
        return statement.Substring(tokens[start].Start, tokens[i - 1].End - tokens[start].Start);
    }

    private static ScriptCommand ClassifyConnect(string statement, List<SqlToken> tokens, string text)
    {
        var i = 1;
        if (!(i < tokens.Count && tokens[i].Kind is SqlTokenKind.String or SqlTokenKind.QuotedIdentifier)
            || !TryValue(statement, tokens, ref i, out var spec, out _))
            return new ScriptCommand.Malformed(text, "CONNECT needs the database's location in quotes.");

        DatabaseLocation location;
        try
        {
            location = DatabaseLocation.Parse(spec);
        }
        catch (FormatException ex)
        {
            return new ScriptCommand.Malformed(text, ex.Message);
        }

        string? user = null, password = null, role = null;
        while (i < tokens.Count)
        {
            var word = SqlLexer.Word(statement, tokens[i]);
            i++;
            if (word is not ("USER" or "PASSWORD" or "ROLE" or "CACHE"))
                return new ScriptCommand.Malformed(text, $"Unknown clause '{word}' in CONNECT.");
            if (!TryValue(statement, tokens, ref i, out var value, out var quoted))
                return new ScriptCommand.Malformed(text, $"{word} needs a value.");

            switch (word)
            {
                case "USER":
                    user = quoted ? value : value.ToUpperInvariant();
                    break;
                case "PASSWORD":
                    password = value;
                    break;
                case "ROLE":
                    role = quoted ? value : value.ToUpperInvariant();
                    break;
            }
        }

        return new ScriptCommand.Connect(location, user, password, role);
    }

    // From tokens[index] to the end of the last token: the statement's text with leading and
    // trailing comments (and whitespace) cut off.
    private static string Rest(string statement, List<SqlToken> tokens, int index) =>
        statement.Substring(tokens[index].Start, tokens[^1].End - tokens[index].Start);

    // The file name an INPUT or OUTPUT names: a quoted string, or the rest of the statement as it is
    // written (so a path with spaces needs no quotes).
    private static string PathAfter(string statement, List<SqlToken> tokens, int index)
    {
        if (tokens.Count == index + 1 && tokens[index].Kind == SqlTokenKind.String)
            return UnquoteString(statement.Substring(tokens[index].Start, tokens[index].Length));
        return Rest(statement, tokens, index);
    }

    // The value at tokens[i]: a string (unquoted), a quoted name (unquoted), or a bare word as
    // written. quoted tells which. Moves i on; false (nothing moved) at an operator or the end.
    private static bool TryValue(string statement, List<SqlToken> tokens, ref int i, out string value, out bool quoted)
    {
        value = string.Empty;
        quoted = false;
        if (i >= tokens.Count)
            return false;

        var token = tokens[i];
        var raw = statement.Substring(token.Start, token.Length);
        switch (token.Kind)
        {
            case SqlTokenKind.String:
                value = UnquoteString(raw);
                quoted = true;
                break;
            case SqlTokenKind.QuotedIdentifier:
                value = raw.Length >= 2 && raw[^1] == '"' ? raw[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal) : raw[1..];
                quoted = true;
                break;
            case SqlTokenKind.Operator or SqlTokenKind.Parameter:
                return false;
            default:
                value = raw;
                break;
        }
        i++;
        return true;
    }

    // 'it''s' -> it's; q'{text}' -> text; anything else (x'..') as written.
    private static string UnquoteString(string raw)
    {
        if (raw.Length >= 5 && raw[0] is 'q' or 'Q' && raw[1] == '\'')
            return raw[3..^2];
        if (raw.Length >= 1 && raw[0] == '\'')
        {
            var inner = raw.Length >= 2 && raw[^1] == '\'' ? raw[1..^1] : raw[1..];
            return inner.Replace("''", "'", StringComparison.Ordinal);
        }
        return raw;
    }
}
