using FireStudio.App.Features.ObjectEditor;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SqlEditor;

public enum SqlCompletionKind
{
    Column,
    Table,
    View,
    SystemTable,
    Procedure,
    Function,
    Package,
    Keyword,
}

// One suggestion: Text as listed, InsertText as it goes into the editor (quoted when the name needs
// it), Detail beside it (a column's type and table, a routine's parameters).
public sealed record SqlCompletionItem(string Text, string InsertText, SqlCompletionKind Kind, string Detail = "");

// What completion offers at a caret: the word it replaces (Start to End; empty when the caret is
// not in a word), the part of it before the caret, and the items in the order they are listed.
public sealed record SqlCompletionResult(int Start, int End, string Prefix, IReadOnlyList<SqlCompletionItem> Items);

// Works out from the text around the caret what names fit there, from the database's schema
// outline. Pure logic: the editor shows the result (SqlTextEditor).
//
//  - after FROM / JOIN: tables, views and selectable procedures; after UPDATE / INTO: tables and
//    views; after a comma in a FROM list too
//  - after "x.": the columns of x, an alias or relation of the statement or any relation, or the
//    routines of package x
//  - after EXECUTE PROCEDURE: procedures; after ALTER / DROP TABLE, VIEW, PROCEDURE, FUNCTION: those
//  - nothing where a new name is typed (CREATE TABLE x), inside strings, comments, numbers and
//    parameters
//  - anywhere else: the columns of the statement's relations, then functions and packages, then
//    keywords
//
// System relations (RDB$, MON$, SEC$) come after the others.
public static class SqlCompletion
{
    // Null when nothing should be offered at the caret.
    public static SqlCompletionResult? Complete(string text, int caret, SchemaOutline? outline, string? triggerRelation = null)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        var tokens = SqlLexer.Tokenize(text);

        // The token the caret is in or just after.
        var currentIndex = -1;
        for (var i = 0; i < tokens.Count && tokens[i].Start < caret; i++)
        {
            if (caret <= tokens[i].End)
                currentIndex = i;
        }

        var start = caret;
        var end = caret;
        var wordIndex = -1;
        if (currentIndex >= 0)
        {
            var token = tokens[currentIndex];
            switch (token.Kind)
            {
                case SqlTokenKind.Comment:
                    if (IsLineComment(text, token) || caret < token.End || !text.AsSpan(token.Start, token.Length).EndsWith("*/") || token.Length < 4)
                        return null;
                    break;
                case SqlTokenKind.String:
                    if (caret < token.End || !IsClosed(text, token, '\''))
                        return null;
                    break;
                case SqlTokenKind.Number:
                case SqlTokenKind.Parameter:
                    return null;
                case SqlTokenKind.QuotedIdentifier:
                    if (caret == token.End && IsClosed(text, token, '"'))
                        break;
                    (start, end, wordIndex) = (token.Start, token.End, currentIndex);
                    break;
                case SqlTokenKind.Operator:
                    break;
                default:
                    (start, end, wordIndex) = (token.Start, token.End, currentIndex);
                    break;
            }
        }

