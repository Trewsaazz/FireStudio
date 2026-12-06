using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.QueryBuilder;
using static FireStudio.App.Tests.Features.QueryBuilder.QueryModelTests;

namespace FireStudio.App.Tests.Features.QueryBuilder;

public sealed class QuerySqlTests
{
    [Fact]
    public void NoTables_NoSql()
    {
        Assert.Equal("", QuerySql.Text(new QueryModel()));
        Assert.Equal("", QuerySql.Build(new QueryModel(), KeywordCase.Upper));
    }

    [Fact]
    public void OneTable_WithoutColumns_SelectsEverything()
    {
        var model = new QueryModel();
        model.AddTable(Customers, 0, 0);

        Assert.Equal("SELECT * FROM CUSTOMERS C", QuerySql.Text(model));
    }

    [Fact]
    public void JoinedTables_AreWrittenInCanvasOrder_WithTheirJoins()
    {
        var model = new QueryModel();
        model.AddTable(Customers, 0, 0, Keys);
        model.AddTable(Orders, 0, 0, Keys);
        model.AddTable(Lines, 0, 0, Keys);

        Assert.Equal(
            "SELECT * FROM CUSTOMERS C JOIN ORDERS O ON O.CUSTOMER_ID = C.ID JOIN ORDER_LINES OL ON OL.ORDER_ID = O.ID",
            QuerySql.Text(model));
    }

    [Fact]
    public void ATableJoinedOnlyToALaterOne_WaitsForIt()
    {
        var model = new QueryModel();
        model.AddTable(Lines, 0, 0, Keys);
        model.AddTable(Customers, 0, 0, Keys);
        model.AddTable(Orders, 0, 0, Keys);

        Assert.Equal(
            "SELECT * FROM ORDER_LINES OL JOIN ORDERS O ON OL.ORDER_ID = O.ID JOIN CUSTOMERS C ON O.CUSTOMER_ID = C.ID",
            QuerySql.Text(model));
    }

    [Fact]
    public void ATableJoinedToNothing_ComesInWithCrossJoin()
    {
        var model = new QueryModel();
        model.AddTable(Customers, 0, 0);
        model.AddTable(Lines, 0, 0);

        Assert.Equal("SELECT * FROM CUSTOMERS C CROSS JOIN ORDER_LINES OL", QuerySql.Text(model));
    }

    [Theory]
    [InlineData(QueryJoinKind.Left, "LEFT JOIN", "RIGHT JOIN")]
    [InlineData(QueryJoinKind.Right, "RIGHT JOIN", "LEFT JOIN")]
    [InlineData(QueryJoinKind.Full, "FULL JOIN", "FULL JOIN")]
    public void OuterJoins_KeepTheirSide_WhicheverTableIsWrittenFirst(QueryJoinKind kind, string ordersFirst, string customersFirst)
    {
        // The join's left column is ORDERS.CUSTOMER_ID (the foreign key side).
        var a = new QueryModel();
        a.AddTable(Orders, 0, 0, Keys);
        a.AddTable(Customers, 0, 0, Keys);
        a.SetKind(a.Joins[0], kind);
        var b = new QueryModel();
        b.AddTable(Customers, 0, 0, Keys);
        b.AddTable(Orders, 0, 0, Keys);
        b.SetKind(b.Joins[0], kind);

        Assert.Contains($"FROM ORDERS O {ordersFirst} CUSTOMERS C ON", QuerySql.Text(a));
        Assert.Contains($"FROM CUSTOMERS C {customersFirst} ORDERS O ON", QuerySql.Text(b));
    }

    [Fact]
    public void SeveralJoinsBetweenTwoTables_AreOneOn()
    {
        var model = new QueryModel();
        var customers = model.AddTable(Customers, 0, 0, Keys);
        var orders = model.AddTable(Orders, 0, 0, Keys);
        model.Join(orders.Column("AMOUNT")!, customers.Column("CITY")!);

        Assert.EndsWith("JOIN ORDERS O ON O.CUSTOMER_ID = C.ID AND O.AMOUNT = C.CITY", QuerySql.Text(model));
    }

