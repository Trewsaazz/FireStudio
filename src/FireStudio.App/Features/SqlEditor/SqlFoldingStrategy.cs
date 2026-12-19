using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Folding;

namespace FireStudio.App.Features.SqlEditor;

public static class SqlFoldingStrategy
{
    public static IReadOnlyList<NewFolding> CreateFoldings(TextDocument document)
    {
        var text = document.Text;
        if (string.IsNullOrEmpty(text))
            return [];

        var tokens = SqlLexer.Tokenize(text);
        if (tokens.Count == 0)
            return [];

        var foldings = new List<NewFolding>();
        var blockStarts = new HashSet<int>();
        var blocks = new Stack<(string Word, int StartOffset, int StartLine)>();
        var statementStartOffset = -1;
        var statementStartLine = -1;

        foreach (var token in tokens)
        {
            if (token.Kind == SqlTokenKind.Comment)
            {
                if (token.Length >= 4 && text[token.Start] == '/' && text[token.Start + 1] == '*')
                {
                    var startLine = document.GetLineByOffset(token.Start).LineNumber;
                    var endLine = document.GetLineByOffset(token.End).LineNumber;
                    if (endLine > startLine)
                        foldings.Add(new NewFolding(token.Start, token.End) { Name = "/* … */" });
                }
                continue;
            }

            if (statementStartOffset < 0)
            {
                statementStartOffset = token.Start;
                statementStartLine = document.GetLineByOffset(token.Start).LineNumber;
            }

            if (token.Kind == SqlTokenKind.Keyword)
            {
                var word = SqlLexer.Word(text, token);
                if (word is "BEGIN" or "CASE")
                {
                    var line = document.GetLineByOffset(token.Start).LineNumber;
                    blocks.Push((word, token.Start, line));
                    continue;
                }

                if (word == "END" && blocks.Count > 0)
                {
                    var open = blocks.Pop();
                    var endLine = document.GetLineByOffset(token.End).LineNumber;
                    if (endLine > open.StartLine)
                    {
                        foldings.Add(new NewFolding(open.StartOffset, token.End) { Name = $"{open.Word} … END" });
                        blockStarts.Add(open.StartOffset);
                    }
                    continue;
                }
            }

            if (token.Kind == SqlTokenKind.Operator && text[token.Start] == ';')
            {
                if (blocks.Count == 0 && statementStartOffset >= 0 && !blockStarts.Contains(statementStartOffset))
                {
                    var endLine = document.GetLineByOffset(token.End).LineNumber;
                    if (endLine - statementStartLine >= 2)
                        foldings.Add(new NewFolding(statementStartOffset, token.End));
                }
                statementStartOffset = -1;
                statementStartLine = -1;
            }
        }

        foldings.Sort((a, b) => a.StartOffset.CompareTo(b.StartOffset));
        return foldings;
    }
}
