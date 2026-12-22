using FireStudio.App.Features.TableData;

namespace FireStudio.App.Tests.Features.TableData;

public class TableQueryTests
{
    [Theory]
    [InlineData("CUSTOMERS", "\"CUSTOMERS\"")]
    [InlineData("Mixed Case", "\"Mixed Case\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    public void Quote_EscapesIdentifiers(string identifier, string expected)
    {
        Assert.Equal(expected, TableQuery.Quote(identifier));
    }

    [Fact]
    public void Build_FirstPage_FetchesOneExtraRow()
    {
        Assert.Equal("select * from \"CUSTOMERS\" rows 1 to 201",
            TableQuery.Build("CUSTOMERS", filter: null, sortColumn: null, descending: false, skip: 0, take: 200));
    }

    [Fact]
    public void Build_NextPage_StartsAfterTheLoadedRows()
    {
        Assert.Equal("select * from \"T\" rows 201 to 401",
            TableQuery.Build("T", null, null, false, skip: 200, take: 200));
    }

    [Fact]
    public void Build_WithFilterAndSort()
    {
        Assert.Equal("select * from \"CUSTOMERS\" where (\nCITY = 'Madrid'\n) order by \"NAME\" desc rows 1 to 11",
            TableQuery.Build("CUSTOMERS", "  CITY = 'Madrid' ", "NAME", descending: true, skip: 0, take: 10));
    }

    [Fact]
    public void Build_UsesPrimaryKeyTieBreakAndDbKeyFallback()
    {
        Assert.Equal("select * from \"CUSTOMERS\" order by \"ID\" rows 1 to 11",
            TableQuery.Build("CUSTOMERS", null, null, false, 0, 10, tieBreak: ["ID"]));
        Assert.Equal("select * from \"CUSTOMERS\" order by \"CITY\" asc, \"ID\" rows 1 to 11",
            TableQuery.Build("CUSTOMERS", null, "CITY", false, 0, 10, tieBreak: ["ID"]));
        Assert.Equal("select * from \"CUSTOMERS\" order by \"ID\" desc rows 1 to 11",
            TableQuery.Build("CUSTOMERS", null, "ID", true, 0, 10, tieBreak: ["ID"]));
        Assert.Equal("select * from \"LOG\" order by rdb$db_key rows 1 to 11",
            TableQuery.Build("LOG", null, null, false, 0, 10, useDbKeyFallback: true));
        Assert.Equal("select * from \"V_CUSTOMERS\" rows 1 to 11",
            TableQuery.Build("V_CUSTOMERS", null, null, false, 0, 10, useDbKeyFallback: false));
    }

    [Fact]
    public void Build_BlankFilterIsIgnored()
    {
        Assert.DoesNotContain("where", TableQuery.Build("T", "   ", null, false, 0, 10));
    }

    [Fact]
    public void Build_RejectsInvalidPaging()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TableQuery.Build("T", null, null, false, -1, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => TableQuery.Build("T", null, null, false, 0, 0));
    }
}
