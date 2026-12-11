using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class SqlScriptTests
{
    private static string[] Texts(string script) => SqlScript.Split(script).Select(s => s.Text).ToArray();

    [Fact]
    public void Split_OnSemicolons_OutsideStringsCommentsAndQuotedNames()
    {
        Assert.Equal(
            ["select 'a;b' from t", "select \"x;y\" from u", "select 3 from v"], // A comment before the ";" is left out.
            Texts("select 'a;b' from t;\n-- skip; this\nselect \"x;y\" from u /* ; */;\nselect 3 from v"));
    }

    [Fact]
    public void Split_ReportsWhereEachStatementIs()
    {
        const string script = "  select 1;\n\n-- note\nselect 2 ;";
        var statements = SqlScript.Split(script);

        Assert.Equal(2, statements[0].Start);
        Assert.Equal(11, statements[0].Stop); // Just past its ";".
        Assert.Equal(script.IndexOf("select 2", StringComparison.Ordinal), statements[1].Start);
        Assert.Equal(script.Length, statements[1].Stop);
    }

    [Fact]
    public void Split_KeepsARoutineWhole_DeclarationsAndBodyIncluded()
    {
        const string procedure = """
            create or alter procedure add_one (x integer) returns (y integer)
            as
              declare variable step integer = 1;
            begin
              y = case when x is null then 0 else x + step end;
              if (y > 10) then
              begin
                y = 10;
              end
              suspend;
            end
            """;

        Assert.Equal([procedure, "select 1 from rdb$database"], Texts(procedure + ";\nselect 1 from rdb$database;"));
    }

    [Fact]
    public void Split_ExecuteBlockAndTriggers_AreRoutines()
    {
        Assert.Equal(2, SqlScript.Split("execute block as declare i int = 0; begin i = 1; end; select 1 from rdb$database").Count);
        Assert.Single(SqlScript.Split("recreate trigger t for orders before insert as begin new.id = 1; end"));
    }

    [Fact]
    public void Split_RoutineWithoutBody_EndsAtItsSemicolon()
    {
        Assert.Equal(
            ["create function f (x int) returns int external name 'm!f' engine udr", "alter trigger t inactive", "select 1 from rdb$database"],
            Texts("create function f (x int) returns int external name 'm!f' engine udr; alter trigger t inactive; select 1 from rdb$database;"));
    }

    [Fact]
    public void Split_FollowsSetTerm_AndLeavesItOut()
    {
        const string script = """
            set term ^ ;
            create procedure p as begin exit; end^
            select 1 from rdb$database^
            set term ; ^
            select 2 from rdb$database;
            """;

        Assert.Equal(
            ["create procedure p as begin exit; end", "select 1 from rdb$database", "select 2 from rdb$database"],
            Texts(script));
    }

    [Fact]
    public void Split_WithAnOffset_PlacesStatementsInTheLargerText()
    {
        var statement = Assert.Single(SqlScript.Split("select 1", offset: 100));
        Assert.Equal(100, statement.Start);
        Assert.Equal(108, statement.Stop);
    }

    [Fact]
    public void Split_EmptyOrOnlyComments_HasNone()
    {
        Assert.Empty(SqlScript.Split("  -- nothing\n/* here */ ;"));
    }

    [Theory]
    [InlineData(0, "select 1")]   // At its start
    [InlineData(9, "select 1")]   // Right after its ";"
    [InlineData(10, "select 1")]  // On the blank line below: the one above
    [InlineData(13, "select 2")]  // Inside the second
    public void StatementAt_PicksTheStatementForTheCaret(int caret, string expected)
    {
        var statements = SqlScript.Split("select 1;\n\nselect 2;");

        Assert.Equal(expected, SqlScript.StatementAt(statements, caret)?.Text);
    }

    [Fact]
    public void StatementAt_BeforeTheFirst_PicksTheFirst()
    {
        var statements = SqlScript.Split("-- header\nselect 1;");

        Assert.Equal("select 1", SqlScript.StatementAt(statements, 0)?.Text);
        Assert.Null(SqlScript.StatementAt([], 0));
    }

    [Fact]
    public void ErrorPosition_ReadsFirebirdsLineAndColumn()
    {
        const string message = "Dynamic SQL Error\n-SQL error code = -104\n-Token unknown - line 2, column 8\n-frm";

        Assert.Equal((2, 8), SqlScript.ErrorPosition(message));
        Assert.Null(SqlScript.ErrorPosition("Table unknown"));
        Assert.Equal(12, SqlScript.OffsetOf("select *\nfrom   frm", 2, 4)); // Line 2 starts at 9.
    }

    [Fact]
    public void OffsetOf_CountsFirebirdsColumnsInUtf8Bytes()
    {
        // 'é😀' is 8 UTF-8 bytes but 5 UTF-16 units with its quotes: Firebird's column 23 is NOPE.
        const string statement = "select 'é😀' as a, nope from x";

        Assert.Equal(statement.IndexOf("nope", StringComparison.Ordinal), SqlScript.OffsetOf(statement, 1, 23));
    }

    [Fact]
    public void OffsetOf_CountsBytesOnTheNamedLineOnly()
    {
        const string statement = "select 'ü'\nfrom é where nope = 1";

        Assert.Equal(statement.IndexOf("nope", StringComparison.Ordinal), SqlScript.OffsetOf(statement, 2, 15));
    }

    [Fact]
    public void FindStartFromCaret_FindsCurrentOrNextStatement_AndPreservesSetTerm()
    {
        const string sql = "select 1;\n\nset term ^ ;\ncreate procedure p as\nbegin\nend^\nselect 2^";

        var insideFirst = SqlScript.FindStartFromCaret(sql, 3);
        Assert.Equal(new CaretScriptStart(0, 1, 1, ";"), insideFirst);

        var afterFirstSemicolon = SqlScript.FindStartFromCaret(sql, sql.IndexOf(';') + 1);
        Assert.Equal(new CaretScriptStart(sql.IndexOf("create procedure", StringComparison.Ordinal), 4, 1, "^"), afterFirstSemicolon);

        var insideSecond = SqlScript.FindStartFromCaret(sql, sql.IndexOf("begin", StringComparison.Ordinal));
        Assert.Equal(new CaretScriptStart(sql.IndexOf("create procedure", StringComparison.Ordinal), 4, 1, "^"), insideSecond);

        var atEnd = SqlScript.FindStartFromCaret(sql, sql.Length);
        Assert.Null(atEnd);
    }
}
