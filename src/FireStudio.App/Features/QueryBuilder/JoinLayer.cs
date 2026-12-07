using System.Windows;
using System.Windows.Media;

namespace FireStudio.App.Features.QueryBuilder;

// Draws the query's joins under the table cards: one curve per pair of joined columns, with a dot
// at each end, filled on the side whose table keeps all its rows (an outer join). The join under
// the mouse is drawn in the accent colour. It takes every click on the canvas, so the view can
// find the join under a right-click.
public sealed class JoinLayer : FrameworkElement
{
    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(
        nameof(Model), typeof(QueryModel), typeof(JoinLayer), new PropertyMetadata(null, OnModelChanged));

    public static readonly DependencyProperty LineBrushProperty = DependencyProperty.Register(
        nameof(LineBrush), typeof(Brush), typeof(JoinLayer), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HighlightBrushProperty = DependencyProperty.Register(
        nameof(HighlightBrush), typeof(Brush), typeof(JoinLayer), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SurfaceBrushProperty = DependencyProperty.Register(
        nameof(SurfaceBrush), typeof(Brush), typeof(JoinLayer), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private const double DotRadius = 3.5;

    private QueryJoin? _highlighted;

    public JoinLayer()
    {
        SetResourceReference(LineBrushProperty, "Brush.Text.Muted");
        SetResourceReference(HighlightBrushProperty, "Brush.Accent.Indicator");
        SetResourceReference(SurfaceBrushProperty, "Brush.Surface.Panel");
    }

    public QueryModel? Model
    {
        get => (QueryModel?)GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    public Brush? LineBrush
    {
        get => (Brush?)GetValue(LineBrushProperty);
        set => SetValue(LineBrushProperty, value);
    }

    public Brush? HighlightBrush
    {
        get => (Brush?)GetValue(HighlightBrushProperty);
        set => SetValue(HighlightBrushProperty, value);
    }

    public Brush? SurfaceBrush
    {
        get => (Brush?)GetValue(SurfaceBrushProperty);
        set => SetValue(SurfaceBrushProperty, value);
    }

    // The join drawn in the accent colour (the one under the mouse, or whose menu is open).
    public QueryJoin? Highlighted
    {
        get => _highlighted;
        set
        {
            if (_highlighted == value)
                return;
            _highlighted = value;
            InvalidateVisual();
        }
    }

    private static void OnModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var layer = (JoinLayer)d;
        if (e.OldValue is QueryModel old)
            old.Changed -= layer.OnQueryChanged;
        if (e.NewValue is QueryModel model)
            model.Changed += layer.OnQueryChanged;
        layer.InvalidateVisual();
    }

    private void OnQueryChanged(object? sender, EventArgs e)
    {
        if (_highlighted is not null && Model?.Joins.Contains(_highlighted) != true)
            _highlighted = null;
        InvalidateVisual();
    }

    public QueryJoin? JoinAt(Point point) => Model is { } model ? QueryCanvas.JoinAt(model.Joins, point) : null;

    protected override void OnRender(DrawingContext drawing)
    {
        if (Model is not { } model)
            return;
        foreach (var join in model.Joins.Where(j => j != _highlighted))
            Draw(drawing, join, LineBrush);
        if (_highlighted is { } highlighted)
            Draw(drawing, highlighted, HighlightBrush);
    }

    private void Draw(DrawingContext drawing, QueryJoin join, Brush? brush)
    {
        var (start, control1, control2, end) = QueryCanvas.Curve(join);
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(start, isFilled: false, isClosed: false);
            context.BezierTo(control1, control2, end, isStroked: true, isSmoothJoin: true);
        }
        geometry.Freeze();

        var pen = new Pen(brush, join == _highlighted ? 2 : 1.5);
        pen.Freeze();
        drawing.DrawGeometry(null, pen, geometry);

        // Filled where the table keeps every row.
        var leftKept = join.Kind is QueryJoinKind.Left or QueryJoinKind.Full;
        var rightKept = join.Kind is QueryJoinKind.Right or QueryJoinKind.Full;
        drawing.DrawEllipse(leftKept ? brush : SurfaceBrush, pen, start, DotRadius, DotRadius);
        drawing.DrawEllipse(rightKept ? brush : SurfaceBrush, pen, end, DotRadius, DotRadius);
    }

    // The whole canvas answers hit tests, not only where something is drawn.
    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) =>
        new PointHitTestResult(this, hitTestParameters.HitPoint);
}
