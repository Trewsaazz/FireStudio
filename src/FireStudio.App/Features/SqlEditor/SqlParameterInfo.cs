using FireStudio.Bridge;

namespace FireStudio.App.Features.SqlEditor;

public sealed record SqlParameterSegment(string Text, bool IsActive = false, bool IsMuted = false);

public sealed record SqlParameterInfoResult(
    OutlineRoutine Routine,
    string? PackageName,
    int ActiveParameterIndex,
    int OpenParenOffset);

/// <summary>
/// Presentation model rendered inside the AvalonEdit <c>InsightWindow</c> for routine calls.
/// </summary>
public sealed record SqlParameterInfoModel(IReadOnlyList<SqlParameterSegment> Segments)
{
    public static SqlParameterInfoModel From(SqlParameterInfoResult result)
    {
        var routine = result.Routine;
        var kindLabel = routine.Kind == OutlineRoutineKind.Procedure ? "PROCEDURE " : "FUNCTION ";
        var fullName = string.IsNullOrEmpty(result.PackageName)
            ? routine.Name
            : $"{result.PackageName}.{routine.Name}";

        var segments = new List<SqlParameterSegment>
        {
            new(kindLabel, IsMuted: true),
            new($"{fullName}("),
        };

        for (var i = 0; i < routine.Inputs.Count; i++)
        {
            if (i > 0)
                segments.Add(new(", ", IsMuted: true));

            var param = routine.Inputs[i];
            segments.Add(new($"{param.Name} {param.DataType}", IsActive: i == result.ActiveParameterIndex));
        }

        segments.Add(new(")"));

        if (routine.Kind == OutlineRoutineKind.Function && !string.IsNullOrEmpty(routine.ReturnType))
        {
            segments.Add(new($" → {routine.ReturnType}", IsMuted: true));
        }
        else if (routine.Outputs.Count > 0)
        {
            var outputs = string.Join(", ", routine.Outputs.Select(o => $"{o.Name} {o.DataType}"));
            segments.Add(new($" → ({outputs})", IsMuted: true));
        }

        return new SqlParameterInfoModel(segments);
    }
}

/// <summary>
/// Resolves the active routine call and parameter index at a caret offset in SQL/PSQL text.
/// </summary>
public static class SqlParameterInfo
{
    private readonly record struct ParenFrame(int OpenIndex, int OpenOffset, int CommaCount);

    public static SqlParameterInfoResult? Resolve(
        string text,
        int caret,
        SchemaOutline? outline,
        IReadOnlyList<SqlToken>? tokens = null)
    {
        if (outline is null || string.IsNullOrEmpty(text))
            return null;

        caret = Math.Clamp(caret, 0, text.Length);
        var list = tokens ?? SqlLexer.Tokenize(text);

        if (IsInsideCommentOrString(text, list, caret))
            return null;

        var stack = new Stack<ParenFrame>();
        for (var i = 0; i < list.Count && list[i].Start < caret; i++)
        {
            var token = list[i];
            if (token.Kind == SqlTokenKind.Comment)
                continue;

            if (token.Kind == SqlTokenKind.Operator && token.End <= caret)
            {
                var ch = text[token.Start];
                switch (ch)
                {
                    case '(':
                        stack.Push(new ParenFrame(i, token.Start, 0));
                        break;
                    case ')' when stack.Count > 0:
                        stack.Pop();
                        break;
                    case ',' when stack.Count > 0:
                        var top = stack.Pop();
                        stack.Push(top with { CommaCount = top.CommaCount + 1 });
                        break;
                    case ';':
                        stack.Clear();
                        break;
                }
            }
        }

        while (stack.Count > 0)
        {
            var frame = stack.Pop();
            var nameIdx = PreviousSignificant(list, frame.OpenIndex);
            if (nameIdx < 0 || !IsNameToken(list[nameIdx].Kind))
                continue;

            var (name, quoted) = ExtractName(text, list[nameIdx]);
            if (string.IsNullOrEmpty(name))
                continue;

            OutlineRoutine? routine = null;
            var prevIdx = PreviousSignificant(list, nameIdx);
            if (prevIdx >= 0 && list[prevIdx].Kind == SqlTokenKind.Operator && text[list[prevIdx].Start] == '.')
            {
                var pkgIdx = PreviousSignificant(list, prevIdx);
                if (pkgIdx < 0 || !IsNameToken(list[pkgIdx].Kind))
                    continue;

                var beforePkgIdx = PreviousSignificant(list, pkgIdx);
                if (IsDeclarationContext(text, list, beforePkgIdx))
                    continue;

                var (pkgName, pkgQuoted) = ExtractName(text, list[pkgIdx]);
                var package = FindMatch(outline.Packages.Where(p => !p.IsSystem), p => p.Name, pkgName, pkgQuoted);
                if (package is null)
                    continue;

                routine = FindMatch(
                    outline.Routines.Where(r => !r.IsSystem && string.Equals(r.Package, package.Name, StringComparison.Ordinal)),
                    r => r.Name,
                    name,
                    quoted);
            }
            else
            {
                if (IsDeclarationContext(text, list, prevIdx))
                    continue;

                var prevWord = WordOf(text, list, prevIdx);
                var preferProcedure = prevWord is "PROCEDURE" or "FROM" or "JOIN";
                routine = ResolveStandalone(outline, name, quoted, preferProcedure);
            }

            if (routine is null)
                continue;

            var activeIndex = frame.CommaCount < routine.Inputs.Count ? frame.CommaCount : -1;
            return new SqlParameterInfoResult(
                routine,
                string.IsNullOrEmpty(routine.Package) ? null : routine.Package,
                activeIndex,
                frame.OpenOffset);
        }

        return null;
    }

