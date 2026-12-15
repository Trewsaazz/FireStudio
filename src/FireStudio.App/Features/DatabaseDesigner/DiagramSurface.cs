using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace FireStudio.App.Features.DatabaseDesigner;

public sealed class DiagramSurface : FrameworkElement
{
    public static readonly DependencyProperty GridBrushProperty =
        DependencyProperty.Register(nameof(GridBrush), typeof(Brush), typeof(DiagramSurface),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty LinkBrushProperty =
        DependencyProperty.Register(nameof(LinkBrush), typeof(Brush), typeof(DiagramSurface),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SelectedBrushProperty =
        DependencyProperty.Register(nameof(SelectedBrush), typeof(Brush), typeof(DiagramSurface),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush? GridBrush { get => (Brush?)GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }
    public Brush? LinkBrush { get => (Brush?)GetValue(LinkBrushProperty); set => SetValue(LinkBrushProperty, value); }
    public Brush? SelectedBrush { get => (Brush?)GetValue(SelectedBrushProperty); set => SetValue(SelectedBrushProperty, value); }

    internal SchemaDiagram? Diagram { get; set; }
    internal DiagramTable? SelectedTable { get; set; }
    internal DiagramRelationship? SelectedRelationship { get; set; }
    internal event Action<DiagramRelationship>? RelationshipClicked;

    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) =>
        new PointHitTestResult(this, hitTestParameters.HitPoint);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Diagram is not { } diagram)
            return;
        var hit = e.GetPosition(this);
        var tolerance = new Rect(hit.X - 8, hit.Y - 8, 16, 16);
        var pen = new Pen(LinkBrush, 12);
        foreach (var link in diagram.Relationships.OrderByDescending(link => link == SelectedRelationship ||
                     link.Source == SelectedTable || link.Target == SelectedTable))
        {
            var (start, c1, c2, end) = link.Curve();
            var path = PathFor(start, c1, c2, end);
            if (!path.Bounds.IntersectsWith(tolerance) || !path.StrokeContains(pen, hit))
                continue;
            RelationshipClicked?.Invoke(link);
            e.Handled = true;
            return;
        }
    }

    protected override void OnRender(DrawingContext drawing)
    {
        const double step = 22;
        if (GridBrush is { } grid)
        {
            var dot = new GeometryDrawing(grid, null, new EllipseGeometry(new Point(2, 2), 0.9, 0.9));
            var pattern = new DrawingBrush(dot)
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, step, step),
                ViewportUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, step, step),
                ViewboxUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top
            };
            drawing.DrawRectangle(pattern, null, new Rect(RenderSize));
        }

        if (Diagram is not { } diagram)
            return;

        drawing.PushOpacity(SelectedTable is null ? 0.72 : 0.28);
        foreach (var link in diagram.Relationships)
            DrawLink(drawing, link, LinkBrush, 1.4);
        drawing.Pop();
        foreach (var link in diagram.Relationships.Where(link => link == SelectedRelationship ||
            link.Source == SelectedTable || link.Target == SelectedTable))
            DrawLink(drawing, link, SelectedBrush, link == SelectedRelationship ? 3 : 2);
    }

    private static void DrawLink(DrawingContext drawing, DiagramRelationship link, Brush? brush, double width)
    {
        if (brush is null)
            return;
        var (start, c1, c2, end) = link.Curve();
        var pen = new Pen(brush, width);
        drawing.DrawGeometry(null, pen, PathFor(start, c1, c2, end));

        var sourceDirection = Math.Sign(c1.X - start.X);
        var targetDirection = Math.Sign(c2.X - end.X);
        var stem = start + new Vector(15 * sourceDirection, 0);
        drawing.DrawLine(pen, stem, start + new Vector(3 * sourceDirection, -5));
        drawing.DrawLine(pen, stem, start + new Vector(3 * sourceDirection, 5));
        var targetBar = end + new Vector(9 * targetDirection, 0);
        drawing.DrawLine(pen, targetBar + new Vector(0, -5), targetBar + new Vector(0, 5));
    }

    private static StreamGeometry PathFor(Point start, Point c1, Point c2, Point end)
    {
        var path = new StreamGeometry();
        using (var context = path.Open())
        {
            context.BeginFigure(start, false, false);
            context.BezierTo(c1, c2, end, true, true);
        }
        path.Freeze();
        return path;
    }
}
