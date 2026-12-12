using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Resources;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;

namespace FireStudio.App.Features.Debugger;

// The strip left of the line numbers of a routine's editor: a click toggles a breakpoint on that line, right-click edits
// conditions/hit-counts/logpoints, and an arrow marks the statement a paused run is at. Breakpoints are kept as anchors,
// so they stay on their statement as the user edits; LinesChanged says when the lines moved, so the store follows.
internal sealed class BreakpointMargin : AbstractMargin
{
    private const double MarginWidth = 16;

    private readonly SqlTextEditor _editor;
    private readonly List<(TextAnchor Anchor, Breakpoint Breakpoint)> _items = [];
    private Breakpoint[] _breakpoints = [];
    private int[] _lines = [];
    private bool _settingLines;

    public BreakpointMargin(SqlTextEditor editor)
    {
        _editor = editor;
        Cursor = Cursors.Arrow;
        MouseLeftButtonDown += OnMouseLeftButtonDown;
        MouseRightButtonDown += OnMouseRightButtonDown;
    }

    // The whole strip takes the click, drawn on or not (a fill for it would be a colour literal).
    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) =>
        new PointHitTestResult(this, hitTestParameters.HitPoint);

    // Asked to toggle the breakpoint on a 1-based line (the view model decides where it lands).
    public event EventHandler<int>? ToggleRequested;

    // Asked to open the breakpoint dialog (or add a conditional / logpoint) on a 1-based line.
    public event EventHandler<(int Line, string Mode)>? EditRequested;

    // The breakpoints changed because the text moved them.
    public event EventHandler? LinesChanged;

    public IReadOnlyList<int> Lines => _lines;

    public IReadOnlyList<Breakpoint> Breakpoints => _breakpoints;

    // Replaces the breakpoints with these lines of the current document, preserving metadata for unchanged lines.
    public void SetLines(IReadOnlyList<int> lines)
    {
        var existing = _breakpoints.ToDictionary(b => b.Line);
        SetBreakpoints([.. lines.Distinct().Order().Select(l => existing.TryGetValue(l, out var kept) ? kept : new Breakpoint(l))]);
    }

    // Replaces the breakpoints on the current document, without raising LinesChanged.
    public void SetBreakpoints(IReadOnlyList<Breakpoint> breakpoints)
    {
        _settingLines = true;
        try
        {
            _items.Clear();
            if (Document is { } document)
            {
                foreach (var bp in breakpoints.Where(b => b.Line >= 1 && b.Line <= document.LineCount)
                    .GroupBy(b => b.Line).Select(g => g.Last()).OrderBy(b => b.Line))
                {
                    var anchor = document.CreateAnchor(document.GetLineByNumber(bp.Line).Offset);
                    anchor.SurviveDeletion = false;
                    anchor.MovementType = AnchorMovementType.BeforeInsertion;
                    _items.Add((anchor, bp));
                }
            }
            SyncSnapshots();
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
        _items.Clear();
        _breakpoints = [];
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
        _items.RemoveAll(item => item.Anchor.IsDeleted);
        var next = CurrentBreakpoints();
        if (next.SequenceEqual(_breakpoints))
            return;
        SyncSnapshots();
        InvalidateVisual();
        LinesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SyncSnapshots()
    {
        _breakpoints = CurrentBreakpoints();
        _lines = [.. _breakpoints.Select(b => b.Line)];
    }

    private Breakpoint[] CurrentBreakpoints() =>
        [.. _items.Where(item => !item.Anchor.IsDeleted)
            .Select(item => item.Breakpoint with { Line = item.Anchor.Line })
            .GroupBy(b => b.Line).Select(g => g.Last()).OrderBy(b => b.Line)];

    private int LineFromEvent(MouseButtonEventArgs e)
    {
        if (TextView is not { VisualLinesValid: true } view)
            return 0;
        var visualLine = view.GetVisualLineFromVisualTop(e.GetPosition(this).Y + view.ScrollOffset.Y);
        return visualLine?.FirstDocumentLine.LineNumber ?? 0;
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var line = LineFromEvent(e);
        if (line <= 0)
            return;
        Toggle(line);
        e.Handled = true;
    }

    private void OnMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var line = LineFromEvent(e);
        if (line <= 0)
            return;
        var existing = _breakpoints.FirstOrDefault(b => b.Line == line);
        var menu = new ContextMenu { PlacementTarget = this };
        if (existing is null)
        {
            menu.Items.Add(MenuItem(Strings.Debug_BpAdd, () => Toggle(line)));
            menu.Items.Add(MenuItem(Strings.Debug_BpAddConditional, () => EditRequested?.Invoke(this, (line, "condition"))));
            menu.Items.Add(MenuItem(Strings.Debug_BpAddLogpoint, () => EditRequested?.Invoke(this, (line, "logpoint"))));
        }
        else
        {
            menu.Items.Add(MenuItem(Strings.Debug_BpEdit, () => EditRequested?.Invoke(this, (line, "edit"))));
            menu.Items.Add(MenuItem(existing.Enabled ? Strings.Debug_BpDisable : Strings.Debug_BpEnable,
                () => EditRequested?.Invoke(this, (line, "toggle-enabled"))));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem(Strings.Debug_BpRemove, () => Toggle(line)));
        }
        menu.IsOpen = true;
        e.Handled = true;
    }

    private static MenuItem MenuItem(string header, Action click)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => click();
        return item;
    }

    internal void Toggle(int line) => ToggleRequested?.Invoke(this, line);

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (TextView is not { VisualLinesValid: true } view || Document is not { } document)
            return;

        var current = _editor.Presentation?.Current is { } span ? document.GetLineByOffset(Math.Min(span.Start, document.TextLength)).LineNumber : 0;
        var byLine = _breakpoints.ToDictionary(b => b.Line);
        var scrollY = view.ScrollOffset.Y;
        foreach (var visualLine in view.VisualLines)
        {
            var line = visualLine.FirstDocumentLine.LineNumber;
            var centerY = visualLine.VisualTop - scrollY + visualLine.Height / 2.0;
            var centerX = MarginWidth / 2.0;

            if (byLine.TryGetValue(line, out var bp))
                DrawBreakpoint(drawingContext, bp, centerX, centerY);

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

    private void DrawBreakpoint(DrawingContext dc, Breakpoint bp, double cx, double cy)
    {
        if (!bp.Enabled)
        {
            var stroke = _editor.LineNumbersForeground ?? _editor.BreakpointBrush;
            if (stroke is not null)
            {
                var pen = new Pen(stroke, 1.5);
                pen.Freeze();
                dc.DrawEllipse(null, pen, new Point(cx, cy), 4.5, 4.5);
            }
            return;
        }

        if (bp.IsLogpoint && _editor.DebugArrowBrush is { } diamondBrush)
        {
            var diamond = new StreamGeometry();
            using (var ctx = diamond.Open())
            {
                ctx.BeginFigure(new Point(cx, cy - 5), isFilled: true, isClosed: true);
                ctx.LineTo(new Point(cx + 5, cy), isStroked: false, isSmoothJoin: false);
                ctx.LineTo(new Point(cx, cy + 5), isStroked: false, isSmoothJoin: false);
                ctx.LineTo(new Point(cx - 5, cy), isStroked: false, isSmoothJoin: false);
            }
            diamond.Freeze();
            dc.DrawGeometry(diamondBrush, null, diamond);
            return;
        }

        if (_editor.BreakpointBrush is { } dot)
        {
            dc.DrawEllipse(dot, null, new Point(cx, cy), 5, 5);
            if ((bp.HasCondition || bp.HasHitCount) && _editor.Background is { } hole)
                dc.DrawEllipse(hole, null, new Point(cx, cy), 2, 2);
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
