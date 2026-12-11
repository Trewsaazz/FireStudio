using FireStudio.App.Features.Scripts;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Scripts;

public sealed class ScriptLogExportTests
{
    private static readonly ScriptLogEntry[] SampleEntries =
    [
        new(
            1,
            new ScriptStatement("select 1\nfrom rdb$database", 0, 24, 1, 1, null),
            new ScriptCommand.Sql(),
            ScriptEntryStatus.Succeeded,
            ScriptEntryOutcome.Rows,
            1,
            ResultStatementType.Select,
            TimeSpan.FromMilliseconds(12),
            null,
            null,
            null),
        new(
            2,
            new ScriptStatement("insert into \"t,1\" values ('a')", 26, 56, 3, 1, @"C:\dir\sub.sql"),
            new ScriptCommand.Sql(),
            ScriptEntryStatus.Failed,
            ScriptEntryOutcome.None,
            null,
            null,
            TimeSpan.FromSeconds(1.25),
            "Dynamic SQL Error\nTable unknown",
            new CoreException("Table unknown", CoreErrorKind.Database),
            null),
    ];

    [Fact]
    public void ToCsv_QuotesCommasAndNewlines()
    {
        var csv = ScriptLogExport.ToCsv(SampleEntries);

        Assert.Contains("#,Status,Line,Statement,Outcome,Time,Message\r\n", csv);
        Assert.Contains("1,OK,1,select 1 from rdb$database,1 row,12 ms,\r\n", csv);
        Assert.Contains("2,Failed,sub.sql:3,\"insert into \"\"t,1\"\" values ('a')\",,1.25 s,\"Dynamic SQL Error\nTable unknown\"\r\n", csv);
    }

    [Fact]
    public void ToTsv_UsesTabsAndHeader()
    {
        var tsv = ScriptLogExport.ToTsv(SampleEntries);

        Assert.StartsWith("#\tStatus\tLine\tStatement\tOutcome\tTime\tMessage\r\n", tsv);
        Assert.Contains("1\tOK\t1\tselect 1 from rdb$database\t1 row\t12 ms\t\r\n", tsv);
    }

    [Fact]
    public void ToText_IncludesSummaryAndIndentsMultilineErrors()
    {
        var text = ScriptLogExport.ToText(SampleEntries, "1 succeeded, 1 failed");

        Assert.StartsWith("1 succeeded, 1 failed\r\n\r\n", text);
        Assert.Contains("#1 [OK] (line 1) 1 row (12 ms) select 1 from rdb$database\r\n", text);
        Assert.Contains("#2 [Failed] (line sub.sql:3) (1.25 s) insert into \"t,1\" values ('a')\r\n", text);
        Assert.Contains("  Dynamic SQL Error\r\n  Table unknown\r\n", text);
    }
}
