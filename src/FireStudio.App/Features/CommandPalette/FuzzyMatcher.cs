namespace FireStudio.App.Features.CommandPalette;

/// <summary>
/// Scores query strings against candidate labels for the command palette and quick open.
/// </summary>
public static class FuzzyMatcher
{
    public static int? Score(string? query, string primary, string? secondary = null)
    {
        if (string.IsNullOrWhiteSpace(query))
            return 0;

        var total = 0;
        var tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (var token in tokens)
        {
            var primaryScore = ScoreToken(token, primary);
            var secondaryScore = string.IsNullOrEmpty(secondary) ? null : ScoreToken(token, secondary);

            if (primaryScore is null && secondaryScore is null)
                return null;

            total += primaryScore is { } p
                ? p
                : Math.Max(1, secondaryScore!.Value / 2);
        }

        return total;
    }

    private static int? ScoreToken(string token, string target)
    {
        if (string.IsNullOrEmpty(target))
            return null;

        if (string.Equals(token, target, StringComparison.OrdinalIgnoreCase))
            return 1000;

        if (target.StartsWith(token, StringComparison.OrdinalIgnoreCase))
            return 700 - Math.Min(150, target.Length - token.Length);

        var containsIndex = target.IndexOf(token, StringComparison.OrdinalIgnoreCase);
        if (containsIndex >= 0)
        {
            return IsWordBoundary(target, containsIndex)
                ? 500 - Math.Min(150, containsIndex)
                : 300 - Math.Min(150, containsIndex);
        }

        var score = 100;
        var searchFrom = 0;
        var previousMatch = -2;

        for (var i = 0; i < token.Length; i++)
        {
            var ch = token[i];
            var found = IndexOfIgnoreCase(target, ch, searchFrom);
            if (found < 0)
                return null;

            if (found == previousMatch + 1)
                score += 15;
            else if (previousMatch >= 0)
                score -= Math.Min(10, found - previousMatch - 1);

            if (IsWordBoundary(target, found))
                score += 25;

            previousMatch = found;
            searchFrom = found + 1;
        }

        return Math.Max(1, score - Math.Min(40, target.Length - token.Length));
    }

    private static int IndexOfIgnoreCase(string target, char ch, int startIndex)
    {
        var upper = char.ToUpperInvariant(ch);
        for (var i = startIndex; i < target.Length; i++)
        {
            if (char.ToUpperInvariant(target[i]) == upper)
                return i;
        }

        return -1;
    }

    private static bool IsWordBoundary(string text, int index)
    {
        if (index == 0)
            return true;

        var prev = text[index - 1];
        if (prev is '_' or '.' or ' ' or '/' or '\\' or '-' or ':')
            return true;

        return char.IsLower(prev) && char.IsUpper(text[index]);
    }
}
