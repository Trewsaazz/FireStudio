using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using FireStudio.App.Features.SqlEditor;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;

namespace FireStudio.App.Features.Debugger;

// The strip left of the line numbers of a routine's editor: a click toggles a breakpoint on that line, a red dot marks one,
// and an arrow marks the statement a paused run is at. Breakpoints are kept as anchors, so they stay on their statement
// as the user edits; LinesChanged says when the lines moved, so the store follows.
internal sealed class BreakpointMargin : AbstractMargin
{
    private const double MarginWidth = 16;

    private readonly SqlTextEditor _editor;
    private readonly List<TextAnchor> _anchors = [];
    private int[] _lines = [];
    private bool _settingLines;

    public BreakpointMargin(SqlTextEditor editor)
    {
        _editor = editor;
        Cursor = Cursors.Arrow;
        MouseLeftButtonDown += OnMouseLeftButtonDown;
    }

    // The whole strip takes the click, drawn on or not (a fill for it would be a colour literal).
    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) =>
        new PointHitTestResult(this, hitTestParameters.HitPoint);

    // Asked to toggle the breakpoint on a 1-based line (the view model decides where it lands).
    public event EventHandler<int>? ToggleRequested;

    // The breakpoint lines changed because the text moved them.
    public event EventHandler? LinesChanged;

    public IReadOnlyList<int> Lines => _lines;

    // Replaces the breakpoints with these lines of the current document, without raising LinesChanged.
    public void SetLines(IReadOnlyList<int> lines)
    {
        _settingLines = true;
        try
        {
            _anchors.Clear();
            if (Document is { } document)
            {
                foreach (var line in lines.Where(l => l >= 1 && l <= document.LineCount).Distinct().Order())
                {
                    var anchor = document.CreateAnchor(document.GetLineByNumber(line).Offset);
                    anchor.SurviveDeletion = false;
                    anchor.MovementType = AnchorMovementType.BeforeInsertion;
                    _anchors.Add(anchor);
                }
            }
            _lines = CurrentLines();
        }
        finally
        {
            _settingLines = false;
        }
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => new(MarginWidth, 0);

    protected override void OnDocumentChanged(TextDocument oldDocument, TextDocument newDocument)
    {
        if (oldDocument is not null)
            oldDocument.UpdateFinished -= OnUpdateFinished;
        base.OnDocumentChanged(oldDocument!, newDocument);
        if (newDocument is not null)
            newDocument.UpdateFinished += OnUpdateFinished;
        // The anchors belonged to the old document; the owner sets the lines again for the new one.
        _anchors.Clear();
        _lines = [];
    }

    protected override void OnTextViewChanged(TextView oldTextView, TextView newTextView)
    {
        if (oldTextView is not null)
        {
            oldTextView.VisualLinesChanged -= OnVisualLinesChanged;
            oldTextView.ScrollOffsetChanged -= OnVisualLinesChanged;
        }
        base.OnTextViewChanged(oldTextView!, newTextView);
        if (newTextView is not null)
        {
            newTextView.VisualLinesChanged += OnVisualLinesChanged;
            newTextView.ScrollOffsetChanged += OnVisualLinesChanged;
        }
    }

    private void OnVisualLinesChanged(object? sender, EventArgs e) => InvalidateVisual();

    // After an edit the anchors moved (or died, with their line): report the lines they are on now.
    private void OnUpdateFinished(object? sender, EventArgs e)
    {
        if (_settingLines)
            return;
        _anchors.RemoveAll(a => a.IsDeleted);
        var lines = CurrentLines();
        if (lines.SequenceEqual(_lines))
            return;
        _lines = lines;
        InvalidateVisual();
        LinesChanged?.Invoke(this, EventArgs.Empty);
    }

    private int[] CurrentLines() => [.. _anchors.Where(a => !a.IsDeleted).Select(a => a.Line).Distinct().Order()];

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (TextView is not { VisualLinesValid: true } view)
            return;
        var visualLine = view.GetVisualLineFromVisualTop(e.GetPosition(this).Y + view.ScrollOffset.Y);
        if (visualLine is null)
            return;
        Toggle(visualLine.FirstDocumentLine.LineNumber);
        e.Handled = true;
    }

    internal void Toggle(int line) => ToggleRequested?.Invoke(this, line);

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (TextView is not { VisualLinesValid: true } view || Document is not { } document)
            return;

        var current = _editor.Presentation?.Current is { } span ? document.GetLineByOffset(Math.Min(span.Start, document.TextLength)).LineNumber : 0;
        var scrollY = view.ScrollOffset.Y;
        foreach (var visualLine in view.VisualLines)
        {
            var line = visualLine.FirstDocumentLine.LineNumber;
            var centerY = visualLine.VisualTop - scrollY + visualLine.Height / 2.0;
            var centerX = MarginWidth / 2.0;

            if (_lines.Contains(line) && _editor.BreakpointBrush is { } dot)
                drawingContext.DrawEllipse(dot, null, new Point(centerX, centerY), 5, 5);

            if (line == current && _editor.DebugArrowBrush is { } arrow)
            {
                var triangle = new StreamGeometry();
                using (var context = triangle.Open())
                {
                    context.BeginFigure(new Point(centerX - 4, centerY - 5), isFilled: true, isClosed: true);
                    context.LineTo(new Point(centerX + 5, centerY), isStroked: false, isSmoothJoin: false);
                    context.LineTo(new Point(centerX - 4, centerY + 5), isStroked: false, isSmoothJoin: false);
                }
                triangle.Freeze();
                drawingContext.DrawGeometry(arrow, null, triangle);
            }
        }
    }
}

// Draws the debugger's bands behind the text: the statement a paused run is at, and the statements of the callers.
internal sealed class DebugStatementRenderer(SqlTextEditor editor) : IBackgroundRenderer
{
    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (editor.Presentation is not { } presentation || editor.Document is not { } document || !textView.VisualLinesValid)
            return;

        foreach (var caller in presentation.Callers)
            Band(textView, drawingContext, document, caller, editor.CallerStatementBrush);
        if (presentation.Current is { } current)
            Band(textView, drawingContext, document, current, editor.CurrentStatementBrush);
    }

    // Every line the statement touches, over the editor's whole width.
    private static void Band(TextView textView, DrawingContext drawingContext, TextDocument document, Psql.TextSpan span, Brush? brush)
    {
        if (brush is null || span.Start > document.TextLength)
            return;
        var first = document.GetLineByOffset(span.Start).LineNumber;
        var last = document.GetLineByOffset(Math.Min(Math.Max(span.End - 1, span.Start), document.TextLength)).LineNumber;
        foreach (var visualLine in textView.VisualLines)
        {
            var line = visualLine.FirstDocumentLine.LineNumber;
            if (line < first || line > last)
                continue;
            var top = visualLine.VisualTop - textView.ScrollOffset.Y;
            drawingContext.DrawRectangle(brush, null, new Rect(0, top, textView.ActualWidth, visualLine.Height));
        }
    }
}
