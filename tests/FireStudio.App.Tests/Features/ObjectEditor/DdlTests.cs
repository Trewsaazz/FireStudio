using FireStudio.App.Features.ObjectEditor;

namespace FireStudio.App.Tests.Features.ObjectEditor;

public class DdlTests
{
    [Theory]
    [InlineData("orders", "ORDERS")]                 // plain: stored upper case, as unquoted SQL would
    [InlineData("  Order_Lines$2 ", "ORDER_LINES$2")]
    [InlineData("\"Mixed Case\"", "Mixed Case")]     // quoted: kept as typed, without the quotes
    [InlineData("\"say \"\"hi\"\"\"", "say \"hi\"")]
    [InlineData("has space", "has space")]           // not an identifier: kept, and quoted when written
    [InlineData("1st", "1st")]
    public void StoredName_FollowsFirebirdRules(string typed, string expected)
    {
        Assert.Equal(expected, Ddl.StoredName(typed));
    }

    [Fact]
    public void Quote_And_Literal_EscapeTheirQuotes()
    {
        Assert.Equal("\"A\"\"B\"", Ddl.Quote("A\"B"));
        Assert.Equal("'it''s'", Ddl.Literal("it's"));
    }

    [Fact]
    public void Comment_SetsOrClearsADescription()
    {
        Assert.Equal("comment on sequence \"S\" is 'Order numbers'", Ddl.Comment("sequence", "S", "Order numbers"));
        Assert.Equal("comment on sequence \"S\" is null", Ddl.Comment("sequence", "S", "  "));
    }

    [Fact]
    public void Script_EndsEveryStatement()
    {
        Assert.Equal($"a;{Environment.NewLine}{Environment.NewLine}b;", Ddl.Script(["a", "b"]));
    }

    [Theory]
    [InlineData("FULL_NAME", "FULL_NAME")]
    [InlineData("Full Name", "\"Full Name\"")]
    [InlineData("Abc", "\"Abc\"")]
    public void TypedName_TypesBackToTheSameStoredName(string stored, string typed)
    {
        Assert.Equal(typed, Ddl.TypedName(stored));
        Assert.Equal(stored, Ddl.StoredName(typed));
    }

    [Fact]
    public void SplitNames_KeepsCommasInsideQuotes()
    {
        Assert.Equal(["a", "\"b, c\"", "D"], Ddl.SplitNames(" a, \"b, c\" ,, D "));
        Assert.Empty(Ddl.SplitNames("  "));
    }

    [Fact]
    public void Drop_NamesTheObjectAndWarnsAboutATablesRows()
    {
        Assert.Equal("drop sequence \"ORDER_NUMBERS\"", ObjectEditors.DropStatement(FireStudio.Bridge.DatabaseObjectType.Generator, "ORDER_NUMBERS"));
        Assert.Equal("drop index \"IX\"", ObjectEditors.DropStatement(FireStudio.Bridge.DatabaseObjectType.Index, "IX"));
        Assert.Equal("Drop the table CUSTOMER and all its rows? This cannot be undone.",
            ObjectEditors.DropPrompt(FireStudio.Bridge.DatabaseObjectType.Table, "CUSTOMER"));
    }
}
