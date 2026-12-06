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
