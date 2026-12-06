using System.Text.Json;
using FireStudio.App.Features.QueryBuilder;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.QueryBuilder;

public sealed class QueryModelTests
{
    internal static OutlineRelation Relation(string name, string[] columns, string[]? key = null, bool view = false) => new()
    {
        Name = name,
        IsView = view,
        Columns = [.. columns.Select(c => new OutlineItem { Name = c, DataType = "INTEGER" })],
        PrimaryKey = key ?? [],
    };

    internal static OutlineForeignKey Key(string table, string[] columns, string referenced, string[] referencedColumns) => new()
    {
        Name = "FK_" + table,
        Table = table,
        Columns = columns,
        ReferencedTable = referenced,
        ReferencedColumns = referencedColumns,
    };

    internal static readonly OutlineRelation Customers = Relation("CUSTOMERS", ["ID", "NAME", "CITY"], ["ID"]);
    internal static readonly OutlineRelation Orders = Relation("ORDERS", ["ID", "CUSTOMER_ID", "AMOUNT"], ["ID"]);
    internal static readonly OutlineRelation Lines = Relation("ORDER_LINES", ["ORDER_ID", "LINE_NO", "QTY"]);

    internal static readonly OutlineForeignKey[] Keys =
    [
        Key("ORDERS", ["CUSTOMER_ID"], "CUSTOMERS", ["ID"]),
        Key("ORDER_LINES", ["ORDER_ID"], "ORDERS", ["ID"]),
    ];

    [Fact]
    public void Aliases_AreTheNamesInitials_MadeUnique_AndNeverAKeyword()
    {
        var model = new QueryModel();

        Assert.Equal("C", model.AddTable(Customers, 0, 0).Alias);
        Assert.Equal("C2", model.AddTable(Customers, 0, 0).Alias);
        Assert.Equal("OL", model.AddTable(Lines, 0, 0).Alias);
        Assert.Equal("MC", model.AddTable(Relation("Mixed Case", ["A"]), 0, 0).Alias);
        Assert.Equal("AS2", model.AddTable(Relation("ACCOUNT_STATUS", ["A"]), 0, 0).Alias);
        Assert.Equal("RR", model.AddTable(Relation("RDB$RELATIONS", ["A"]), 0, 0).Alias);
    }

    [Fact]
    public void Columns_KnowTheirKeys()
    {
        var model = new QueryModel();
        var orders = model.AddTable(Orders, 0, 0, Keys);

        Assert.True(orders.Column("ID")!.IsPrimaryKey);
        Assert.True(orders.Column("CUSTOMER_ID")!.IsForeignKey);
        Assert.False(orders.Column("AMOUNT")!.IsForeignKey);
    }

    [Fact]
    public void AddingATable_JoinsItAlongForeignKeys_InEitherDirection()
    {
        var model = new QueryModel();
        var orders = model.AddTable(Orders, 0, 0, Keys);
        var customers = model.AddTable(Customers, 200, 0, Keys);
        var lines = model.AddTable(Lines, 400, 0, Keys);

        Assert.Equal(2, model.Joins.Count);
        Assert.Equal((orders.Column("CUSTOMER_ID"), customers.Column("ID")), (model.Joins[0].Left, model.Joins[0].Right));
        Assert.Equal((lines.Column("ORDER_ID"), orders.Column("ID")), (model.Joins[1].Left, model.Joins[1].Right));
        Assert.All(model.Joins, j => Assert.Equal(QueryJoinKind.Inner, j.Kind));
    }

    [Fact]
    public void AMultiColumnKey_JoinsEveryColumn_AndOnlyOneKeyJoinsAPairOfTables()
    {
        var regions = Relation("REGIONS", ["COUNTRY", "CODE"], ["COUNTRY", "CODE"]);
        var people = Relation("PEOPLE", ["ID", "COUNTRY", "REGION", "HOME_COUNTRY", "HOME_REGION"]);
        OutlineForeignKey[] keys =
        [
            Key("PEOPLE", ["COUNTRY", "REGION"], "REGIONS", ["COUNTRY", "CODE"]),
            Key("PEOPLE", ["HOME_COUNTRY", "HOME_REGION"], "REGIONS", ["COUNTRY", "CODE"]),
        ];
        var model = new QueryModel();
        model.AddTable(regions, 0, 0, keys);
        model.AddTable(people, 0, 0, keys);

        Assert.Equal(["COUNTRY=COUNTRY", "REGION=CODE"], model.Joins.Select(j => j.Left.Name + "=" + j.Right.Name));
    }

