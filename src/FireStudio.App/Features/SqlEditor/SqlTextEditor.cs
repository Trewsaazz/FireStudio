using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.AvalonEdit.Search;

namespace FireStudio.App.Features.SqlEditor;

// AvalonEdit with Firebird SQL highlighting and the editor chrome of docs/theme.md, section 11:
// line numbers, the caret's line, the matching bracket and indent guides. Every colour is a
// dependency property that the theme's style (Theming/Controls/SqlEditor.xaml) sets with
// DynamicResource, so switching themes repaints the text at once. Ctrl+/ comments lines in and
// out; Ctrl+F and F3 search.
public sealed class SqlTextEditor : TextEditor
{
    private List<SqlToken>? _tokens;
    private (int Open, int Close)? _brackets;
    private TextSegmentCollection<ProblemSegment>? _problems;
    private readonly ToolTip _problemTip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };

    public SqlTextEditor()
    {
        ShowLineNumbers = true;
        WordWrap = false;
        Options.ConvertTabsToSpaces = true;
        Options.IndentationSize = 4;
        Options.HighlightCurrentLine = true;
        Options.EnableHyperlinks = false;
        Options.EnableEmailHyperlinks = false;
        Options.EnableRectangularSelection = true;

        // Line numbers with room around them, without AvalonEdit's dotted separator.
        ReplaceLineNumberSeparator();

        var view = TextArea.TextView;
        view.LineTransformers.Add(new Colorizer(this));
        view.BackgroundRenderers.Add(new IndentGuides(this));
        view.BackgroundRenderers.Add(new Markers(this));

        SearchPanel = SearchPanel.Install(this);
        // Install sets its own marker colour, which a style cannot override.
        SearchPanel.SetResourceReference(SearchPanel.MarkerBrushProperty, "Brush.Editor.SearchMatch");

        TextArea.Caret.PositionChanged += (_, _) => FindBrackets();
        DocumentChanged += (_, _) => WatchDocument();
        WatchDocument();

        var toggleComment = new RoutedCommand();
        CommandBindings.Add(new CommandBinding(toggleComment, (_, _) => ToggleComment()));
        InputBindings.Add(new KeyBinding(toggleComment, Key.OemQuestion, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(toggleComment, Key.Divide, ModifierKeys.Control));

        // F8 / Shift+F8: the next or previous problem the syntax check found.
        var nextProblem = new RoutedCommand();
        var previousProblem = new RoutedCommand();
        CommandBindings.Add(new CommandBinding(nextProblem, (_, _) => GoToProblem(forward: true)));
        CommandBindings.Add(new CommandBinding(previousProblem, (_, _) => GoToProblem(forward: false)));
        InputBindings.Add(new KeyBinding(nextProblem, Key.F8, ModifierKeys.None));
        InputBindings.Add(new KeyBinding(previousProblem, Key.F8, ModifierKeys.Shift));

        // Hovering over a problem shows Firebird's message.
        _problemTip.SetResourceReference(StyleProperty, typeof(ToolTip));
        MouseHover += OnMouseHover;
        MouseHoverStopped += (_, _) => _problemTip.IsOpen = false;
    }

    // ---- Problems found by the syntax check ----

    // A problem's token, kept in step with edits; hidden once its statement is edited (until the
    // next check says again what is wrong with it).
    private sealed class ProblemSegment(SqlCheckProblem problem, TextAnchor statementStart, TextAnchor statementEnd) : TextSegment
    {
        public SqlCheckProblem Problem { get; } = problem;

        public TextAnchor StatementStart { get; } = statementStart;

        public TextAnchor StatementEnd { get; } = statementEnd;

        public bool IsHidden { get; set; }
    }

    // Shows what the syntax check found in the current text (offsets as of now), replacing what it
    // showed before.
    public void ShowProblems(IReadOnlyList<SqlCheckProblem> problems)
    {
        _problemTip.IsOpen = false;
        if (Document is not { } document)
            return;
        _problems = new TextSegmentCollection<ProblemSegment>(document);
        foreach (var problem in problems)
        {
            if (problem.Start < 0 || problem.Start + problem.Length > document.TextLength)
                continue;
            var start = document.CreateAnchor(Math.Clamp(problem.StatementStart, 0, document.TextLength));
            var end = document.CreateAnchor(Math.Clamp(problem.StatementEnd, 0, document.TextLength));
            end.MovementType = AnchorMovementType.AfterInsertion;
            _problems.Add(new ProblemSegment(problem, start, end) { StartOffset = problem.Start, Length = problem.Length });
        }
        TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
    }

    // The problems shown now, in text order, where they are now.
    public IReadOnlyList<(int Offset, int Length, string Message)> VisibleProblems =>
        _problems is null
            ? []
            : _problems.Where(segment => !segment.IsHidden).OrderBy(segment => segment.StartOffset)
                .Select(segment => (segment.StartOffset, segment.Length, segment.Problem.Message)).ToList();

    // Moves the caret to the next (or previous) problem shown, round to the first (or last).
    public void GoToProblem(bool forward)
    {
        var problems = VisibleProblems;
        if (problems.Count == 0)
            return;
        var caret = CaretOffset;
        var target = forward
            ? problems.FirstOrDefault(problem => problem.Offset > caret, problems[0])
            : problems.LastOrDefault(problem => problem.Offset < caret, problems[^1]);
        CaretOffset = target.Offset;
        TextArea.Caret.BringCaretToView();
        TextArea.Focus();
    }

    private void OnMouseHover(object sender, MouseEventArgs e)
    {
        if (_problems is null || GetPositionFromPoint(e.GetPosition(this)) is not { } position || Document is null)
            return;
        var offset = Document.GetOffset(position.Location);
        var problem = _problems.FindSegmentsContaining(offset).FirstOrDefault(segment => !segment.IsHidden);
        if (problem is null)
            return;
        _problemTip.PlacementTarget = this;
        _problemTip.Content = problem.Problem.Message;
        _problemTip.IsOpen = true;
        e.Handled = true;
    }

    private void HideEditedProblems(int changeOffset)
    {
        if (_problems is null)
            return;
        foreach (var segment in _problems)
        {
            if (!segment.IsHidden && segment.StatementStart.Offset <= changeOffset && changeOffset <= segment.StatementEnd.Offset)
                segment.IsHidden = true;
        }
    }

    public SearchPanel SearchPanel { get; }

    private void ReplaceLineNumberSeparator()
    {
        var margins = TextArea.LeftMargins;
        for (var i = margins.Count - 1; i >= 0; i--)
        {
            if (margins[i] is System.Windows.Shapes.Line)
                margins[i] = new FrameworkElement { Width = 12 };
        }
        margins.Insert(0, new FrameworkElement { Width = 8 });
    }

    // The tokens of the whole text, read again after each change (lexing is linear and fast).
    public IReadOnlyList<SqlToken> Tokens => _tokens ??= SqlLexer.Tokenize(Document?.Text ?? string.Empty);

    // Marks the token at this offset with a wavy underline (Firebird's error position), until the
    // text changes. Null for none.
    public int? ErrorOffset
    {
        get;
        set
        {
            field = value;
            TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
        }
    }

    // Comments the selected lines (or the caret's) out with "-- ", or back in when all of them
    // already are. One undo step.
    public void ToggleComment()
    {
        if (Document is null || IsReadOnly)
            return;
        var selection = TextArea.Selection;
        var (start, end) = selection.IsEmpty
            ? (CaretOffset, CaretOffset)
            : (selection.SurroundingSegment.Offset, selection.SurroundingSegment.EndOffset);
        SqlEditing.ToggleLineComments(Document, start, end);
    }

    private void WatchDocument()
    {
        _tokens = null;
        ErrorOffset = null;
        _problems = null;
        if (Document is not null)
        {
            Document.Changed -= OnDocumentChanged;
            Document.Changed += OnDocumentChanged;
        }
        FindBrackets();
    }

    private void OnDocumentChanged(object? sender, DocumentChangeEventArgs e)
    {
        _tokens = null;
        ErrorOffset = null;
        HideEditedProblems(e.Offset);
        // An opened or closed comment or string recolours everything after it.
        var view = TextArea.TextView;
        var length = Document.TextLength - e.Offset;
        if (length > 0)
            view.Redraw(e.Offset, length);
    }

    // The bracket next to the caret and its pair; brackets in strings and comments do not count.
    private void FindBrackets()
    {
        var previous = _brackets;
        _brackets = Document is null ? null : SqlEditing.MatchingBrackets(Document.Text, Tokens, CaretOffset);
        if (previous != _brackets)
            TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
    }

    // ---- Colours (set by the theme) ----

    public static readonly DependencyProperty KeywordBrushProperty = BrushProperty(nameof(KeywordBrush));
    public static readonly DependencyProperty TypeBrushProperty = BrushProperty(nameof(TypeBrush));
    public static readonly DependencyProperty FunctionBrushProperty = BrushProperty(nameof(FunctionBrush));
    public static readonly DependencyProperty StringBrushProperty = BrushProperty(nameof(StringBrush));
    public static readonly DependencyProperty NumberBrushProperty = BrushProperty(nameof(NumberBrush));
    public static readonly DependencyProperty CommentBrushProperty = BrushProperty(nameof(CommentBrush));
    public static readonly DependencyProperty ParameterBrushProperty = BrushProperty(nameof(ParameterBrush));
    public static readonly DependencyProperty OperatorBrushProperty = BrushProperty(nameof(OperatorBrush));
    public static readonly DependencyProperty ErrorBrushProperty = BrushProperty(nameof(ErrorBrush));
    public static readonly DependencyProperty BracketMatchBrushProperty = BrushProperty(nameof(BracketMatchBrush));
    public static readonly DependencyProperty IndentGuideBrushProperty = BrushProperty(nameof(IndentGuideBrush));

    public static readonly DependencyProperty CurrentLineBrushProperty = DependencyProperty.Register(
        nameof(CurrentLineBrush), typeof(Brush), typeof(SqlTextEditor),
        new PropertyMetadata(null, (d, e) =>
        {
            // The caret's line is a band without a border (a pen of the band's own colour, zero wide).
            var view = ((SqlTextEditor)d).TextArea.TextView;
            view.CurrentLineBackground = (Brush?)e.NewValue;
            view.CurrentLineBorder = new Pen((Brush?)e.NewValue, 0);
        }));

    public static readonly DependencyProperty SelectionBrushProperty = DependencyProperty.Register(
        nameof(SelectionBrush), typeof(Brush), typeof(SqlTextEditor),
        new PropertyMetadata(null, (d, e) => ((SqlTextEditor)d).TextArea.SelectionBrush = (Brush?)e.NewValue));

    public static readonly DependencyProperty CaretBrushProperty = DependencyProperty.Register(
        nameof(CaretBrush), typeof(Brush), typeof(SqlTextEditor),
        new PropertyMetadata(null, (d, e) => ((SqlTextEditor)d).TextArea.Caret.CaretBrush = (Brush?)e.NewValue));

    public Brush? KeywordBrush { get => (Brush?)GetValue(KeywordBrushProperty); set => SetValue(KeywordBrushProperty, value); }
    public Brush? TypeBrush { get => (Brush?)GetValue(TypeBrushProperty); set => SetValue(TypeBrushProperty, value); }
    public Brush? FunctionBrush { get => (Brush?)GetValue(FunctionBrushProperty); set => SetValue(FunctionBrushProperty, value); }
    public Brush? StringBrush { get => (Brush?)GetValue(StringBrushProperty); set => SetValue(StringBrushProperty, value); }
    public Brush? NumberBrush { get => (Brush?)GetValue(NumberBrushProperty); set => SetValue(NumberBrushProperty, value); }
    public Brush? CommentBrush { get => (Brush?)GetValue(CommentBrushProperty); set => SetValue(CommentBrushProperty, value); }
    public Brush? ParameterBrush { get => (Brush?)GetValue(ParameterBrushProperty); set => SetValue(ParameterBrushProperty, value); }
    public Brush? OperatorBrush { get => (Brush?)GetValue(OperatorBrushProperty); set => SetValue(OperatorBrushProperty, value); }
    public Brush? ErrorBrush { get => (Brush?)GetValue(ErrorBrushProperty); set => SetValue(ErrorBrushProperty, value); }
    public Brush? BracketMatchBrush { get => (Brush?)GetValue(BracketMatchBrushProperty); set => SetValue(BracketMatchBrushProperty, value); }
    public Brush? IndentGuideBrush { get => (Brush?)GetValue(IndentGuideBrushProperty); set => SetValue(IndentGuideBrushProperty, value); }
    public Brush? CurrentLineBrush { get => (Brush?)GetValue(CurrentLineBrushProperty); set => SetValue(CurrentLineBrushProperty, value); }
    public Brush? SelectionBrush { get => (Brush?)GetValue(SelectionBrushProperty); set => SetValue(SelectionBrushProperty, value); }
    public Brush? CaretBrush { get => (Brush?)GetValue(CaretBrushProperty); set => SetValue(CaretBrushProperty, value); }

    private static DependencyProperty BrushProperty(string name) => DependencyProperty.Register(
        name, typeof(Brush), typeof(SqlTextEditor),
        new PropertyMetadata(null, (d, _) => ((SqlTextEditor)d).TextArea.TextView.Redraw()));

    public Brush? BrushFor(SqlTokenKind kind) => kind switch
    {
        SqlTokenKind.Keyword => KeywordBrush,
        SqlTokenKind.Type or SqlTokenKind.BuiltIn => TypeBrush,
        SqlTokenKind.Function => FunctionBrush,
        SqlTokenKind.String => StringBrush,
        SqlTokenKind.Number => NumberBrush,
        SqlTokenKind.Comment => CommentBrush,
        SqlTokenKind.Parameter => ParameterBrush,
        SqlTokenKind.Operator => OperatorBrush,
        _ => null, // Names keep the editor's Foreground (Text.Primary).
    };

    // Index of the first token that ends after offset.
    private static int FirstTokenAfter(IReadOnlyList<SqlToken> tokens, int offset)
    {
        int low = 0, high = tokens.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (tokens[middle].End <= offset)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }

    private sealed class Colorizer(SqlTextEditor editor) : DocumentColorizingTransformer
    {
        protected override void ColorizeLine(DocumentLine line)
        {
            var tokens = editor.Tokens;
            for (var t = FirstTokenAfter(tokens, line.Offset); t < tokens.Count && tokens[t].Start < line.EndOffset; t++)
            {
                var token = tokens[t];
                if (editor.BrushFor(token.Kind) is not { } brush)
                    continue;
                var start = Math.Max(token.Start, line.Offset);
                var end = Math.Min(token.End, line.EndOffset);
                if (end > start)
                    ChangeLinePart(start, end, element => element.TextRunProperties.SetForegroundBrush(brush));
            }
        }
    }

    // Thin vertical lines at each indentation step of the leading spaces.
    private sealed class IndentGuides(SqlTextEditor editor) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (editor.IndentGuideBrush is not { } brush || editor.Document is not { } document)
                return;
            var pen = new Pen(brush, 1);
            pen.Freeze();
            var step = editor.Options.IndentationSize;
            var width = textView.WideSpaceWidth;
            foreach (var visualLine in textView.VisualLines)
            {
                var line = visualLine.FirstDocumentLine;
                var indent = 0;
                for (var i = line.Offset; i < line.EndOffset; i++)
                {
                    var c = document.GetCharAt(i);
                    if (c == ' ')
                        indent++;
                    else if (c == '\t')
                        indent += step - indent % step;
                    else
                        break;
                }
                var top = visualLine.VisualTop - textView.ScrollOffset.Y;
                for (var column = step; column < indent; column += step)
                {
                    var x = Math.Round(column * width - textView.ScrollOffset.X) + 0.5;
                    drawingContext.DrawLine(pen, new Point(x, top), new Point(x, top + visualLine.Height));
                }
            }
        }
    }

    // The bracket pair at the caret, and the wavy underline under Firebird's error position.
    private sealed class Markers(SqlTextEditor editor) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Selection;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (editor.Document is not { } document)
                return;

            if (editor._brackets is var (open, close) && editor.BracketMatchBrush is { } bracketBrush)
            {
                var builder = new BackgroundGeometryBuilder { CornerRadius = 2, AlignToWholePixels = true };
                builder.AddSegment(textView, new TextSegment { StartOffset = open, Length = 1 });
                builder.CloseFigure();
                builder.AddSegment(textView, new TextSegment { StartOffset = close, Length = 1 });
                if (builder.CreateGeometry() is { } geometry)
                    drawingContext.DrawGeometry(bracketBrush, null, geometry);
            }

            if (editor._problems is { } problems && editor.ErrorBrush is { } problemBrush)
            {
                var pen = new Pen(problemBrush, 1);
                pen.Freeze();
                foreach (var problem in problems)
                {
                    if (problem.IsHidden || problem.EndOffset > document.TextLength)
                        continue;
                    foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, problem))
                        DrawWave(drawingContext, pen, rect.Left, rect.Right, rect.Bottom - 1);
                }
            }

            if (editor.ErrorOffset is { } offset && editor.ErrorBrush is { } errorBrush && offset <= document.TextLength)
            {
                var tokens = editor.Tokens;
                var t = FirstTokenAfter(tokens, offset);
                var segment = t < tokens.Count && tokens[t].Start <= offset
                    ? new TextSegment { StartOffset = tokens[t].Start, Length = tokens[t].Length }
                    : new TextSegment { StartOffset = Math.Max(0, Math.Min(offset, document.TextLength - 1)), Length = Math.Min(1, document.TextLength) };
                var pen = new Pen(errorBrush, 1);
                pen.Freeze();
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
                    DrawWave(drawingContext, pen, rect.Left, rect.Right, rect.Bottom - 1);
            }
        }

        private static void DrawWave(DrawingContext drawingContext, Pen pen, double left, double right, double y)
        {
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                context.BeginFigure(new Point(left, y), false, false);
                var up = true;
                for (var x = left + 2; x <= right + 2; x += 2, up = !up)
                    context.LineTo(new Point(x, up ? y - 2 : y), true, true);
            }
            geometry.Freeze();
            drawingContext.DrawGeometry(null, pen, geometry);
        }
    }
}

