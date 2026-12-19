using FireStudio.App.Features.Scripts;
using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Features.SavedQueries;

public static class SavedQueryClassifier
{
    public static SavedQuerySafetyKind Classify(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return SavedQuerySafetyKind.ReadOnly;

        var statements = SqlScript.Split(sql);
        if (statements.Count == 0)
            return SavedQuerySafetyKind.ReadOnly;

        var safety = SqlExecutionGuard.CheckSafety(statements, isProduction: true, warnUnsafeDml: true);
        if (safety.Kind is SqlSafetyWarningKind.ProductionDrop or SqlSafetyWarningKind.ProductionUnguardedDml)
            return SavedQuerySafetyKind.Destructive;

        var hasWrite = false;
        foreach (var statement in statements)
        {
            var tokens = SqlLexer.Tokenize(statement.Text);
            var firstKeyword = FirstKeyword(statement.Text, tokens);
            if (firstKeyword is null)
                continue;

            if (firstKeyword is "DROP" or "ALTER" or "TRUNCATE" or "RECREATE")
                return SavedQuerySafetyKind.Destructive;

            if (firstKeyword is "INSERT" or "UPDATE" or "DELETE" or "MERGE" or "EXECUTE" or "CREATE" or "GRANT" or "REVOKE" or "COMMENT")
                hasWrite = true;
            else if (firstKeyword is not ("SELECT" or "WITH"))
                hasWrite = true;
        }

        return hasWrite ? SavedQuerySafetyKind.Write : SavedQuerySafetyKind.ReadOnly;
    }

    public static IReadOnlyList<SavedQueryParameter> ReconcileParameters(string sql, IReadOnlyList<SavedQueryParameter>? existing)
    {
        var statements = SqlScript.Split(sql ?? string.Empty);
        var names = SqlExecutionGuard.ExtractNamedParameters(statements);
        if (names.Count == 0)
            return [];

        var byName = new Dictionary<string, SavedQueryParameter>(StringComparer.OrdinalIgnoreCase);
        if (existing is not null)
        {
            foreach (var item in existing)
            {
                if (!string.IsNullOrWhiteSpace(item.Name) && !byName.ContainsKey(item.Name))
                    byName[item.Name] = item;
            }
        }

        var result = new List<SavedQueryParameter>(names.Count);
        foreach (var name in names)
        {
            result.Add(byName.TryGetValue(name, out var prev)
                ? prev with { Name = name }
                : new SavedQueryParameter(name));
        }

        return result;
    }

    public static string NormalizeFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return string.Empty;

        var segments = folder
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return string.Join('/', segments);
    }

    public static IReadOnlyList<string> NormalizeTags(IEnumerable<string>? tags)
    {
        if (tags is null)
            return [];

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in tags)
        {
            var trimmed = tag.Trim();
            if (trimmed.Length > 0 && seen.Add(trimmed))
                result.Add(trimmed);
        }

        return result;
    }

    private static string? FirstKeyword(string text, IReadOnlyList<SqlToken> tokens)
    {
        foreach (var token in tokens)
        {
            if (token.Kind == SqlTokenKind.Comment)
                continue;
            return token.Kind == SqlTokenKind.Keyword ? SqlLexer.Word(text, token) : null;
        }
        return null;
    }
}
