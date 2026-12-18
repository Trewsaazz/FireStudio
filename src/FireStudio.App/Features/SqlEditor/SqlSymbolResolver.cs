using FireStudio.Bridge;

namespace FireStudio.App.Features.SqlEditor;

public sealed record SqlSymbolTarget(
    DatabaseObjectType Type,
    string Name,
    int TokenStart,
    int TokenLength,
    string? RoutineName = null,
    OutlineRoutineKind? RoutineKind = null);

/// <summary>
/// Resolves a SQL or PSQL identifier at a document offset to a database object in the schema outline.
/// </summary>
public static class SqlSymbolResolver
{
    public static SqlSymbolTarget? Resolve(
        string text,
        int offset,
        SchemaOutline? outline,
        IReadOnlyList<SqlToken>? tokens = null)
    {
        if (outline is null || string.IsNullOrEmpty(text))
            return null;

        var clamped = Math.Clamp(offset, 0, text.Length);
        var list = tokens ?? SqlLexer.Tokenize(text);
        var tokenIndex = FindTokenAtOffset(list, clamped);
        if (tokenIndex < 0)
            return null;

        var token = list[tokenIndex];
        if (!IsNameToken(token.Kind))
            return null;

        var (name, quoted) = ExtractName(text, token);
        if (string.IsNullOrEmpty(name))
            return null;

        var prevIndex = PreviousSignificant(list, tokenIndex);
        if (prevIndex >= 0 && list[prevIndex].Kind == SqlTokenKind.Operator && text[list[prevIndex].Start] == '.')
        {
            var qualifierIndex = PreviousSignificant(list, prevIndex);
            if (qualifierIndex < 0 || !IsNameToken(list[qualifierIndex].Kind))
                return null;

            var (pkgName, pkgQuoted) = ExtractName(text, list[qualifierIndex]);
            var package = FindPackage(outline, pkgName, pkgQuoted);
            if (package is null)
                return null;

            var member = FindPackageRoutine(outline, package.Name, name, quoted);
            return member is null
                ? null
                : new SqlSymbolTarget(DatabaseObjectType.Package, package.Name, token.Start, token.Length, member.Name, member.Kind);
        }

        var nextIndex = NextSignificant(list, tokenIndex);
        var nextChar = nextIndex >= 0 && list[nextIndex].Kind == SqlTokenKind.Operator
            ? text[list[nextIndex].Start]
            : '\0';

        var prevWord = prevIndex >= 0 && list[prevIndex].Kind == SqlTokenKind.Keyword
            ? SqlLexer.Word(text, list[prevIndex])
            : null;

        if (string.Equals(prevWord, "PROCEDURE", StringComparison.Ordinal))
        {
            return ResolveInOrder(outline, name, quoted, token,
                SymbolSearchKind.Procedures, SymbolSearchKind.Functions, SymbolSearchKind.Relations, SymbolSearchKind.Packages);
        }

        if (token.Kind == SqlTokenKind.Function || nextChar == '(')
        {
            return ResolveInOrder(outline, name, quoted, token,
                SymbolSearchKind.Functions, SymbolSearchKind.Procedures, SymbolSearchKind.Relations, SymbolSearchKind.Packages);
        }

        if (nextChar == '.')
        {
            return ResolveInOrder(outline, name, quoted, token,
                SymbolSearchKind.Packages, SymbolSearchKind.Relations, SymbolSearchKind.Procedures, SymbolSearchKind.Functions);
        }

        return ResolveInOrder(outline, name, quoted, token,
            SymbolSearchKind.Relations, SymbolSearchKind.Packages, SymbolSearchKind.Procedures, SymbolSearchKind.Functions);
    }

    private enum SymbolSearchKind
    {
        Relations,
        Packages,
        Procedures,
        Functions,
    }