// Text operations of the SQL editor, kept apart from the control so they can be tested on a
// document alone.
public static class SqlEditing
{
    public static void ToggleLineComments(TextDocument document, int start, int end)
    {
        var first = document.GetLineByOffset(start);
        var last = document.GetLineByOffset(end);
        // A selection that ends at the start of a line does not include that line.
        if (end > start && last.Offset == end && last.LineNumber > first.LineNumber)
            last = last.PreviousLine;

        var lines = new List<DocumentLine>();
        for (var line = first; line is not null && line.LineNumber <= last.LineNumber; line = line.NextLine)
            lines.Add(line);

        string TextOf(DocumentLine line) => document.GetText(line.Offset, line.Length);
        var filled = lines.Where(line => !string.IsNullOrWhiteSpace(TextOf(line))).ToList();
        if (filled.Count == 0)
            filled = lines;

        var commented = filled.All(line => TextOf(line).TrimStart().StartsWith("--", StringComparison.Ordinal));
        var indent = filled.Min(line => TextOf(line).Length - TextOf(line).TrimStart().Length);

        document.BeginUpdate();
        try
        {
            // From the last line up, so earlier offsets stay valid.
            foreach (var line in Enumerable.Reverse(filled))
            {
                var text = TextOf(line);
                if (commented)
                {
                    var at = text.Length - text.TrimStart().Length;
                    var length = text.Length > at + 2 && text[at + 2] == ' ' ? 3 : 2;
                    document.Remove(line.Offset + at, length);
                }
                else
                {
                    document.Insert(line.Offset + Math.Min(indent, text.Length), "-- ");
                }
            }
        }
        finally
        {
            document.EndUpdate();
        }
    }

