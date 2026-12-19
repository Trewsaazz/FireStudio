using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;

namespace FireStudio.App.Features.SqlEditor;

// Bookmarks belong to the editor document, which outlives its view when AvalonDock recreates it.
internal sealed class BookmarkMargin(SqlTextEditor editor) : AbstractMargin
{
    private static readonly ConditionalWeakTable<TextDocument, List<TextAnchor>> Bookmarks = new();
    private const double MarginWidth = 12;
    private int[] _lines = [];

    public event EventHandler? LinesChanged;
    public IReadOnlyList<int> Lines => _lines;

    public void SetLines(IReadOnlyList<int> lines)
    {
        if (Document is not { } document)
            return;
        var valid = lines.Where(line => line >= 1 && line <= document.LineCount).Distinct().Order().ToArray();
        if (_lines.SequenceEqual(valid))
            return;
        var anchors = Bookmarks.GetOrCreateValue(document);
        anchors.Clear();
        foreach (var number in valid)
            anchors.Add(CreateAnchor(document, number));
        Refresh();
    }

    public void Toggle(int line)
    {
        if (Document is not { } document || line < 1 || line > document.LineCount)
            return;
        var anchors = Bookmarks.GetOrCreateValue(document);
        anchors.RemoveAll(anchor => anchor.IsDeleted);
        if (anchors.RemoveAll(anchor => anchor.Line == line) == 0)
            anchors.Add(CreateAnchor(document, line));
        Refresh();
    }

    private static TextAnchor CreateAnchor(TextDocument document, int number)
    {
        var line = document.GetLineByNumber(number);
        var anchor = document.CreateAnchor(line.Offset + Math.Min(1, line.Length));
        anchor.MovementType = AnchorMovementType.AfterInsertion;
        anchor.SurviveDeletion = false;
        return anchor;
    }

    private void Refresh()
    {
        int[] lines = [];
        if (Document is { } document)
        {
            var anchors = Bookmarks.GetOrCreateValue(document);
            anchors.RemoveAll(anchor => anchor.IsDeleted);
            lines = anchors.Select(anchor => anchor.Line).Distinct().Order().ToArray();
        }
        Visibility = lines.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        InvalidateVisual();
        if (_lines.SequenceEqual(lines))
            return;
        _lines = lines;
        LinesChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override Size MeasureOverride(Size availableSize) => new(MarginWidth, 0);

    protected override void OnDocumentChanged(TextDocument oldDocument, TextDocument newDocument)
    {
        if (oldDocument is not null)
            oldDocument.UpdateFinished -= OnUpdateFinished;
        base.OnDocumentChanged(oldDocument!, newDocument);
        if (newDocument is not null)
            newDocument.UpdateFinished += OnUpdateFinished;
        Refresh();
    }

    private void OnUpdateFinished(object? sender, EventArgs e) => Refresh();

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

    protected override void OnRender(DrawingContext dc)
    {
        if (TextView is not { VisualLinesValid: true } view || editor.RunningMarkBrush is not { } brush)
            return;
        foreach (var line in view.VisualLines)
        {
            if (Array.BinarySearch(_lines, line.FirstDocumentLine.LineNumber) < 0)
                continue;
            var x = MarginWidth / 2;
            var y = line.VisualTop - view.ScrollOffset.Y + line.Height / 2;
            var shape = new StreamGeometry();
            using (var context = shape.Open())
            {
                context.BeginFigure(new Point(x - 3.5, y - 5), true, true);
                context.PolyLineTo([new Point(x + 3.5, y - 5), new Point(x + 3.5, y + 5),
                    new Point(x, y + 2.5), new Point(x - 3.5, y + 5)], true, false);
            }
            shape.Freeze();
            dc.DrawGeometry(brush, null, shape);
        }
    }
}
