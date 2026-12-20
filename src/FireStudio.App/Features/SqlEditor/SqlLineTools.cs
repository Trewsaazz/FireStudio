using System.Text;
using ICSharpCode.AvalonEdit.Document;

namespace FireStudio.App.Features.SqlEditor;

internal enum SqlLineCommand { Duplicate, MoveUp, MoveDown, Join, Sort, UpperCase, LowerCase }

internal sealed record SqlLineEdit(int Anchor, int Caret, IReadOnlyList<int> Bookmarks);

// Every operation changes the document in one edit, preserving the existing line delimiters and
// returning the new selection and bookmark locations to the shared editor.
internal static class SqlLineTools
{
    public static SqlLineEdit Apply(TextDocument document, int anchor, int caret, IReadOnlyList<int> bookmarks, SqlLineCommand command)
    {
        var start = Math.Min(anchor, caret);
        var end = Math.Max(anchor, caret);
        var unchanged = new SqlLineEdit(anchor, caret, bookmarks);
        var lines = SqlEditing.SelectedLines(document, start, end);
        var first = lines[0];
        var last = lines[^1];
        var block = document.GetText(first.Offset, last.EndOffset - first.Offset);
        var trailingSelection = end > last.EndOffset;

        SqlLineEdit SelectBlock(int offset, int length, IReadOnlyList<int> nextBookmarks)
        {
            if (start == end)
            {
                var position = offset + Math.Min(caret - first.Offset, length);
                return new SqlLineEdit(position, position, nextBookmarks);
            }
            return anchor > caret ? new SqlLineEdit(offset + length, offset, nextBookmarks)
                : new SqlLineEdit(offset, offset + length, nextBookmarks);
        }

        SqlLineEdit ShiftSelection(int shift, int delimiterLength, IReadOnlyList<int> nextBookmarks)
        {
            int Move(int position) => position + shift + (trailingSelection && position == end ? delimiterLength - last.DelimiterLength : 0);
            return new SqlLineEdit(Move(anchor), Move(caret), nextBookmarks);
        }

        switch (command)
        {
            case SqlLineCommand.Duplicate:
            {
                var delimiter = last.DelimiterLength == 0 ? TextUtilities.GetNewLineFromDocument(document, last.LineNumber)
                    : document.GetText(last.EndOffset, last.DelimiterLength);
                var result = ShiftSelection(block.Length + delimiter.Length, last.DelimiterLength,
                    bookmarks.Select(line => line > last.LineNumber ? line + lines.Count : line).ToArray());
                document.Insert(last.EndOffset, delimiter + block);
                return result;
            }
            case SqlLineCommand.MoveUp:
            {
                if (first.PreviousLine is not { } previous)
                    return unchanged;
                var delimiter = document.GetText(previous.EndOffset, previous.DelimiterLength);
                var previousText = document.GetText(previous.Offset, previous.Length);
                var mapped = bookmarks.Select(line => line == previous.LineNumber ? last.LineNumber
                    : line >= first.LineNumber && line <= last.LineNumber ? line - 1 : line).ToArray();
                var result = ShiftSelection(-previous.TotalLength, previous.DelimiterLength, mapped);
                document.Replace(previous.Offset, last.EndOffset - previous.Offset, block + delimiter + previousText);
                return result;
            }
            case SqlLineCommand.MoveDown:
            {
                if (last.NextLine is not { } next)
                    return unchanged;
                var delimiter = document.GetText(last.EndOffset, last.DelimiterLength);
                var nextText = document.GetText(next.Offset, next.Length);
                var mapped = bookmarks.Select(line => line == next.LineNumber ? first.LineNumber
                    : line >= first.LineNumber && line <= last.LineNumber ? line + 1 : line).ToArray();
                var result = ShiftSelection(next.Length + delimiter.Length, next.DelimiterLength, mapped);
                document.Replace(first.Offset, next.EndOffset - first.Offset, nextText + delimiter + block);
                return result;
            }
            case SqlLineCommand.Join:
            {
                if (lines.Count == 1 && last.NextLine is { } next)
                {
                    lines.Add(next);
                    last = next;
                    trailingSelection = false;
                }
                if (lines.Count == 1)
                    return unchanged;
                var parts = lines.Select((line, index) =>
                {
                    var text = document.GetText(line.Offset, line.Length);
                    if (index > 0) text = text.TrimStart(' ', '\t');
                    if (index < lines.Count - 1) text = text.TrimEnd(' ', '\t');
                    return text;
                }).Where(text => text.Length > 0);
                var joined = string.Join(" ", parts);
                var mapped = bookmarks.Select(line => line >= first.LineNumber && line <= last.LineNumber ? first.LineNumber
                    : line > last.LineNumber ? line - lines.Count + 1 : line).Distinct().ToArray();
                var result = SelectBlock(first.Offset, joined.Length + (trailingSelection ? last.DelimiterLength : 0), mapped);
                document.Replace(first.Offset, last.EndOffset - first.Offset, joined);
                return result;
            }
            case SqlLineCommand.Sort:
            {
                if (lines.Count == 1)
                    return unchanged;
                var sorted = lines.Select(line => (line.LineNumber, Text: document.GetText(line.Offset, line.Length)))
                    .OrderBy(item => item.Text, StringComparer.OrdinalIgnoreCase).ToArray();
                var buffer = new StringBuilder();
                for (var index = 0; index < sorted.Length; index++)
                {
                    buffer.Append(sorted[index].Text);
                    if (index < sorted.Length - 1)
                        buffer.Append(document.GetText(lines[index].EndOffset, lines[index].DelimiterLength));
                }
                var newText = buffer.ToString();
                var lineMap = sorted.Select((line, index) => (line.LineNumber, Target: first.LineNumber + index))
                    .ToDictionary(item => item.LineNumber, item => item.Target);
                var mapped = bookmarks.Select(line => lineMap.GetValueOrDefault(line, line)).ToArray();
                var result = SelectBlock(first.Offset, newText.Length + (trailingSelection ? last.DelimiterLength : 0), mapped);
                if (newText != block)
                    document.Replace(first.Offset, block.Length, newText);
                return result;
            }
            case SqlLineCommand.UpperCase:
            case SqlLineCommand.LowerCase:
            {
                var offset = start == end ? first.Offset : start;
                var length = start == end ? first.Length : end - start;
                var oldText = document.GetText(offset, length);
                var converted = command == SqlLineCommand.UpperCase ? oldText.ToUpperInvariant() : oldText.ToLowerInvariant();
                if (converted == oldText)
                    return unchanged;
                document.Replace(offset, length, converted);
                return SelectBlock(offset, converted.Length, bookmarks);
            }
            default:
                return unchanged;
        }
    }
}
