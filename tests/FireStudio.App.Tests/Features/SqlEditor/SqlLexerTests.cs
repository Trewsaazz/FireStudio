using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class SqlLexerTests
{
    // Each token as "Kind:text", whitespace left out.
    private static string[] Lex(string sql) =>
        SqlLexer.Tokenize(sql).Select(t => $"{t.Kind}:{sql.Substring(t.Start, t.Length)}").ToArray();

    [Fact]
    public void Select_KeywordsNamesNumbersStringsAndOperators()
    {
        Assert.Equal(
            ["Keyword:select", "Identifier:name", "Operator:,", "Number:1.5e3", "Keyword:from", "Identifier:t",
             "Keyword:where", "Identifier:note", "Operator:=", "String:'it''s'"],
            Lex("select name, 1.5e3 from t where note = 'it''s'"));
    }

    [Fact]
    public void Comments_LineAndBlock_IncludingUnterminated()
    {
        Assert.Equal(["Comment:-- one", "Keyword:select", "Comment:/* two\nlines */", "Number:1", "Comment:/* open"],
            Lex("-- one\nselect /* two\nlines */ 1 /* open"));
    }

    [Fact]
    public void Strings_AlternativeQuotingHexAndUnterminated()
    {
        Assert.Equal(["String:q'{it's}'", "String:x'0AFF'", "String:Q'!a!'", "String:'open"],
            Lex("q'{it's}' x'0AFF' Q'!a!' 'open"));
    }

    [Fact]
    public void TypesBuiltInsAndFunctionCalls()
    {
        Assert.Equal(
            ["Keyword:select", "BuiltIn:count", "Operator:(", "Operator:*", "Operator:)", "Operator:,", "BuiltIn:cast",
             "Operator:(", "Identifier:x", "Keyword:as", "Type:varchar", "Operator:(", "Number:10", "Operator:)", "Operator:)",
             "Operator:,", "Function:my_udf", "Operator:(", "Operator:)", "Operator:,", "BuiltIn:current_date"],
            Lex("select count(*), cast(x as varchar(10)), my_udf(), current_date"));
    }

    [Fact]
    public void LeftIsAKeywordInAJoin_AndABuiltInWhenCalled()
    {
        var tokens = Lex("a left join b on left(a.x, 2) = b.y");
        Assert.Contains("Keyword:left", tokens);
        Assert.Contains("BuiltIn:left", tokens);
    }

    [Fact]
    public void ColumnListsAfterATableName_AreNotFunctionCalls()
    {
        Assert.Contains("Identifier:orders", Lex("insert into orders (id) values (1)"));
        Assert.Contains("Identifier:orders", Lex("create table orders (id integer)"));
        Assert.Contains("Identifier:orders", Lex("create index ix on orders (id)"));
    }

    [Fact]
    public void QuotedNamesParametersAndQualifiedNames()
    {
        Assert.Equal(
            ["Keyword:select", "QuotedIdentifier:\"My \"\"Col\"\"\"", "Keyword:from", "Identifier:rdb$database",
             "Keyword:where", "Identifier:a", "Operator:.", "Identifier:value", "Operator:=", "Parameter::id",
             "Keyword:or", "Identifier:b", "Operator:=", "Parameter:?"],
            Lex("select \"My \"\"Col\"\"\" from rdb$database where a.value = :id or b = ?"));
    }

    [Fact]
    public void HexNumbers_AndNumbersStartingWithADot()
    {
        Assert.Equal(["Number:0xFF", "Number:.5", "Number:12"], Lex("0xFF .5 12"));
    }
}
