using FireStudio.App.Features.Preferences;
using ICSharpCode.AvalonEdit.Document;

namespace FireStudio.App.Features.SqlEditor;

public static class SqlLiveKeywordCasing
{
    public static bool IsDelimiter(string text) =>
        text.Length > 0 && (char.IsWhiteSpace(text[0]) || text[0] is '(' or ')' or ',' or ';' or '.');

    public static bool TryCaseWordBeforeOffset(TextDocument document, int delimiterOffset, KeywordCase keywordCase)
    {
        if (keywordCase == KeywordCase.AsTyped || delimiterOffset <= 0 || delimiterOffset > document.TextLength)
            return false;

        var prefix = document.GetText(0, delimiterOffset);
        var tokens = SqlLexer.Tokenize(prefix);
        if (tokens.Count == 0)
            return false;

        var last = tokens[^1];
        if (last.End != delimiterOffset)
            return false;

        if (last.Kind is not (SqlTokenKind.Keyword or SqlTokenKind.Type or SqlTokenKind.BuiltIn))
            return false;

        var original = prefix.Substring(last.Start, last.Length);
        var target = keywordCase == KeywordCase.Upper
            ? original.ToUpperInvariant()
            : original.ToLowerInvariant();

        if (string.Equals(original, target, StringComparison.Ordinal))
            return false;

        document.Replace(last.Start, last.Length, target);
        return true;
    }
}
