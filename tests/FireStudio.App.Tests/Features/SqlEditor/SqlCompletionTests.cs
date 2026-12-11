using FireStudio.App.Features.SqlEditor;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class SqlCompletionTests
{
    private static OutlineItem Item(string name, string type = "INTEGER") => new() { Name = name, DataType = type };

    private static OutlineRelation Relation(string name, bool view = false, bool system = false, params string[] columns) => new()
    {
        Name = name,
        IsView = view,
        IsSystem = system,
        Columns = [.. columns.Select(c => Item(c))],
    };

    private static readonly SchemaOutline Outline = new()
    {
        Relations =
        [
            Relation("CUSTOMERS", columns: ["ID", "NAME", "CITY"]),
            Relation("CUSTOMER_TOTALS", view: true, columns: ["CUSTOMER_ID", "TOTAL"]),
            Relation("Mixed Case", columns: ["Inner Name", "ORDER"]),
            Relation("ORDERS", columns: ["ID", "CUSTOMER_ID", "AMOUNT"]),
            Relation("RDB$DATABASE", system: true, columns: ["RDB$RELATION_ID"]),
        ],
        Routines =
        [
            new() { Kind = OutlineRoutineKind.Procedure, Package = "", Name = "LIST_ORDERS", Selectable = true,
                Inputs = [Item("CUSTOMER_ID")], Outputs = [Item("ORDER_ID"), Item("DUE", "DATE")], ReturnType = "" },
            new() { Kind = OutlineRoutineKind.Procedure, Package = "", Name = "TOUCH", Selectable = false,
                Inputs = [Item("ID")], Outputs = [], ReturnType = "" },
            new() { Kind = OutlineRoutineKind.Function, Package = "", Name = "TWICE",
                Inputs = [Item("X")], Outputs = [], ReturnType = "BIGINT" },
            new() { Kind = OutlineRoutineKind.Function, Package = "TOOLS", Name = "ADD_ONE",
                Inputs = [Item("X")], Outputs = [], ReturnType = "INTEGER" },
            new() { Kind = OutlineRoutineKind.Procedure, Package = "TOOLS", Name = "LOG_IT",
                Inputs = [Item("MESSAGE", "VARCHAR(100)")], Outputs = [], ReturnType = "" },
        ],
        Packages = [new() { Name = "TOOLS" }],
    };

    // The text with "|" marking the caret.
    private static SqlCompletionResult? Complete(string marked, SchemaOutline? outline = null)
    {
        var caret = marked.IndexOf('|', StringComparison.Ordinal);
        Assert.True(caret >= 0);
        return SqlCompletion.Complete(marked.Remove(caret, 1), caret, outline ?? Outline);
    }

    private static List<string> Names(string marked) =>
        [.. Complete(marked)!.Items.Where(i => i.Kind != SqlCompletionKind.Keyword).Select(i => i.Text)];

    [Theory]
    [InlineData("select * from |")]
    [InlineData("select * from cus|")]
    [InlineData("select * from customers c join |")]
    [InlineData("select * from customers c, |")]
    [InlineData("select * from customers c left outer join |")]
    public void AfterFromOrJoin_OffersRelationsAndSelectableProcedures_SystemOnesLast(string marked)
    {
        Assert.Equal(["CUSTOMERS", "CUSTOMER_TOTALS", "Mixed Case", "ORDERS", "LIST_ORDERS", "RDB$DATABASE"], Names(marked));
    }

    [Theory]
    [InlineData("update |")]
    [InlineData("insert into |")]
    [InlineData("merge into |")]
    public void AfterUpdateOrInto_OffersRelationsWithoutProcedures(string marked)
    {
        Assert.DoesNotContain("LIST_ORDERS", Names(marked));
        Assert.Contains("ORDERS", Names(marked));
    }

    [Fact]
    public void AfterExecuteProcedure_OffersProceduresOutsidePackages()
    {
        var items = Complete("execute procedure |")!.Items;

        Assert.Equal(["LIST_ORDERS", "TOUCH"], items.Select(i => i.Text));
        Assert.All(items, i => Assert.Equal(SqlCompletionKind.Procedure, i.Kind));
        Assert.Equal("(CUSTOMER_ID INTEGER) → (ORDER_ID INTEGER, DUE DATE)", items[0].Detail);
    }

    [Fact]
    public void AfterAlterOrDrop_OffersThatKindOnly()
    {
        Assert.Equal(["CUSTOMERS", "Mixed Case", "ORDERS", "RDB$DATABASE"], Names("alter table |"));
        Assert.Equal(["CUSTOMER_TOTALS"], Names("drop view |"));
        Assert.Equal(["TWICE"], Names("drop function |"));
    }

    [Theory]
    [InlineData("create table |")]
    [InlineData("recreate view |")]
    [InlineData("create procedure x|")]
    [InlineData("select 'from |")]
    [InlineData("select 1 -- from |")]
    [InlineData("select 1 /* from |")]
    [InlineData("select 12|")]
    [InlineData("select :para|")]
    public void Nothing_WhereANewNameIsTyped_OrInsideStringsCommentsNumbersAndParameters(string marked)
    {
        Assert.Null(Complete(marked));
    }

    [Fact]
    public void AfterAClosedStringOrComment_CompletionWorks()
    {
        Assert.NotNull(Complete("select 'a' |"));
        Assert.NotNull(Complete("select /* a */ |"));
        Assert.NotNull(Complete("select 'it''s' |"));
    }

    [Theory]
    [InlineData("select c.| from customers c")]
    [InlineData("select c.na| from customers as c")]
    [InlineData("select * from customers c where c.|")]
    [InlineData("select customers.| from customers")]
    [InlineData("select x.| from orders o join customers x on x.id = o.customer_id")]
    public void AfterAnAliasOrRelationAndADot_OffersItsColumns(string marked)
    {
        var items = Complete(marked)!.Items;

        Assert.Equal(["ID", "NAME", "CITY"], items.Select(i => i.Text));
        Assert.All(items, i => Assert.Equal(SqlCompletionKind.Column, i.Kind));
        Assert.Equal("INTEGER · CUSTOMERS", items[0].Detail);
    }

    [Fact]
    public void AfterARelationNotInTheStatementAndADot_OffersItsColumns()
    {
        Assert.Equal(["ID", "CUSTOMER_ID", "AMOUNT"], Names("select orders.|"));
    }

    [Fact]
    public void AfterASelectableProcedureAliasAndADot_OffersItsOutputs()
    {
        Assert.Equal(["ORDER_ID", "DUE"], Names("select l.| from list_orders(1) l"));
    }

    [Fact]
    public void AfterAPackageAndADot_OffersItsRoutines()
    {
        var items = Complete("select tools.|")!.Items;

        Assert.Equal(["ADD_ONE", "LOG_IT"], items.Select(i => i.Text));
        Assert.Equal("(X INTEGER) → INTEGER", items[0].Detail);
    }

    [Fact]
    public void AfterAnUnknownNameAndADot_OffersNothing()
    {
        Assert.Null(Complete("select nobody.|"));
    }

    [Fact]
    public void Elsewhere_OffersTheStatementsColumns_ThenFunctionsAndPackages_ThenKeywords()
    {
        var items = Complete("select | from customers c join orders o on o.customer_id = c.id")!.Items;

        var names = items.Where(i => i.Kind != SqlCompletionKind.Keyword).Select(i => i.Text);
        Assert.Equal(["ID", "NAME", "CITY", "CUSTOMER_ID", "AMOUNT", "TWICE", "TOOLS"], names);
        Assert.Contains(items, i => i is { Text: "SELECT", Kind: SqlCompletionKind.Keyword });
        Assert.Contains(items, i => i.Text == "COALESCE");
        Assert.Equal("INTEGER · C", items[0].Detail);
        Assert.Equal(SqlCompletionKind.Keyword, items[^1].Kind);
    }

    [Fact]
    public void Elsewhere_InAnUpdateOrAProcedureSelect_OffersItsColumns()
    {
        Assert.Contains("AMOUNT", Names("update orders set |"));
        Assert.Contains("DUE", Names("select | from list_orders(1)"));
    }

    [Fact]
    public void RightAfterARelationInFrom_OffersKeywordsOnly()
    {
        var items = Complete("select * from customers |")!.Items;

        Assert.All(items, i => Assert.Equal(SqlCompletionKind.Keyword, i.Kind));
        Assert.Contains(items, i => i.Text == "WHERE");
    }

    [Fact]
    public void OnlyTheCaretsStatementCounts()
    {
        Assert.DoesNotContain("AMOUNT", Names("select * from orders;\nselect | from customers"));
        Assert.Contains("AMOUNT", Names("select * from customers;\nselect | from orders"));
        Assert.DoesNotContain("NAME", Names("select * from customers;\n|"));
    }

    [Fact]
    public void TheResult_ReplacesTheWholeWordAtTheCaret()
    {
        var result = Complete("select * from cus|tomers where 1 = 1")!;

        Assert.Equal((14, 23), (result.Start, result.End));
        Assert.Equal("cus", result.Prefix);
    }

    [Fact]
    public void Names_AreQuotedWhenTheyNeedIt()
    {
        var items = Complete("select m.| from \"Mixed Case\" m")!.Items;

        Assert.Equal(["\"Inner Name\"", "\"ORDER\""], items.Select(i => i.InsertText));
        Assert.Equal("\"Mixed Case\"", Complete("select * from |")!.Items.Single(i => i.Text == "Mixed Case").InsertText);
        Assert.Equal("CUSTOMERS", Complete("select * from |")!.Items[0].InsertText);
    }

    [Fact]
    public void Keywords_FollowTheCaseBeingTyped()
    {
        Assert.Equal("where", Complete("select * from customers wh|")!.Items.First(i => i.Text == "WHERE").InsertText);
        Assert.Equal("WHERE", Complete("select * from customers WH|")!.Items.First(i => i.Text == "WHERE").InsertText);
    }

    [Fact]
    public void WithoutAnOutline_KeywordsAreStillOffered()
    {
        var result = SqlCompletion.Complete("sel", 3, null);

        Assert.NotNull(result);
        Assert.Contains(result.Items, i => i.Text == "SELECT");
    }

    [Fact]
    public void Matching_PutsThoseThatStartWithThePrefixFirst_ThenThoseThatContainIt()
    {
        IReadOnlyList<SqlCompletionItem> items =
        [
            new("ORDER_ID", "ORDER_ID", SqlCompletionKind.Column),
            new("ID", "ID", SqlCompletionKind.Column),
            new("CITY", "CITY", SqlCompletionKind.Column),
            new("IDENTITY", "IDENTITY", SqlCompletionKind.Keyword),
        ];

        Assert.Equal(["ID", "IDENTITY", "ORDER_ID", "CITY"], SqlCompletion.Matching(items, "i").Select(i => i.Text));
        Assert.Equal(["ID", "IDENTITY"], SqlCompletion.Matching(items, "\"id").Where(i => i.Text.StartsWith('I')).Select(i => i.Text));
        Assert.Equal(4, SqlCompletion.Matching(items, "").Count);
    }

    [Fact]
    public void TriggerRelation_CompletesNewAndOldWithItsColumns()
    {
        var outline = new SchemaOutline
        {
            Relations =
            [
                new OutlineRelation
                {
                    Name = "ORDERS",
                    IsView = false,
                    IsSystem = false,
                    PrimaryKey = ["ID"],
                    Columns =
                    [
                        new OutlineItem { Name = "ID", DataType = "INTEGER" },
                        new OutlineItem { Name = "AMOUNT", DataType = "NUMERIC(10,2)" },
                    ],
                },
            ],
            Routines = [],
            Packages = [],
            ForeignKeys = [],
        };

        var withoutRelation = SqlCompletion.Complete("begin new.", 10, outline);
        Assert.Null(withoutRelation);

        var withNew = SqlCompletion.Complete("begin new.", 10, outline, "ORDERS");
        Assert.NotNull(withNew);
        Assert.Equal(["ID", "AMOUNT"], withNew.Items.Select(i => i.Text));

        var withOld = SqlCompletion.Complete("begin old.", 10, outline, "ORDERS");
        Assert.NotNull(withOld);
        Assert.Equal(["ID", "AMOUNT"], withOld.Items.Select(i => i.Text));
    }
}