        var prefix = text[start..caret];
        var statement = StatementTokens(text, tokens, caret);
        var before = statement.Where(t => t.End <= start && t.Kind != SqlTokenKind.Comment).ToList();
        var items = ItemsFor(text, statement, before, start, outline ?? Empty, prefix, triggerRelation);
        return items is null ? null : new SqlCompletionResult(start, end, prefix, items);
    }

    // The items that fit the prefix: those that start with it first, then those that contain it,
    // ignoring case and a leading quote. All of them for an empty prefix.
    public static IReadOnlyList<SqlCompletionItem> Matching(IReadOnlyList<SqlCompletionItem> items, string prefix)
    {
        var typed = prefix.TrimStart('"');
        if (typed.Length == 0)
            return items;
        return
        [
            .. items.Where(item => item.Text.StartsWith(typed, StringComparison.OrdinalIgnoreCase)),
            .. items.Where(item => !item.Text.StartsWith(typed, StringComparison.OrdinalIgnoreCase)
                && item.Text.Contains(typed, StringComparison.OrdinalIgnoreCase)),
        ];
    }

    private static readonly SchemaOutline Empty = new() { Relations = [], Routines = [], Packages = [] };

    // Clause keywords that end a FROM list.
    private static readonly HashSet<string> EndsFrom = new(StringComparer.Ordinal)
    {
        "WHERE", "GROUP", "ORDER", "HAVING", "UNION", "PLAN", "ROWS", "FETCH", "OFFSET", "WINDOW", "FOR",
        "RETURNING", "SELECT", "SET", "VALUES", "INTO", "WITH",
    };

    // Words before a new object's name: nothing to offer there.
    private static readonly HashSet<string> NamesNewObject = new(StringComparer.Ordinal)
    {
        "TABLE", "VIEW", "PROCEDURE", "FUNCTION", "PACKAGE", "TRIGGER", "DOMAIN", "EXCEPTION", "SEQUENCE",
        "GENERATOR", "INDEX", "ROLE", "BODY",
    };

    private static IReadOnlyList<SqlCompletionItem>? ItemsFor(
        string text, IReadOnlyList<SqlToken> statement, List<SqlToken> before, int start, SchemaOutline outline, string prefix,
        string? triggerRelation)
    {
        var previous = before.Count > 0 ? before[^1] : (SqlToken?)null;

        // "x." : what x holds.
        if (previous is { Kind: SqlTokenKind.Operator } dot && text[dot.Start] == '.' && dot.End == start)
        {
            if (before.Count < 2 || !IsName(before[^2]) || before[^2].End != dot.Start)
                return null;
            var qualifier = Ddl.StoredName(text.Substring(before[^2].Start, before[^2].Length));
            return Members(text, statement, outline, qualifier, triggerRelation);
        }

        var word = WordOf(text, previous);
        var word2 = before.Count > 1 ? WordOf(text, before[^2]) : null;

        if (word2 is "CREATE" or "RECREATE" or "DECLARE" && word is not null && NamesNewObject.Contains(word))
            return null;

        switch (word)
        {
            case "FROM" or "JOIN":
                return Relations(outline, selectableProcedures: true);
            case "UPDATE" or "INTO":
                return Relations(outline, selectableProcedures: false);
            case "TABLE" when word2 is "ALTER" or "DROP":
                return Relations(outline, selectableProcedures: false, views: false);
            case "VIEW" when word2 is "ALTER" or "DROP":
                return Relations(outline, selectableProcedures: false, tables: false);
            case "PROCEDURE" when word2 is "EXECUTE" or "ALTER" or "DROP":
                return Routines(outline, RoutineKind(OutlineRoutineKind.Procedure), package: "");
            case "FUNCTION" when word2 is "ALTER" or "DROP":
                return Routines(outline, RoutineKind(OutlineRoutineKind.Function), package: "");
        }

        if (previous is { Kind: SqlTokenKind.Operator } comma && text[comma.Start] == ',' && ClauseOf(text, before) == "FROM")
            return Relations(outline, selectableProcedures: true);

        // Right after a relation in FROM / JOIN: an alias or the next clause.
        if (previous is { } named && IsName(named) && (word2 is "FROM" or "JOIN"
            || before.Count > 1 && before[^2].Kind == SqlTokenKind.Operator && text[before[^2].Start] == ',' && ClauseOf(text, before[..^1]) == "FROM"))
            return Keywords(prefix);

        var references = References(text, statement, outline);
        return
        [
            .. Columns(references),
            .. Routines(outline, RoutineKind(OutlineRoutineKind.Function), package: ""),
            .. outline.Packages.OrderBy(p => p.IsSystem).Select(p => Item(p.Name, SqlCompletionKind.Package)),
            .. Keywords(prefix),
        ];
    }

    private static Func<OutlineRoutine, bool> RoutineKind(OutlineRoutineKind kind) => routine => routine.Kind == kind;

    // After "x.": the columns of the statement's relation or alias x, else of any relation x, else
    // the routines of package x.
    private static IReadOnlyList<SqlCompletionItem>? Members(
        string text, IReadOnlyList<SqlToken> statement, SchemaOutline outline, string qualifier, string? triggerRelation)
    {
        var references = References(text, statement, outline);
        var reference = references.FirstOrDefault(r => r.Alias == qualifier) ?? references.FirstOrDefault(r => r.Name == qualifier);
        if (reference is not null)
            return Columns([reference with { Alias = null }]);

        if (outline.Relations.FirstOrDefault(r => r.Name == qualifier) is { } relation)
            return Columns([new Reference(relation.Name, null, relation.Columns)]);

        if (outline.Packages.Any(p => p.Name == qualifier))
            return Routines(outline, _ => true, package: qualifier);

        if (triggerRelation is not null && qualifier is "NEW" or "OLD"
            && outline.Relations.FirstOrDefault(r => r.Name == triggerRelation) is { } target)
            return Columns([new Reference(target.Name, null, target.Columns)]);

        return null;
    }

    private static List<SqlCompletionItem> Relations(SchemaOutline outline, bool selectableProcedures, bool tables = true, bool views = true)
    {
        var items = new List<SqlCompletionItem>();
        items.AddRange(outline.Relations.Where(r => !r.IsSystem && (r.IsView ? views : tables))
            .Select(r => Item(r.Name, r.IsView ? SqlCompletionKind.View : SqlCompletionKind.Table)));
        if (selectableProcedures)
            items.AddRange(Routines(outline, r => r.Kind == OutlineRoutineKind.Procedure && r.Selectable && !r.IsSystem, package: ""));
        items.AddRange(outline.Relations.Where(r => r.IsSystem && (r.IsView ? views : tables))
            .Select(r => Item(r.Name, SqlCompletionKind.SystemTable)));
        return items;
    }

    private static List<SqlCompletionItem> Routines(SchemaOutline outline, Func<OutlineRoutine, bool> which, string package) =>
        outline.Routines.Where(r => r.Package == package && which(r)).OrderBy(r => r.IsSystem)
            .Select(r => Item(r.Name, r.Kind == OutlineRoutineKind.Procedure ? SqlCompletionKind.Procedure : SqlCompletionKind.Function, Signature(r)))
            .ToList();

    // "(ID INTEGER, NAME VARCHAR(20)) → (TOTAL NUMERIC(18,2))", "(X INTEGER) → BIGINT".
    private static string Signature(OutlineRoutine routine)
    {
        static string List(IEnumerable<OutlineItem> items) => "(" + string.Join(", ", items.Select(i => $"{i.Name} {i.DataType}")) + ")";

        var signature = List(routine.Inputs);
        if (routine.Kind == OutlineRoutineKind.Function && routine.ReturnType.Length > 0)
            return signature + " → " + routine.ReturnType;
        return routine.Outputs.Count > 0 ? signature + " → " + List(routine.Outputs) : signature;
    }

    private static List<SqlCompletionItem> Columns(IReadOnlyList<Reference> references)
    {
        var items = new List<SqlCompletionItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reference in references)
        {
            foreach (var column in reference.Columns)
            {
                if (seen.Add(column.Name))
                    items.Add(Item(column.Name, SqlCompletionKind.Column, $"{column.DataType} · {reference.Alias ?? reference.Name}"));
            }
        }
        return items;
    }

    private static SqlCompletionItem Item(string name, SqlCompletionKind kind, string detail = "") =>
        new(name, NameText(name), kind, detail);

    // How a stored name is typed: as it is when it is a plain upper-case name that is not a
    // keyword, in quotes otherwise.
    public static string NameText(string stored)
    {
        var typed = Ddl.TypedName(stored);
        return typed == stored && SqlLexer.IsReservedLooking(stored) ? Ddl.Quote(stored) : typed;
    }

    // Keywords, built-in functions and types, in the case the user is typing in: lower case
    // after a lower-case prefix, upper case otherwise.
    private static List<SqlCompletionItem> Keywords(string prefix)
    {
        var lower = prefix.Any(char.IsLetter) && !prefix.Any(char.IsUpper);
        return SqlLexer.CompletionWords
            .Select(w => new SqlCompletionItem(w, lower ? w.ToLowerInvariant() : w, SqlCompletionKind.Keyword))
            .ToList();
    }

    // A relation (or selectable procedure) a statement reads or writes, under its alias if any.
    private sealed record Reference(string Name, string? Alias, IReadOnlyList<OutlineItem> Columns);

    // The relations after FROM, JOIN, UPDATE and INTO (and commas in a FROM list) anywhere in the
    // statement, subqueries included, that the outline knows.
    private static List<Reference> References(string text, IReadOnlyList<SqlToken> statement, SchemaOutline outline)
    {
        var tokens = statement.Where(t => t.Kind != SqlTokenKind.Comment).ToList();
        var references = new List<Reference>();
        var depth = 0;
        var fromDepth = -1; // Depth of the FROM list being read, -1 when outside one.
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            var word = WordOf(text, token);
            if (token.Kind == SqlTokenKind.Operator)
            {
                var c = text[token.Start];
                if (c == '(')
                    depth++;
                else if (c == ')' && --depth < fromDepth)
                    fromDepth = -1;
                if (!(c == ',' && depth == fromDepth))
                    continue;
            }
            else if (word is "FROM")
            {
                fromDepth = depth;
            }
            else if (word is not null && EndsFrom.Contains(word) && depth <= fromDepth)
            {
                fromDepth = -1;
                continue;
            }
            else if (word is not ("JOIN" or "UPDATE" or "INTO"))
            {
                continue;
            }

            if (i + 1 >= tokens.Count || !IsName(tokens[i + 1]))
                continue;
            var j = i + 1;
            var name = Ddl.StoredName(text.Substring(tokens[j].Start, tokens[j].Length));
            var package = "";
            if (j + 2 < tokens.Count && text[tokens[j + 1].Start] == '.' && tokens[j + 1].Kind == SqlTokenKind.Operator && IsName(tokens[j + 2]))
            {
                package = name;
                j += 2;
                name = Ddl.StoredName(text.Substring(tokens[j].Start, tokens[j].Length));
            }
            j++;
            if (j < tokens.Count && tokens[j].Kind == SqlTokenKind.Operator && text[tokens[j].Start] == '(')
                j = SkipParentheses(text, tokens, j);
            if (j < tokens.Count && WordOf(text, tokens[j]) == "AS")
                j++;
            string? alias = null;
            if (j < tokens.Count && tokens[j].Kind is SqlTokenKind.Identifier or SqlTokenKind.QuotedIdentifier)
                alias = Ddl.StoredName(text.Substring(tokens[j].Start, tokens[j].Length));

            IReadOnlyList<OutlineItem>? columns = package.Length == 0
                ? outline.Relations.FirstOrDefault(r => r.Name == name)?.Columns
                : null;
            columns ??= outline.Routines.FirstOrDefault(r => r.Kind == OutlineRoutineKind.Procedure && r.Package == package && r.Name == name)?.Outputs;
            if (columns is not null)
                references.Add(new Reference(name, alias, columns));
        }
        return references;
    }

    // From an opening parenthesis to just past its closing one.
    private static int SkipParentheses(string text, List<SqlToken> tokens, int open)
    {
        var depth = 0;
        for (var j = open; j < tokens.Count; j++)
        {
            if (tokens[j].Kind != SqlTokenKind.Operator)
                continue;
            if (text[tokens[j].Start] == '(')
                depth++;
            else if (text[tokens[j].Start] == ')' && --depth == 0)
                return j + 1;
        }
        return tokens.Count;
    }

    // The clause keyword (FROM, SELECT, WHERE, ...) the end of these tokens is in, at the same
    // parenthesis depth; null inside parentheses that started after it.
    private static string? ClauseOf(string text, List<SqlToken> before)
    {
        var depth = 0;
        for (var i = before.Count - 1; i >= 0; i--)
        {
            var token = before[i];
            if (token.Kind == SqlTokenKind.Operator)
            {
                if (text[token.Start] == ')')
                    depth++;
                else if (text[token.Start] == '(' && --depth < 0)
                    return null;
                continue;
            }
            if (depth == 0 && WordOf(text, token) is { } word && (word == "FROM" || EndsFrom.Contains(word) || word is "WHERE" or "ON"))
                return word;
        }
        return null;
    }

    // The tokens of the statement the caret is in, or at the end of while it has no terminator
    // yet; none between statements.
    private static IReadOnlyList<SqlToken> StatementTokens(string text, List<SqlToken> tokens, int caret)
    {
        var statement = SqlScript.Split(text, tokens).LastOrDefault(s => s.Start <= caret);
        if (statement is null || caret > statement.Stop && statement.Stop > statement.End)
            return [];
        return tokens.Where(t => t.Start >= statement.Start && t.End <= statement.Stop).ToList();
    }

    private static bool IsName(SqlToken token) =>
        token.Kind is SqlTokenKind.Identifier or SqlTokenKind.QuotedIdentifier or SqlTokenKind.Function;

    // The upper-case text of a word (name or keyword); null for any other token.
    private static string? WordOf(string text, SqlToken? token) =>
        token is { Kind: SqlTokenKind.Identifier or SqlTokenKind.Keyword or SqlTokenKind.Type or SqlTokenKind.BuiltIn or SqlTokenKind.Function } word
            ? SqlLexer.Word(text, word)
            : null;

    private static bool IsLineComment(string text, SqlToken token) => text[token.Start] == '-';

    // Whether a quoted token ('text', x'0A', q'{text}', "name") ends with its closing quote rather
    // than with a doubled one inside it.
    private static bool IsClosed(string text, SqlToken token, char quote)
    {
        var open = text.IndexOf(quote, token.Start, token.Length);
        if (open < 0 || token.End - 1 <= open || text[token.End - 1] != quote)
            return false;
        var quotes = 0;
        for (var i = token.End - 1; i > open && text[i] == quote; i--)
            quotes++;
        return quotes % 2 == 1;
    }
}
