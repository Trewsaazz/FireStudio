using System.IO;
using FireStudio.App.Features.SavedQueries;

namespace FireStudio.App.Tests.Features.SavedQueries;

public sealed class SharedQueryFileCodecTests
{
    [Fact]
    public void SerializeAndParse_RoundTripHeadersAndUnknownDirectives()
    {
        var query = new SavedQuery
        {
            Id = Guid.NewGuid(),
            Title = "Horizon Check",
            Description = "Line one\nLine two",
            Sql = "select mon$oldest_transaction from mon$database where mon$page_size >= :min_page",
            Folder = "Diagnostics",
            Tags = ["tx", "mon"],
            Parameters = [new SavedQueryParameter("min_page", "Min page size", "integer", "4096")],
        };
        var unknown = new[] { "-- @owner: dba-team" };

        var text = SharedQueryFileCodec.Serialize(query, unknown);
        var parsed = SharedQueryFileCodec.Parse(text, "horizon.sql", "Diagnostics", DateTimeOffset.UtcNow);

        Assert.Equal("Horizon Check", parsed.Query.Title);
        Assert.Equal($"Line one{Environment.NewLine}Line two", parsed.Query.Description);
        Assert.Equal(["tx", "mon"], parsed.Query.Tags);
        Assert.Single(parsed.Query.Parameters);
        Assert.Equal("min_page", parsed.Query.Parameters[0].Name);
        Assert.Equal("integer", parsed.Query.Parameters[0].TypeHint);
        Assert.Equal("4096", parsed.Query.Parameters[0].DefaultValue);
        Assert.Equal("Min page size", parsed.Query.Parameters[0].Description);
        Assert.Equal(unknown, parsed.UnknownDirectives);
        Assert.Contains("select mon$oldest_transaction", parsed.Query.Sql);
    }

    [Fact]
    public void PlainSqlWithoutHeaders_UsesFileNameAsTitle()
    {
        var parsed = SharedQueryFileCodec.Parse("select 1 from rdb$database;", "quick_check.sql", "Misc", DateTimeOffset.UtcNow);
        Assert.Equal("quick_check", parsed.Query.Title);
        Assert.Equal("Misc", parsed.Query.Folder);
        Assert.Equal("select 1 from rdb$database;", parsed.Query.Sql);
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("nul")]
    [InlineData("COM1")]
    [InlineData("../escape")]
    public void SanitizeAndResolveSafePath_RejectUnsafeNames(string input)
    {
        var sanitized = SharedQueryFileCodec.SanitizeFileName(input);
        Assert.EndsWith(".sql", sanitized);
        Assert.DoesNotContain("..", sanitized);

        var root = Path.Combine(Path.GetTempPath(), "safe-root");
        Assert.Throws<InvalidOperationException>(() => SharedQueryFileCodec.ResolveSafePath(root, "..", "a.sql"));
        Assert.Throws<InvalidOperationException>(() => SharedQueryFileCodec.ResolveSafePath(root, "sub", "CON.sql"));
    }
}
