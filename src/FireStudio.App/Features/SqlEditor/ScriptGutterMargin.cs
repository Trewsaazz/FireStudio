using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using FireStudio.App.Features.Scripts;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;

namespace FireStudio.App.Features.SqlEditor;

// Draws per-statement script execution marks (Running, Succeeded, Failed, Skipped) in the editor
// gutter using TextAnchors so marks stay aligned as the user edits.
internal sealed class ScriptGutterMargin : AbstractMargin
{
    private const double MarginWidth = 14;

    private readonly SqlTextEditor _editor;
    private readonly List<MarkEntry> _entries = [];
    private readonly ToolTip _tip = new() { Placement = PlacementMode.Mouse };

    public ScriptGutterMargin(SqlTextEditor editor)
    {
        _editor = editor;
        _tip.SetResourceReference(StyleProperty, typeof(ToolTip));
        MouseMove += OnMouseMove;
        MouseLeave += (_, _) => _tip.IsOpen = false;
    }

    private sealed record MarkEntry(TextAnchor Anchor, StatementMarkKind Kind, string? Message);

    public void Clear()
    {
        _tip.IsOpen = false;
        if (_entries.Count == 0)
            return;
        _entries.Clear();
        InvalidateVisual();
    }

    public void ClearFrom(int offset)
    {
        _tip.IsOpen = false;
        var removed = _entries.RemoveAll(e => e.Anchor.IsDeleted || e.Anchor.Offset >= offset);
        if (removed > 0)
            InvalidateVisual();
    }

    public void SetMark(int offset, StatementMarkKind kind, string? message)
    {
        if (Document is not { } document)
            return;

        var clamped = Math.Clamp(offset, 0, document.TextLength);
        _entries.RemoveAll(e => e.Anchor.IsDeleted || e.Anchor.Offset == clamped);

        var anchor = document.CreateAnchor(clamped);
        anchor.SurviveDeletion = false;
        anchor.MovementType = AnchorMovementType.AfterInsertion;
        _entries.Add(new MarkEntry(anchor, kind, message));
        InvalidateVisual();
    }

    public IReadOnlyList<(int Line, StatementMarkKind Kind)> VisibleMarks
    {
        get
        {
            Dictionary<int, StatementMarkKind> byLine = [];
            foreach (var entry in _entries)
            {
                if (entry.Anchor.IsDeleted)
                    continue;
                var line = entry.Anchor.Line;
                if (!byLine.TryGetValue(line, out var existing) || Priority(entry.Kind) > Priority(existing))
                    byLine[line] = entry.Kind;
            }
            return byLine.OrderBy(kvp => kvp.Key).Select(kvp => (kvp.Key, kvp.Value)).ToList();
        }
    }

    protected override Size MeasureOverride(Size availableSize) => new(MarginWidth, 0);