    [Fact]
    public void ASelfReference_JoinsASecondCopyOfTheTable()
    {
        var employees = Relation("EMPLOYEES", ["ID", "BOSS_ID"], ["ID"]);
        OutlineForeignKey[] keys = [Key("EMPLOYEES", ["BOSS_ID"], "EMPLOYEES", ["ID"])];
        var model = new QueryModel();
        var first = model.AddTable(employees, 0, 0, keys);
        Assert.Empty(model.Joins);

        var second = model.AddTable(employees, 0, 0, keys);

        var join = Assert.Single(model.Joins);
        Assert.Equal((second.Column("BOSS_ID"), first.Column("ID")), (join.Left, join.Right));
    }

    [Fact]
    public void Join_RefusesTheSameTableAndDuplicates_AndFollowsThePairsOrientationAndKind()
    {
        var model = new QueryModel();
        var customers = model.AddTable(Customers, 0, 0);
        var orders = model.AddTable(Orders, 0, 0);

        Assert.Null(model.Join(customers.Column("ID")!, customers.Column("NAME")!));
        var first = model.Join(orders.Column("CUSTOMER_ID")!, customers.Column("ID")!)!;
        model.SetKind(first, QueryJoinKind.Left);
        Assert.Null(model.Join(orders.Column("CUSTOMER_ID")!, customers.Column("ID")!));

        var second = model.Join(customers.Column("CITY")!, orders.Column("AMOUNT")!)!;

        Assert.Equal(orders, second.Left.Table);
        Assert.Equal(QueryJoinKind.Left, second.Kind);
        model.SetKind(second, QueryJoinKind.Full);
        Assert.Equal(QueryJoinKind.Full, first.Kind);
    }

    [Fact]
    public void TickingAColumn_AddsItsOutputRow_AndRemovingTheRowUnticksIt()
    {
        var model = new QueryModel();
        var customers = model.AddTable(Customers, 0, 0);
        var name = customers.Column("NAME")!;

        name.IsSelected = true;
        var row = Assert.Single(model.Columns);
        Assert.Equal("C.NAME", row.Source);

        model.Columns.Remove(row);
        Assert.False(name.IsSelected);

        name.IsSelected = true;
        name.IsSelected = false;
        Assert.Empty(model.Columns);
    }

    [Fact]
    public void RemovingATable_RemovesItsJoinsAndRows()
    {
        var model = new QueryModel();
        model.AddTable(Customers, 0, 0, Keys);
        var orders = model.AddTable(Orders, 0, 0, Keys);
        orders.Column("AMOUNT")!.IsSelected = true;

        model.RemoveTable(orders);

        Assert.Single(model.Tables);
        Assert.Empty(model.Joins);
        Assert.Empty(model.Columns);
    }

    [Fact]
    public void Changed_IsRaisedForEveryChange()
    {
        var model = new QueryModel();
        var count = 0;
        model.Changed += (_, _) => count++;

        var customers = model.AddTable(Customers, 0, 0);
        var afterAdd = count;
        customers.X = 50;
        customers.Column("NAME")!.IsSelected = true;
        model.Columns[0].Criteria = "'x'";
        model.Distinct = true;

        Assert.True(afterAdd > 0);
        Assert.True(count >= afterAdd + 4);
    }

    [Fact]
    public void State_RoundTripsThroughJson()
    {
        var model = new QueryModel();
        var customers = model.AddTable(Customers, 10, 20, Keys);
        var orders = model.AddTable(Orders, 300, 40, Keys);
        model.SetKind(model.Joins[0], QueryJoinKind.Left);
        customers.Column("NAME")!.IsSelected = true;
        orders.Column("AMOUNT")!.IsSelected = true;
        model.Columns[1].Aggregate = QueryAggregate.Sum;
        model.Columns[1].OutputName = "total";
        model.Columns[0].Sort = QuerySort.Descending;
        model.Columns[0].Criteria = "like 'A%'";
        model.First = 10;

        var json = JsonSerializer.Serialize(model.ToState());
        var restored = QueryModel.FromState(JsonSerializer.Deserialize<QueryModelState>(json)!);

        Assert.Equal(QuerySql.Text(model), QuerySql.Text(restored));
        Assert.Equal((300d, 40d), (restored.Tables[1].X, restored.Tables[1].Y));
        Assert.True(restored.Tables[0].Column("NAME")!.IsSelected);
        Assert.True(restored.Tables[1].Column("CUSTOMER_ID")!.IsForeignKey);
    }

    [Fact]
    public void FromState_LeavesOutWhatRefersToMissingTablesOrColumns()
    {
        var state = new QueryModelState
        {
            Tables = [new("CUSTOMERS", "C", false, 0, 0, [new("ID", "INTEGER", true, false)])],
            Joins = [new("C", "ID", "X", "ID", QueryJoinKind.Inner)],
            Columns = [new("C", "ID", "", true, QueryAggregate.None, QuerySort.None, ""), new("C", "GONE", "", true, QueryAggregate.None, QuerySort.None, "")],
        };

        var model = QueryModel.FromState(state);

        Assert.Single(model.Tables);
        Assert.Empty(model.Joins);
        Assert.Single(model.Columns);
    }
}
