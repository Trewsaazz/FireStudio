using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;

namespace FireStudio.App.Features.SqlEditor;

// Keep the primary caret and selection native. In particular, never turn disjoint selections into
// one contiguous SQL selection that the Run command could execute.
internal sealed class SqlMultiCursor(SqlTextEditor editor) : IBackgroundRenderer
{
    internal readonly record struct Range(int Anchor, int Caret)
    {
        public int Start => Math.Min(Anchor, Caret);
        public int End => Math.Max(Anchor, Caret);
        public int Length => End - Start;
    }

    private List<Range> _ranges = [];
    private bool _changing;
    private TextDocument Document => editor.Document;
    public bool IsActive => _ranges.Count > 1;
    public IReadOnlyList<Range> Ranges => _ranges;
    public KnownLayer Layer => KnownLayer.Selection;
    public event EventHandler? Changed;

    public void Attach()
    {
        editor.TextArea.TextView.BackgroundRenderers.Add(this);
        editor.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (HandleKey(key, Keyboard.Modifiers))
                e.Handled = true;
        };
        editor.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Alt) && !editor.IsReadOnly
                && editor.GetPositionFromPoint(e.GetPosition(editor)) is { } position)
            {
                AddCursor(Document.GetOffset(position.Location));
                editor.TextArea.Focus();
                e.Handled = true;
            }
            else
                Clear();
        };
        editor.TextArea.Caret.PositionChanged += (_, _) => Clear();
        editor.TextArea.SelectionChanged += (_, _) => Clear();
        editor.DocumentChanged += (_, _) => Clear();
        CommandManager.AddPreviewExecutedHandler(editor, OnExecuted);
        CommandManager.AddPreviewCanExecuteHandler(editor, OnCanExecute);
    }

    public void Clear()
    {
        if (_changing || !IsActive)
            return;
        _ranges = [];
        Refresh();
    }

    private void Refresh()
    {
        editor.TextArea.TextView.InvalidateLayer(Layer);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private List<Range> CurrentRanges()
    {
        if (IsActive)
            return [.. _ranges];
        var start = editor.SelectionStart;
        var end = start + editor.SelectionLength;
        return [new Range(editor.CaretOffset == start ? end : start, editor.CaretOffset)];
    }

    private void SetRanges(List<Range> ranges)
    {
        var wasChanging = _changing;
        _changing = true;
        try
        {
            var primary = ranges[0];
            _ranges = ranges.Count > 1 ? ranges : [];
            using (editor.TextArea.AllowCaretOutsideSelection())
            {
                editor.TextArea.Selection = Selection.Create(editor.TextArea, primary.Anchor, primary.Caret);
                editor.CaretOffset = primary.Caret;
            }
        }
        finally { _changing = wasChanging; }
        Refresh();
    }

    public void AddCursor(int offset)
    {
        if (editor.IsReadOnly || editor.Document is null || offset < 0 || offset > Document.TextLength
            || editor.TextArea.Selection is RectangleSelection)
            return;
        var ranges = CurrentRanges();
        var existing = ranges.FindIndex(r => r.Start <= offset && r.End >= offset);
        if (existing == 0)
            return;
        if (existing > 0)
            ranges.RemoveAt(existing);
        else
            ranges.Add(new Range(offset, offset));
        SetRanges(ranges);
    }

    public void AddCursorOnLine(int direction)
    {
        if (editor.IsReadOnly || editor.Document is null || editor.TextArea.Selection is RectangleSelection)
            return;
        var ranges = CurrentRanges();
        var edge = direction < 0 ? ranges.MinBy(r => r.Caret) : ranges.MaxBy(r => r.Caret);
        var location = Document.GetLocation(edge.Caret);
        var lineNumber = location.Line + direction;
        if (lineNumber < 1 || lineNumber > Document.LineCount)
            return;
        var line = Document.GetLineByNumber(lineNumber);
        AddCursor(line.Offset + Math.Min(Document.GetLocation(ranges[0].Caret).Column - 1, line.Length));
    }

    private static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

    public void SelectOccurrences(bool all)
    {
        if (editor.IsReadOnly || editor.Document is null || editor.TextArea.Selection is RectangleSelection)
            return;
        var ranges = CurrentRanges();
        var primary = ranges[0];
        if (primary.Length == 0)
        {
            var start = primary.Caret;
            var end = start;
            while (start > 0 && IsNamePart(Document.GetCharAt(start - 1))) start--;
            while (end < Document.TextLength && IsNamePart(Document.GetCharAt(end))) end++;
            if (start == end)
                return;
            primary = new Range(start, end);
            ranges = [primary];
            if (!all)
            {
                SetRanges(ranges);
                return;
            }
        }
        var text = Document.Text;
        var word = text.Substring(primary.Start, primary.Length);
        if (all)
            ranges = [primary];
        var name = word.All(IsNamePart);
        bool IsMatch(int start) => !name || (start == 0 || !IsNamePart(text[start - 1]))
            && (start + word.Length == text.Length || !IsNamePart(text[start + word.Length]));

        var matches = new List<Range>();
        for (var start = text.IndexOf(word, StringComparison.Ordinal); start >= 0;
             start = text.IndexOf(word, start + word.Length, StringComparison.Ordinal))
        {
            if (IsMatch(start) && ranges.All(r => r.End <= start || r.Start >= start + word.Length))
                matches.Add(new Range(start, start + word.Length));
        }
        if (all)
            ranges.AddRange(matches);
        else if (matches.Count > 0)
        {
            var after = ranges[^1].End;
            ranges.Add(matches.FirstOrDefault(r => r.Start >= after, matches[0]));
        }
        SetRanges(Normalize(ranges));
    }

    // Merge ranges that collide when cursors move or expand for deletion. Preserve the active
    // range as the first entry, even when it was merged with one of its neighbors.
    private static List<Range> Normalize(List<Range> ranges)
    {
        var primary = ranges[0];
        var merged = new List<Range>();
        foreach (var range in ranges.OrderBy(r => r.Start).ThenBy(r => r.End))
        {
            if (merged.Count == 0 || range.Start > merged[^1].End
                || range.Start == merged[^1].End && range.Length > 0 && merged[^1].Length > 0)
                merged.Add(range);
            else
                merged[^1] = new Range(merged[^1].Start, Math.Max(merged[^1].End, range.End));
        }
        var index = merged.FindIndex(r => r.Start <= primary.Start && r.End >= primary.End);
        var active = merged[index];
        if (primary.Anchor > primary.Caret)
            active = new Range(active.End, active.Start);
        merged.RemoveAt(index);
        merged.Insert(0, active);
        return merged;
    }

    public bool Insert(string text)
    {
        if (!IsActive || editor.IsReadOnly)
            return false;
        Replace(_ranges, _ => text);
        return true;
    }

    public bool ToggleComments()
    {
        if (!IsActive || editor.IsReadOnly)
            return false;
        EditLines(lines => SqlEditing.ToggleLineComments(Document, lines));
        return true;
    }

    private void EditLines(Action<List<DocumentLine>> edit)
    {
        var lines = _ranges.SelectMany(r => SqlEditing.SelectedLines(Document, r.Start, r.End))
            .Distinct().OrderBy(line => line.LineNumber).ToList();
        TextAnchor Anchor(int offset)
        {
            var anchor = Document.CreateAnchor(offset);
            anchor.MovementType = AnchorMovementType.AfterInsertion;
            anchor.SurviveDeletion = true;
            return anchor;
        }
        var anchors = _ranges.Select(r => (Start: Anchor(r.Anchor), End: Anchor(r.Caret))).ToList();
        _changing = true;
        try
        {
            using (Document.RunUpdate())
            {
                edit(lines);
                SetRanges(Normalize(anchors.Select(a => new Range(a.Start.Offset, a.End.Offset)).ToList()));
            }
        }
        finally { _changing = false; }
    }

    private void IndentLines(bool reverse) => EditLines(lines =>
    {
        var size = editor.Options.IndentationSize;
        foreach (var line in lines.AsEnumerable().Reverse())
        {
            if (!reverse)
            {
                Document.Insert(line.Offset, editor.Options.ConvertTabsToSpaces ? new string(' ', size) : "\t");
                continue;
            }
            var length = 0;
            while (length < Math.Min(line.Length, size) && Document.GetCharAt(line.Offset + length) == ' ')
                length++;
            if (length < line.Length && length < size && Document.GetCharAt(line.Offset + length) == '\t')
                length++;
            Document.Remove(line.Offset, length);
        }
    });

    private void Replace(List<Range> ranges, Func<Range, string> replacement)
    {
        ranges = Normalize(ranges);
        var primary = ranges[0];
        var edits = ranges.OrderBy(r => r.Start).Select(r => (Range: r, Text: replacement(r))).ToList();
        var result = new List<Range>();
        var shift = 0;
        _changing = true;
        try
        {
            using (Document.RunUpdate())
            {
                foreach (var edit in edits.AsEnumerable().Reverse())
                    Document.Replace(edit.Range.Start, edit.Range.Length, edit.Text);
                foreach (var edit in edits)
                {
                    var offset = edit.Range.Start + shift + edit.Text.Length;
                    var next = new Range(offset, offset);
                    if (edit.Range == primary) result.Insert(0, next);
                    else result.Add(next);
                    shift += edit.Text.Length - edit.Range.Length;
                }
                SetRanges(Normalize(result));
            }
        }
        finally { _changing = false; }
    }

    private int Horizontal(int offset, int direction, bool word)
    {
        var next = TextUtilities.GetNextCaretPosition(Document, offset,
            direction < 0 ? LogicalDirection.Backward : LogicalDirection.Forward,
            word ? CaretPositioningMode.WordStartOrSymbol : CaretPositioningMode.Normal);
        return next < 0 ? direction < 0 ? 0 : Document.TextLength : next;
    }

    private void Delete(int direction, bool word)
    {
        var ranges = _ranges.Select(r => r.Length == 0 ? new Range(r.Caret, Horizontal(r.Caret, direction, word)) : r).ToList();
        Replace(ranges, _ => "");
    }

    private void Move(Key key, ModifierKeys modifiers)
    {
        var extend = modifiers.HasFlag(ModifierKeys.Shift);
        var word = modifiers.HasFlag(ModifierKeys.Control);
        int Destination(Range r)
        {
            if (key is Key.Left or Key.Right)
            {
                var direction = key == Key.Left ? -1 : 1;
                if (!extend && r.Length > 0 && !word)
                    return direction < 0 ? r.Start : r.End;
                return Horizontal(r.Caret, direction, word);
            }
            var location = Document.GetLocation(r.Caret);
            var line = Document.GetLineByNumber(location.Line);
            if (key == Key.Home) return word ? 0 : line.Offset;
            if (key == Key.End) return word ? Document.TextLength : line.EndOffset;
            var target = location.Line + (key == Key.Up ? -1 : 1);
            if (target < 1 || target > Document.LineCount) return r.Caret;
            line = Document.GetLineByNumber(target);
            return line.Offset + Math.Min(location.Column - 1, line.Length);
        }
        SetRanges(Normalize(_ranges.Select(r =>
        {
            var next = Destination(r);
            return new Range(extend ? r.Anchor : next, next);
        }).ToList()));
    }

    internal bool HandleKey(Key key, ModifierKeys modifiers)
    {
        if (editor.IsReadOnly || editor.Document is null)
            return false;
        if (modifiers == (ModifierKeys.Control | ModifierKeys.Alt) && key is Key.Up or Key.Down)
        {
            AddCursorOnLine(key == Key.Up ? -1 : 1);
            return true;
        }
        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key is Key.M or Key.L)
        {
            SelectOccurrences(all: key == Key.L);
            return true;
        }
        if (!IsActive)
            return false;
        if (key == Key.Escape && modifiers == ModifierKeys.None)
        {
            Clear();
            return true;
        }
        if (key is Key.Back or Key.Delete && modifiers is ModifierKeys.None or ModifierKeys.Control)
        {
            Delete(key == Key.Back ? -1 : 1, modifiers == ModifierKeys.Control);
            return true;
        }
        if (key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End
            && (modifiers & ~(ModifierKeys.Control | ModifierKeys.Shift)) == 0)
        {
            Move(key, modifiers);
            return true;
        }
        if (key == Key.Enter && modifiers == ModifierKeys.None)
        {
            Replace(_ranges, r =>
            {
                var line = Document.GetLineByOffset(r.Start);
                var whitespace = TextUtilities.GetLeadingWhitespace(Document, line);
                return TextUtilities.GetNewLineFromDocument(Document, line.LineNumber)
                    + Document.GetText(whitespace.Offset, Math.Min(whitespace.Length, r.Start - line.Offset));
            });
            return true;
        }
        if (key == Key.Tab && modifiers is ModifierKeys.None or ModifierKeys.Shift)
        {
            if (modifiers == ModifierKeys.Shift || _ranges.Any(r => Document.GetLineByOffset(r.Start) != Document.GetLineByOffset(r.End)))
                IndentLines(reverse: modifiers == ModifierKeys.Shift);
            else
                Replace(_ranges, r => editor.Options.ConvertTabsToSpaces
                    ? new string(' ', editor.Options.IndentationSize - (Document.GetLocation(r.Start).Column - 1) % editor.Options.IndentationSize)
                    : "\t");
            return true;
        }
        return false;
    }

    private void OnCanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        if (!IsActive || editor.IsReadOnly)
            return;
        if (e.Command == ApplicationCommands.Copy || e.Command == ApplicationCommands.Cut || e.Command == ApplicationCommands.Paste)
        {
            e.CanExecute = true;
            e.Handled = true;
        }
    }

    private void OnExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (!IsActive || editor.IsReadOnly)
            return;
        if (e.Command == ApplicationCommands.Undo || e.Command == ApplicationCommands.Redo || e.Command == ApplicationCommands.SelectAll)
        {
            Clear();
            return;
        }
        if (e.Command != ApplicationCommands.Copy && e.Command != ApplicationCommands.Cut && e.Command != ApplicationCommands.Paste)
            return;
        e.Handled = true;
        try
        {
            if (e.Command == ApplicationCommands.Paste)
            {
                if (Clipboard.ContainsText()) Paste(Clipboard.GetText());
                return;
            }
            var ranges = _ranges.Where(r => r.Length > 0).OrderBy(r => r.Start).ToList();
            var cutRanges = _ranges;
            var copyLines = ranges.Count == 0;
            if (copyLines)
            {
                cutRanges = _ranges.Select(r =>
                {
                    var line = Document.GetLineByOffset(r.Caret);
                    return new Range(line.Offset, line.Offset + line.TotalLength);
                }).ToList();
                ranges = Normalize(cutRanges).OrderBy(r => r.Start).ToList();
            }
            var copied = string.Join(Environment.NewLine, ranges.Select(r => copyLines
                ? Document.GetText(r.Start, r.Length).TrimEnd('\r', '\n')
                : Document.GetText(r.Start, r.Length)));
            if (copied.Length == 0) return;
            Clipboard.SetText(copied);
            if (e.Command == ApplicationCommands.Cut)
                Replace(cutRanges, _ => "");
        }
        catch (ExternalException)
        {
            // A busy system clipboard must not cause a cut to delete text.
        }
    }

    internal void Paste(string text)
    {
        if (!IsActive || editor.IsReadOnly)
            return;
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        if (lines.Length != _ranges.Count)
        {
            Insert(text);
            return;
        }
        var perCursor = _ranges.OrderBy(r => r.Start).Zip(lines).ToDictionary(pair => pair.First, pair => pair.Second);
        Replace(_ranges, r => perCursor[r]);
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!IsActive || !textView.VisualLinesValid)
            return;
        var brush = editor.CaretBrush ?? editor.Foreground;
        var pen = new Pen(brush, 1);
        foreach (var range in _ranges.Skip(1))
        {
            if (range.Length > 0 && editor.SelectionBrush is { } selectionBrush)
            {
                var geometry = new BackgroundGeometryBuilder { AlignToWholePixels = true };
                geometry.AddSegment(textView, new TextSegment { StartOffset = range.Start, Length = range.Length });
                if (geometry.CreateGeometry() is { } selected)
                    drawingContext.DrawGeometry(selectionBrush, null, selected);
            }
            var line = Document.GetLineByOffset(range.Caret);
            if (textView.GetVisualLine(line.LineNumber) is not { } visual)
                continue;
            var column = visual.GetVisualColumn(range.Caret - visual.FirstDocumentLine.Offset);
            var top = visual.GetVisualPosition(column, VisualYPosition.TextTop) - textView.ScrollOffset;
            var bottom = visual.GetVisualPosition(column, VisualYPosition.TextBottom) - textView.ScrollOffset;
            drawingContext.DrawLine(pen, top, bottom);
        }
    }
}