    [Fact]
    public void OutputColumns_FirstDistinct_AndOutputNames()
    {
        var model = new QueryModel();
        var customers = model.AddTable(Customers, 0, 0);
        customers.Column("NAME")!.IsSelected = true;
        customers.Column("CITY")!.IsSelected = true;
        model.Columns[1].OutputName = "Home Town";
        model.Columns[0].OutputName = "who";
        model.Distinct = true;
        model.First = 5;

        Assert.Equal("SELECT FIRST 5 DISTINCT C.NAME AS WHO, C.CITY AS \"Home Town\" FROM CUSTOMERS C", QuerySql.Text(model));
    }

    [Fact]
    public void Aggregates_GroupByTheOtherShownColumns_AndTheirCriteriaGoInHaving()
    {
        var model = new QueryModel();
        model.AddTable(Customers, 0, 0, Keys);
        var orders = model.AddTable(Orders, 0, 0, Keys);
        model.Tables[0].Column("NAME")!.IsSelected = true;
        orders.Column("AMOUNT")!.IsSelected = true;
        orders.Column("ID")!.IsSelected = true;
        model.Columns[1].Aggregate = QueryAggregate.Sum;
        model.Columns[1].Criteria = "> 100";
        model.Columns[1].Sort = QuerySort.Descending;
        model.Columns[2].Aggregate = QueryAggregate.Count;

        Assert.Equal(
            "SELECT C.NAME, SUM(O.AMOUNT), COUNT(O.ID) FROM CUSTOMERS C JOIN ORDERS O ON O.CUSTOMER_ID = C.ID "
            + "GROUP BY C.NAME HAVING SUM(O.AMOUNT) > 100 ORDER BY SUM(O.AMOUNT) DESC",
            QuerySql.Text(model));
    }

    [Fact]
    public void HiddenRows_StillFilterAndSort()
    {
        var model = new QueryModel();
        var customers = model.AddTable(Customers, 0, 0);
        customers.Column("NAME")!.IsSelected = true;
        customers.Column("CITY")!.IsSelected = true;
        model.Columns[1].Shown = false;
        model.Columns[1].Criteria = "'Paris'";
        model.Columns[1].Sort = QuerySort.Ascending;
        model.Columns[0].Criteria = "like 'A%' or c.name is null";

        Assert.Equal(
            "SELECT C.NAME FROM CUSTOMERS C WHERE (C.NAME like 'A%' or c.name is null) AND C.CITY = 'Paris' ORDER BY C.CITY",
            QuerySql.Text(model));
    }

    [Theory]
    [InlineData("> 10", "X > 10")]
    [InlineData("<>3", "X <>3")]
    [InlineData("10", "X = 10")]
    [InlineData("'Notes'", "X = 'Notes'")]
    [InlineData("null", "X IS NULL")]
    [InlineData("is not null", "X is not null")]
    [InlineData("in (1, 2)", "X in (1, 2)")]
    [InlineData("between 1 and 2", "X between 1 and 2")]
    [InlineData("starting with 'A'", "X starting with 'A'")]
    [InlineData("  not like 'A%' ", "X not like 'A%'")]
    public void Criteria_WithoutAnOperator_MeanEquals(string criteria, string expected)
    {
        Assert.Equal(expected, QuerySql.Condition("X", criteria));
    }

    [Fact]
    public void MixedCaseAndKeywordNames_AreQuoted()
    {
        var model = new QueryModel();
        var table = model.AddTable(Relation("Mixed Case", ["Inner Name", "ORDER"]), 0, 0);
        table.Column("Inner Name")!.IsSelected = true;
        table.Column("ORDER")!.IsSelected = true;

        Assert.Equal("SELECT MC.\"Inner Name\", MC.\"ORDER\" FROM \"Mixed Case\" MC", QuerySql.Text(model));
    }

    [Fact]
    public void Build_LaysItOut_InThePreferredKeywordCase()
    {
        var model = new QueryModel();
        model.AddTable(Customers, 0, 0, Keys);
        model.AddTable(Orders, 0, 0, Keys);

        var sql = QuerySql.Build(model, KeywordCase.Lower);

        Assert.Contains("\n", sql);
        Assert.StartsWith("select", sql);
        Assert.Contains("join ORDERS O", sql);
    }
}