    private static SqlSymbolTarget? ResolveInOrder(
        SchemaOutline outline,
        string name,
        bool quoted,
        SqlToken token,
        params SymbolSearchKind[] order)
    {
        foreach (var kind in order)
        {
            SqlSymbolTarget? match = kind switch
            {
                SymbolSearchKind.Relations => FindRelation(outline, name, quoted) is { } rel
                    ? new SqlSymbolTarget(rel.IsView ? DatabaseObjectType.View : DatabaseObjectType.Table, rel.Name, token.Start, token.Length)
                    : null,
                SymbolSearchKind.Packages => FindPackage(outline, name, quoted) is { } pkg
                    ? new SqlSymbolTarget(DatabaseObjectType.Package, pkg.Name, token.Start, token.Length)
                    : null,
                SymbolSearchKind.Procedures => FindStandaloneRoutine(outline, OutlineRoutineKind.Procedure, name, quoted) is { } proc
                    ? new SqlSymbolTarget(DatabaseObjectType.Procedure, proc.Name, token.Start, token.Length)
                    : null,
                SymbolSearchKind.Functions => FindStandaloneRoutine(outline, OutlineRoutineKind.Function, name, quoted) is { } func
                    ? new SqlSymbolTarget(DatabaseObjectType.Function, func.Name, token.Start, token.Length)
                    : null,
                _ => null,
            };

            if (match is not null)
                return match;
        }

        return null;
    }

    private static OutlineRelation? FindRelation(SchemaOutline outline, string name, bool quoted) =>
        FindMatch(outline.Relations.Where(r => !r.IsSystem), r => r.Name, name, quoted);

    private static OutlinePackage? FindPackage(SchemaOutline outline, string name, bool quoted) =>
        FindMatch(outline.Packages.Where(p => !p.IsSystem), p => p.Name, name, quoted);

    private static OutlineRoutine? FindStandaloneRoutine(SchemaOutline outline, OutlineRoutineKind kind, string name, bool quoted) =>
        FindMatch(
            outline.Routines.Where(r => !r.IsSystem && r.Kind == kind && string.IsNullOrEmpty(r.Package)),
            r => r.Name,
            name,
            quoted);

    private static OutlineRoutine? FindPackageRoutine(SchemaOutline outline, string packageName, string name, bool quoted) =>
        FindMatch(
            outline.Routines.Where(r => !r.IsSystem && string.Equals(r.Package, packageName, StringComparison.Ordinal)),
            r => r.Name,
            name,
            quoted);

    private static T? FindMatch<T>(IEnumerable<T> items, Func<T, string> getName, string target, bool quoted) where T : class
    {
        if (quoted)
            return items.FirstOrDefault(item => string.Equals(getName(item), target, StringComparison.Ordinal));

        var folded = target.ToUpperInvariant();
        T? caseInsensitive = null;
        foreach (var item in items)
        {
            var candidate = getName(item);
            if (string.Equals(candidate, folded, StringComparison.Ordinal))
                return item;
            if (caseInsensitive is null && string.Equals(candidate, target, StringComparison.OrdinalIgnoreCase))
                caseInsensitive = item;
        }

        return caseInsensitive;
    }

    private static bool IsNameToken(SqlTokenKind kind) =>
        kind is SqlTokenKind.Identifier or SqlTokenKind.QuotedIdentifier or SqlTokenKind.Function;

    private static (string Name, bool Quoted) ExtractName(string text, SqlToken token)
    {
        var raw = text.Substring(token.Start, token.Length);
        if (token.Kind != SqlTokenKind.QuotedIdentifier)
            return (raw, false);

        if (raw.Length < 2 || raw[0] != '"' || raw[^1] != '"')
            return (raw.Trim('"'), true);

        return (raw[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal), true);
    }

    private static int FindTokenAtOffset(IReadOnlyList<SqlToken> tokens, int offset)
    {
        var fallback = -1;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (offset < token.Start)
                break;
            if (offset <= token.End)
            {
                if (IsNameToken(token.Kind))
                    return i;
                fallback = i;
            }
        }

        return fallback;
    }

    private static int PreviousSignificant(IReadOnlyList<SqlToken> tokens, int index)
    {
        for (var i = index - 1; i >= 0; i--)
        {
            if (tokens[i].Kind != SqlTokenKind.Comment)
                return i;
        }

        return -1;
    }

    private static int NextSignificant(IReadOnlyList<SqlToken> tokens, int index)
    {
        for (var i = index + 1; i < tokens.Count; i++)
        {
            if (tokens[i].Kind != SqlTokenKind.Comment)
                return i;
        }

        return -1;
    }
}
