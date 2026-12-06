using System.Windows;
using FireStudio.App.Features.QueryBuilder;
using static FireStudio.App.Tests.Features.QueryBuilder.QueryModelTests;

namespace FireStudio.App.Tests.Features.QueryBuilder;

public sealed class QueryCanvasTests
{
    private static (QueryModel Model, QueryTable Customers, QueryTable Orders) Joined(double ordersX)
    {
        var model = new QueryModel();
        var customers = model.AddTable(Customers, 0, 0, Keys);
        var orders = model.AddTable(Orders, ordersX, 100, Keys);
        return (model, customers, orders);
    }

    [Fact]
    public void AColumnsAnchor_IsTheMiddleOfItsRow_OnTheCardsEdge()
    {
        var (_, customers, _) = Joined(400);
        var city = customers.Column("CITY")!;

        Assert.Equal(new Point(0, QueryCanvas.HeaderHeight + 2.5 * QueryCanvas.RowHeight), QueryCanvas.Anchor(city, right: false));
        Assert.Equal(QueryCanvas.CardWidth, QueryCanvas.Anchor(city, right: true).X);
        Assert.Equal(QueryCanvas.HeaderHeight + 3 * QueryCanvas.RowHeight + QueryCanvas.BottomPadding, QueryCanvas.CardHeight(customers));
    }

    [Fact]
    public void JoinLines_LeaveFromTheEdgesThatFaceEachOther()
    {
        // ORDERS.CUSTOMER_ID (left of the join) → CUSTOMERS.ID.
        var (model, _, orders) = Joined(400);
        var ends = QueryCanvas.Ends(model.Joins[0]);
        Assert.Equal((false, true), (ends.FromRight, ends.ToRight));
        Assert.Equal(400, ends.From.X);

        orders.X = 100; // Overlapping: both from the left edge.
        ends = QueryCanvas.Ends(model.Joins[0]);
        Assert.Equal((false, false), (ends.FromRight, ends.ToRight));
    }

    [Fact]
    public void JoinAt_FindsTheLineNearThePoint()
    {
        var (model, _, _) = Joined(400);
        var (start, _, _, end) = QueryCanvas.Curve(model.Joins[0]);
        var middle = new Point((start.X + end.X) / 2, (start.Y + end.Y) / 2);

        Assert.Same(model.Joins[0], QueryCanvas.JoinAt(model.Joins, middle));
        Assert.Same(model.Joins[0], QueryCanvas.JoinAt(model.Joins, start + new Vector(0, 4)));
        Assert.Null(QueryCanvas.JoinAt(model.Joins, middle + new Vector(0, 40)));
    }

    [Fact]
    public void TheExtent_HoldsEveryCard_AndFillsTheViewport()
    {
        var (model, _, orders) = Joined(900);

        var size = QueryCanvas.Extent(model.Tables, new Size(500, 2000));

        Assert.Equal(900 + QueryCanvas.CardWidth + QueryCanvas.Margin, size.Width);
        Assert.Equal(2000, size.Height);
        Assert.Equal(new Size(800, 600), QueryCanvas.Extent([], new Size(800, 600)));
        Assert.True(orders.Y + QueryCanvas.CardHeight(orders) < size.Height);
    }
}