    // The bracket just before or at the caret, and the one that closes or opens it. Null when the
    // caret is not next to a bracket or it has no pair.
    public static (int Open, int Close)? MatchingBrackets(string text, IReadOnlyList<SqlToken> tokens, int caret)
    {
        int? At(int offset)
        {
            if (offset < 0 || offset >= text.Length || text[offset] is not ('(' or ')' or '[' or ']'))
                return null;
            var i = tokens.Count > 0 ? IndexOf(tokens, offset) : -1;
            return i >= 0 && tokens[i].Kind == SqlTokenKind.Operator ? i : null;
        }

        var index = At(caret - 1) ?? At(caret);
        if (index is not { } start)
            return null;

        var bracket = text[tokens[start].Start];
        var (open, close, step) = bracket switch
        {
            '(' => ('(', ')', 1),
            ')' => ('(', ')', -1),
            '[' => ('[', ']', 1),
            _ => ('[', ']', -1),
        };
        var depth = 0;
        for (var t = start; t >= 0 && t < tokens.Count; t += step)
        {
            if (tokens[t].Kind != SqlTokenKind.Operator)
                continue;
            var c = text[tokens[t].Start];
            if (c == open)
                depth += step;
            else if (c == close)
                depth -= step;
            if (depth == 0)
            {
                var a = tokens[start].Start;
                var b = tokens[t].Start;
                return (Math.Min(a, b), Math.Max(a, b));
            }
        }
        return null;
    }

    private static int IndexOf(IReadOnlyList<SqlToken> tokens, int offset)
    {
        int low = 0, high = tokens.Count - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (tokens[middle].Start == offset)
                return middle;
            if (tokens[middle].Start < offset)
                low = middle + 1;
            else
                high = middle - 1;
        }
        return -1;
    }
}