    protected override void OnTextViewChanged(TextView oldTextView, TextView newTextView)
    {
        if (oldTextView is not null)
        {
            oldTextView.VisualLinesChanged -= OnVisualLinesChanged;
            oldTextView.ScrollOffsetChanged -= OnVisualLinesChanged;
        }
        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView is not null)
        {
            newTextView.VisualLinesChanged += OnVisualLinesChanged;
            newTextView.ScrollOffsetChanged += OnVisualLinesChanged;
        }
    }

    private void OnVisualLinesChanged(object? sender, EventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (TextView is not { VisualLinesValid: true } view || _entries.Count == 0)
            return;

        Dictionary<int, MarkEntry> byLine = [];
        foreach (var entry in _entries)
        {
            if (entry.Anchor.IsDeleted)
                continue;
            var line = entry.Anchor.Line;
            if (!byLine.TryGetValue(line, out var existing) || Priority(entry.Kind) > Priority(existing.Kind))
                byLine[line] = entry;
        }

        if (byLine.Count == 0)
            return;

        var scrollY = view.ScrollOffset.Y;
        foreach (var visualLine in view.VisualLines)
        {
            var lineNumber = visualLine.FirstDocumentLine.LineNumber;
            if (!byLine.TryGetValue(lineNumber, out var entry))
                continue;

            var centerY = visualLine.VisualTop - scrollY + visualLine.Height / 2.0;
            var centerX = MarginWidth / 2.0;
            DrawMark(drawingContext, entry.Kind, centerX, centerY);
        }
    }

    private void DrawMark(DrawingContext dc, StatementMarkKind kind, double cx, double cy)
    {
        switch (kind)
        {
            case StatementMarkKind.Running:
                if (_editor.RunningMarkBrush is not { } runBrush)
                    return;
                var tri = new StreamGeometry();
                using (var ctx = tri.Open())
                {
                    ctx.BeginFigure(new Point(cx - 3, cy - 4), isFilled: true, isClosed: true);
                    ctx.LineTo(new Point(cx + 4, cy), isStroked: false, isSmoothJoin: false);
                    ctx.LineTo(new Point(cx - 3, cy + 4), isStroked: false, isSmoothJoin: false);
                }
                tri.Freeze();
                dc.DrawGeometry(runBrush, null, tri);
                break;

            case StatementMarkKind.Succeeded:
                if (_editor.SuccessMarkBrush is not { } okBrush)
                    return;
                var okPen = CreatePen(okBrush);
                var check = new StreamGeometry();
                using (var ctx = check.Open())
                {
                    ctx.BeginFigure(new Point(cx - 3.5, cy), isFilled: false, isClosed: false);
                    ctx.LineTo(new Point(cx - 1, cy + 2.5), isStroked: true, isSmoothJoin: true);
                    ctx.LineTo(new Point(cx + 3.5, cy - 2.5), isStroked: true, isSmoothJoin: true);
                }
                check.Freeze();
                dc.DrawGeometry(null, okPen, check);
                break;

            case StatementMarkKind.Failed:
                if (_editor.ErrorMarkBrush is not { } errBrush)
                    return;
                var errPen = CreatePen(errBrush);
                dc.DrawLine(errPen, new Point(cx - 3, cy - 3), new Point(cx + 3, cy + 3));
                dc.DrawLine(errPen, new Point(cx + 3, cy - 3), new Point(cx - 3, cy + 3));
                break;

            case StatementMarkKind.Skipped:
                if (_editor.WarningMarkBrush is not { } warnBrush)
                    return;
                var warnPen = CreatePen(warnBrush);
                dc.DrawLine(warnPen, new Point(cx - 3.5, cy), new Point(cx + 3.5, cy));
                break;
        }
    }

    private static Pen CreatePen(Brush brush)
    {
        var pen = new Pen(brush, 1.5)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        pen.Freeze();
        return pen;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (TextView is not { VisualLinesValid: true } view || _entries.Count == 0)
        {
            _tip.IsOpen = false;
            return;
        }

        var y = e.GetPosition(this).Y + view.ScrollOffset.Y;
        var visualLine = view.GetVisualLineFromVisualTop(y);
        if (visualLine is null)
        {
            _tip.IsOpen = false;
            return;
        }

        var line = visualLine.FirstDocumentLine.LineNumber;
        MarkEntry? found = null;
        foreach (var entry in _entries)
        {
            if (!entry.Anchor.IsDeleted && entry.Anchor.Line == line
                && (found is null || Priority(entry.Kind) > Priority(found.Kind)))
            {
                found = entry;
            }
        }

        if (found is null)
        {
            _tip.IsOpen = false;
            return;
        }

        var text = string.IsNullOrWhiteSpace(found.Message)
            ? found.Kind.ToString()
            : ScriptSummaryFormatter.FormatOneLine(found.Message, 200);
        _tip.PlacementTarget = this;
        _tip.Content = text;
        _tip.IsOpen = true;
    }

    private static int Priority(StatementMarkKind kind) => kind switch
    {
        StatementMarkKind.Running => 4,
        StatementMarkKind.Failed => 3,
        StatementMarkKind.Skipped => 2,
        StatementMarkKind.Succeeded => 1,
        _ => 0,
    };
}
