using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class SqlFormatterTests
{
    private static string Format(string sql, KeywordCase keywordCase = KeywordCase.Upper)
    {
        Assert.True(SqlFormatter.TryFormat(sql, keywordCase, out var formatted));
        // Formatting again changes nothing.
        Assert.True(SqlFormatter.TryFormat(formatted, keywordCase, out var again));
        Assert.Equal(formatted, again);
        return formatted;
    }

    // Raw string literals take this file's line endings; the formatter keeps the text's (\n here).
    private static void Same(string expected, string actual) => Assert.Equal(expected.ReplaceLineEndings("\n"), actual);

    [Fact]
    public void Select_ClausesOnTheirOwnLines_OneColumnPerLine()
    {
        Same(
            """
            SELECT id,
                name,
                COUNT(*)
            FROM employee
            WHERE dept = 10
                AND salary > 100
                OR name LIKE 'A%'
            GROUP BY id, name
            HAVING COUNT(*) > 1
            ORDER BY name
            """,
            Format("select id, name, count (*) from employee where dept = 10 and salary > 100 or name like 'A%' group by id, name having count(*) > 1 order by name"));
    }

    [Theory]
    [InlineData(KeywordCase.Upper, "SELECT CAST(x AS VARCHAR(10)), current_date_x\nFROM t")]
    [InlineData(KeywordCase.Lower, "select cast(x as varchar(10)), current_date_x\nfrom t")]
    [InlineData(KeywordCase.AsTyped, "Select Cast(x As VarChar(10)), current_date_x\nFrom t")]
    public void KeywordCase_AppliesToKeywordsTypesAndBuiltIns_NotNames(KeywordCase keywordCase, string expected)
    {
        // One column on the SELECT line, then the next one indented.
        Same(expected.Replace(", current", ",\n    current"),
            Format("Select Cast(x As VarChar(10)), current_date_x From t", keywordCase));
    }

    [Fact]
    public void Joins_AreIndented_WithTheirConditions()
    {
        Same(
            """
            SELECT e.name
            FROM employee e
                LEFT OUTER JOIN department d ON d.id = e.dept
                    AND d.active = 1
                JOIN project p ON p.lead = e.id
            WHERE e.id BETWEEN 1 AND 10
            """,
            Format("SELECT e.name FROM employee e LEFT OUTER JOIN department d ON d.id = e.dept AND d.active = 1 JOIN project p ON p.lead = e.id WHERE e.id BETWEEN 1 AND 10"));
    }

    [Fact]
    public void Subquery_IsLaidOutOneIndentDeeper_OtherParenthesesStayInline()
    {
        Same(
            """
            SELECT name
            FROM employee
            WHERE dept IN (
                SELECT id
                FROM department
                WHERE budget > 0
            )
                AND id IN (1, 2, 3)
            """,
            Format("select name from employee where dept in (select id from department where budget > 0) and id in (1,2, 3)"));
    }

    [Fact]
    public void InsertUpdateDelete()
    {
        Same(
            """
            INSERT INTO t (a, b)
            VALUES (1, 'x');
            UPDATE t
            SET a = 2,
                b = 'y'
            WHERE a = 1;
            DELETE FROM t
            WHERE a IS DISTINCT FROM 2;
            """,
            Format("insert into t (a, b) values (1, 'x'); update t set a = 2, b = 'y' where a = 1; delete from t where a is distinct from 2;"));
    }

    [Fact]
    public void Psql_BlocksAreIndented()
    {
        Same(
            """
            EXECUTE BLOCK
            RETURNS (n INTEGER)
            AS
            DECLARE VARIABLE i INTEGER = 0;
            BEGIN
                FOR SELECT id
                FROM employee
                INTO :n
                DO
                BEGIN
                    IF (n > 10) THEN
                        i = i + 1;
                    ELSE
                    BEGIN
                        n = 0;
                    END
                    SUSPEND;
                END
            END
            """,
            Format("execute block returns (n integer) as declare variable i integer = 0; begin for select id from employee into :n do begin if (n > 10) then i = i + 1; else begin n = 0; end suspend; end end"));
    }

    [Fact]
    public void CaseExpression_StaysInline()
    {
        Same(
            """
            SELECT CASE WHEN a = 1 THEN 'one' ELSE 'other' END AS label
            FROM t
            """,
            Format("select case when a = 1 then 'one' else 'other' end as label from t"));
    }

    [Fact]
    public void StringsQuotedNamesAndComments_AreKeptAsWritten()
    {
        Same(
            """
            -- the header
            SELECT "Mixed Name", q'{select from}', 'and  or' -- trailing
            FROM t /* inline */
            WHERE a = 1
            """.Replace("\"Mixed Name\", q'", "\"Mixed Name\",\n    q'").Replace("}', 'and", "}',\n    'and"),
            Format("-- the header\nselect \"Mixed Name\", q'{select from}', 'and  or' -- trailing\nfrom t /* inline */ where a = 1"));
    }

    [Fact]
    public void BetweenStatements_BlankLinesCommentsAndSetTermStay()
    {
        var sql = "select 1 from rdb$database;\n\n-- next\nset term ^ ;\ncreate procedure p as begin suspend; end^\nset term ; ^\nselect 2 from rdb$database;";
        Same(
            "SELECT 1\nFROM rdb$database;\n\n-- next\nset term ^ ;\nCREATE PROCEDURE p\nAS\nBEGIN\n    SUSPEND;\nEND^\nset term ; ^\nSELECT 2\nFROM rdb$database;",
            Format(sql));
    }

    [Fact]
    public void StatementsOnOneLine_GetALineEach_AndCrLfIsKept()
    {
        Assert.Equal("SELECT 1\r\nFROM a;\r\nSELECT 2\r\nFROM b;", Format("select 1\r\nfrom a; select 2 from b;"));
        Assert.Equal("SELECT 1\r\nFROM a;\r\n", Format("select 1\r\nfrom a;\r\n"));
    }

    [Fact]
    public void Operators_KeepTheirSpacing_AndStayWhole()
    {
        Same("SELECT a||b, x<>y, z >= -1\nFROM t".Replace(", x", ",\n    x").Replace(", z", ",\n    z"),
            Format("select a||b, x<>y, z >= -1 from t"));
    }

    [Fact]
    public void Unfinished_AndEmptyText_DoNotFail()
    {
        Same("", Format(""));
        Same("SELECT 'open", Format("select 'open"));
        // A comment after a comma stays at the end of its line.
        Assert.Equal("SELECT a, /* open", Format("select a, /* open"));
    }

    [Fact]
    public void SameMeaning_TellsChangedTextApart()
    {
        Assert.True(SqlFormatter.SameMeaning("select a from t", "SELECT a\nFROM t"));
        Assert.False(SqlFormatter.SameMeaning("select a from t", "select b from t"));
        Assert.False(SqlFormatter.SameMeaning("select 'a' from t", "select 'A' from t"));
        Assert.False(SqlFormatter.SameMeaning("select 1; select 2", "select 1 select 2"));
    }
}
