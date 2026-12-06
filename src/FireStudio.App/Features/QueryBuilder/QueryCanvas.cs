using System.Windows;

namespace FireStudio.App.Features.QueryBuilder;

// The query builder canvas's geometry. Table cards have a fixed width, header and row height, so
// where a column's row is (and so where its join lines end) follows from the card's position alone.
public static class QueryCanvas
{
    public const double CardWidth = 220;

    public const double HeaderHeight = 34;

    public const double RowHeight = 24;

    // Space under the last row.
    public const double BottomPadding = 6;

    // Around the first card, and between a card and the next one added beside it.
    public const double Margin = 24;

    public const double Gap = 64;

    // How far a join line runs straight out of its card before it curves.
    public const double Lead = 28;

    public static double CardHeight(QueryTable table) => HeaderHeight + table.Columns.Count * RowHeight + BottomPadding;

    // The middle of a column's row on the card's left or right edge.
    public static Point Anchor(QueryTableColumn column, bool right) => new(
        column.Table.X + (right ? CardWidth : 0),
        column.Table.Y + HeaderHeight + column.Index * RowHeight + RowHeight / 2);

    // Which edges a join line leaves from: those facing each other, or both left when the cards
    // overlap side by side.
    public static (Point From, bool FromRight, Point To, bool ToRight) Ends(QueryJoin join)
    {
        var left = join.Left.Table;
        var right = join.Right.Table;
        bool fromRight, toRight;
        if (left.X + CardWidth <= right.X)
            (fromRight, toRight) = (true, false);
        else if (right.X + CardWidth <= left.X)
            (fromRight, toRight) = (false, true);
        else
            (fromRight, toRight) = (false, false);
        return (Anchor(join.Left, fromRight), fromRight, Anchor(join.Right, toRight), toRight);
    }

    // A join line: a curve that leaves each card straight out of its edge, from the left column's
    // row to the right column's.
    public static (Point Start, Point Control1, Point Control2, Point End) Curve(QueryJoin join)
    {
        var (from, fromRight, to, toRight) = Ends(join);
        var lead = Math.Max(Lead, Math.Abs(to.X - from.X) / 2);
        return (from,
            new Point(from.X + (fromRight ? lead : -lead), from.Y),
            new Point(to.X + (toRight ? lead : -lead), to.Y),
            to);
    }

    // The join whose line passes within `tolerance` of the point, the nearest one; null if none does.
    public static QueryJoin? JoinAt(IEnumerable<QueryJoin> joins, Point point, double tolerance = 5)
    {
        QueryJoin? nearest = null;
        var best = tolerance;
        foreach (var join in joins)
        {
            var distance = Distance(join, point);
            if (distance <= best)
                (nearest, best) = (join, distance);
        }
        return nearest;
    }

    private static double Distance(QueryJoin join, Point point)
    {
        const int Segments = 32;
        var (p0, c1, c2, p1) = Curve(join);
        var best = double.MaxValue;
        var previous = p0;
        for (var i = 1; i <= Segments; i++)
        {
            var t = (double)i / Segments;
            var u = 1 - t;
            var next = new Point(
                u * u * u * p0.X + 3 * u * u * t * c1.X + 3 * u * t * t * c2.X + t * t * t * p1.X,
                u * u * u * p0.Y + 3 * u * u * t * c1.Y + 3 * u * t * t * c2.Y + t * t * t * p1.Y);
            best = Math.Min(best, SegmentDistance(point, previous, next));
            previous = next;
        }
        return best;
    }

    private static double SegmentDistance(Point p, Point a, Point b)
    {
        var ab = b - a;
        var length = ab.LengthSquared;
        var t = length == 0 ? 0 : Math.Clamp(Vector.Multiply(p - a, ab) / length, 0, 1);
        return (p - (a + t * ab)).Length;
    }

    // The canvas size that holds every card with a margin, at least the viewport's.
    public static Size Extent(IEnumerable<QueryTable> tables, Size viewport)
    {
        double width = viewport.Width, height = viewport.Height;
        foreach (var table in tables)
        {
            width = Math.Max(width, table.X + CardWidth + Margin);
            height = Math.Max(height, table.Y + CardHeight(table) + Margin);
        }
        return new Size(width, height);
    }
}
