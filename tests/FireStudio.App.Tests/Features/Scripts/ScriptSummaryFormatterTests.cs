using FireStudio.App.Features.Scripts;

namespace FireStudio.App.Tests.Features.Scripts;

public sealed class ScriptSummaryFormatterTests
{
    [Fact]
    public void FormatCounts_FormatsSingularAndNonZeroBreakdown()
    {
        Assert.Equal("1 statement — 1 DDL",
            ScriptSummaryFormatter.FormatCounts(new ScriptCounts(1, 1, 0, 0, 0, 1)));
        Assert.Equal("412 statements — 30 DDL, 380 DML, 2 queries",
            ScriptSummaryFormatter.FormatCounts(new ScriptCounts(412, 30, 380, 2, 0, 410)));
        Assert.Equal("3 statements",
            ScriptSummaryFormatter.FormatCounts(new ScriptCounts(3, 0, 0, 0, 0, 0)));
    }

    [Fact]
    public void FormatProgress_HandlesTotalNullTotalErrorsAndPaused()
    {
        Assert.Equal("Statement 37 of 412 · 00:12 · 2 errors",
            ScriptSummaryFormatter.FormatProgress(new ScriptProgress(35, 2, 412, TimeSpan.FromSeconds(12), null, 40), paused: false));
        Assert.Equal("Paused at statement 5 of 10 · 01:05 · 1 error",
            ScriptSummaryFormatter.FormatProgress(5, 10, TimeSpan.FromSeconds(65), errors: 1, paused: true));
        Assert.Equal("Statement 3 · 1:02:03",
            ScriptSummaryFormatter.FormatProgress(3, null, new TimeSpan(1, 2, 3), errors: 0, paused: false));
    }

    [Fact]
    public void FormatLocationAndOneLine_HandleNullsAndLongStatements()
    {
        Assert.Equal(string.Empty, ScriptSummaryFormatter.FormatLocation(null));
        Assert.Equal("14", ScriptSummaryFormatter.FormatLocation(new ScriptStatement("select 1", 0, 9, 14, 1, null)));
        Assert.Equal("part.sql:7", ScriptSummaryFormatter.FormatLocation(new ScriptStatement("select 1", 0, 9, 7, 1, @"C:\scripts\part.sql")));

        Assert.Equal("select a, b from t", ScriptSummaryFormatter.FormatOneLine("  select\r\n  a,\t b\n  from t  "));
        var truncated = ScriptSummaryFormatter.FormatOneLine(new string('x', 50), maxLength: 10);
        Assert.Equal("xxxxxxxxxx…", truncated);
    }
}
