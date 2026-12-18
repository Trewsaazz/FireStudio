using FireStudio.App.Features.CommandPalette;

namespace FireStudio.App.Tests.Features.CommandPalette;

public sealed class FuzzyMatcherTests
{
    [Fact]
    public void EmptyQuery_MatchesEverythingWithZeroScore()
    {
        Assert.Equal(0, FuzzyMatcher.Score(string.Empty, "CUSTOMERS"));
        Assert.Equal(0, FuzzyMatcher.Score("   ", "CUSTOMERS"));
        Assert.Equal(0, FuzzyMatcher.Score(null, "CUSTOMERS"));
    }

    [Fact]
    public void Ranking_OrdersExactAbovePrefixAboveBoundaryAboveSubstringAboveSubsequence()
    {
        var exact = FuzzyMatcher.Score("customers", "CUSTOMERS");
        var prefix = FuzzyMatcher.Score("cust", "CUSTOMERS");
        var boundary = FuzzyMatcher.Score("cust", "ALL_CUSTOMERS");
        var substring = FuzzyMatcher.Score("stomer", "CUSTOMERS");
        var subsequence = FuzzyMatcher.Score("ctm", "CUSTOMERS");

        Assert.NotNull(exact);
        Assert.NotNull(prefix);
        Assert.NotNull(boundary);
        Assert.NotNull(substring);
        Assert.NotNull(subsequence);

        Assert.True(exact > prefix);
        Assert.True(prefix > boundary);
        Assert.True(boundary > substring);
        Assert.True(substring > subsequence);
    }

    [Fact]
    public void MultiTokenQuery_MatchesAcrossPrimaryAndSecondary_AndOutranksSecondaryOnly()
    {
        var primaryMatch = FuzzyMatcher.Score("cust", "CUSTOMERS", "Table · employee.fdb");
        var secondaryOnly = FuzzyMatcher.Score("emp", "CUSTOMERS", "Table · employee.fdb");
        var mixed = FuzzyMatcher.Score("cust emp", "CUSTOMERS", "Table · employee.fdb");

        Assert.NotNull(primaryMatch);
        Assert.NotNull(secondaryOnly);
        Assert.NotNull(mixed);
        Assert.True(primaryMatch > secondaryOnly);
        Assert.Null(FuzzyMatcher.Score("cust missing", "CUSTOMERS", "Table · employee.fdb"));
    }

    [Fact]
    public void CamelCaseBoundary_IsRecognized()
    {
        var camel = FuzzyMatcher.Score("Sql", "NewSqlEditor");
        var nonBoundary = FuzzyMatcher.Score("qlE", "NewSqlEditor");

        Assert.NotNull(camel);
        Assert.NotNull(nonBoundary);
        Assert.True(camel > nonBoundary);
    }
}