    private static OutlineRoutine? ResolveStandalone(SchemaOutline outline, string name, bool quoted, bool preferProcedure)
    {
        var firstKind = preferProcedure ? OutlineRoutineKind.Procedure : OutlineRoutineKind.Function;
        var secondKind = preferProcedure ? OutlineRoutineKind.Function : OutlineRoutineKind.Procedure;

        return FindStandalone(outline, firstKind, name, quoted)
            ?? FindStandalone(outline, secondKind, name, quoted);
    }

    private static OutlineRoutine? FindStandalone(SchemaOutline outline, OutlineRoutineKind kind, string name, bool quoted) =>
        FindMatch(
            outline.Routines.Where(r => !r.IsSystem && r.Kind == kind && string.IsNullOrEmpty(r.Package)),
            r => r.Name,
            name,
            quoted);

    private static bool IsInsideCommentOrString(string text, IReadOnlyList<SqlToken> tokens, int caret)
    {
        foreach (var token in tokens)
        {
            if (caret < token.Start)
                break;

            if (token.Kind == SqlTokenKind.Comment)
            {
                if (caret > token.Start && caret < token.End)
                    return true;
                if (caret == token.End)
                {
                    if (text[token.Start] == '-')
                        return true;
                    if (!text.AsSpan(token.Start, token.Length).EndsWith("*/") || token.Length < 4)
                        return true;
                }
            }
            else if (token.Kind == SqlTokenKind.String)
            {
                if (caret > token.Start && caret < token.End)
                    return true;
                if (caret == token.End && !IsClosedString(text, token))
                    return true;
            }
        }

        return false;
    }

    private static bool IsClosedString(string text, SqlToken token)
    {
        var open = text.IndexOf('\'', token.Start, token.Length);
        if (open < 0 || token.End - 1 <= open || text[token.End - 1] != '\'')
            return false;
        var quotes = 0;
        for (var i = token.End - 1; i > open && text[i] == '\''; i--)
            quotes++;
        return quotes % 2 == 1;
    }

    private static bool IsDeclarationContext(string text, IReadOnlyList<SqlToken> tokens, int keywordIndex)
    {
        if (keywordIndex < 0)
            return false;

        var kw = WordOf(text, tokens, keywordIndex);
        if (kw is not ("PROCEDURE" or "FUNCTION"))
            return false;

        var prev = PreviousSignificant(tokens, keywordIndex);
        var prevWord = WordOf(text, tokens, prev);
        return prevWord is "CREATE" or "ALTER" or "RECREATE" or "DECLARE" or "OR";
    }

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

    private static string? WordOf(string text, IReadOnlyList<SqlToken> tokens, int index)
    {
        if (index < 0)
            return null;
        var token = tokens[index];
        return token.Kind is SqlTokenKind.Identifier or SqlTokenKind.Keyword or SqlTokenKind.Type or SqlTokenKind.BuiltIn or SqlTokenKind.Function
            ? SqlLexer.Word(text, token)
            : null;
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
}
