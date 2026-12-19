using ICSharpCode.AvalonEdit.Document;

namespace FireStudio.App.Features.SqlEditor;

public static class SqlAutoClose
{
    public static bool TryHandleChar(
        TextDocument document,
        int selectionStart,
        int selectionLength,
        char typed,
        out int newCaretOffset)
    {
        newCaretOffset = selectionStart;
        if (typed is not ('(' or ')' or '\'' or '"'))
            return false;

        if (selectionLength > 0)
        {
            if (typed is '(' or '\'' or '"')
            {
                var close = typed == '(' ? ')' : typed;
                var selected = document.GetText(selectionStart, selectionLength);
                document.Replace(selectionStart, selectionLength, $"{typed}{selected}{close}");
                newCaretOffset = selectionStart + selectionLength + 2;
                return true;
            }
            return false;
        }

        if (typed is ')' or '\'' or '"'
            && selectionStart < document.TextLength
            && document.GetCharAt(selectionStart) == typed)
        {
            newCaretOffset = selectionStart + 1;
            return true;
        }

        if (typed is '(' or '\'' or '"')
        {
            if (selectionStart < document.TextLength)
            {
                var next = document.GetCharAt(selectionStart);
                if (!char.IsWhiteSpace(next) && next is not (',' or ';' or ')' or '.'))
                    return false;
            }

            if (typed is '\'' or '"' && selectionStart > 0)
            {
                var prev = document.GetCharAt(selectionStart - 1);
                if (char.IsLetterOrDigit(prev) || prev == '_' || prev == '$' || prev == typed)
                    return false;
            }

            var close = typed == '(' ? ')' : typed;
            document.Insert(selectionStart, $"{typed}{close}");
            newCaretOffset = selectionStart + 1;
            return true;
        }

        return false;
    }

    public static bool TryHandleBackspace(TextDocument document, int caretOffset, int selectionLength)
    {
        if (selectionLength != 0 || caretOffset <= 0 || caretOffset >= document.TextLength)
            return false;

        var left = document.GetCharAt(caretOffset - 1);
        var right = document.GetCharAt(caretOffset);
        if ((left == '(' && right == ')') || (left == '\'' && right == '\'') || (left == '"' && right == '"'))
        {
            document.Remove(caretOffset - 1, 2);
            return true;
        }

        return false;
    }
}
