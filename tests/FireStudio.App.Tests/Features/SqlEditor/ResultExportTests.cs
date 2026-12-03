using FireStudio.App.Features.SqlEditor;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class ResultExportTests
{
    private static ResultColumn Column(string name, ResultColumnKind kind, string relation = "EMPLOYEE", string? field = null) =>
        new() { Name = name, Field = field ?? name, Relation = relation, TypeName = kind.ToString().ToUpperInvariant(), Kind = kind };

    [Fact]
    public void ToTsv_WritesAHeaderAndOneLinePerRow()
    {
        ResultColumn[] columns = [Column("ID", ResultColumnKind.Integer), Column("NAME", ResultColumnKind.Text)];
        object?[][] rows = [[1L, "Ann"], [2L, null]];

        Assert.Equal("ID\tNAME\r\n1\tAnn\r\n2\t\r\n", ResultExport.ToTsv(columns, rows));
    }

    [Fact]
    public void ToTsv_QuotesValuesWithTabsLineBreaksOrQuotes()
    {
        ResultColumn[] columns = [Column("NOTE", ResultColumnKind.Text)];
        object?[][] rows = [["a\tb"], ["two\nlines"], ["say \"hi\""]];

        Assert.Equal("NOTE\r\n\"a\tb\"\r\n\"two\nlines\"\r\n\"say \"\"hi\"\"\"\r\n", ResultExport.ToTsv(columns, rows));
    }

    [Fact]
    public void ToCsv_QuotesOnlyWhatNeedsIt()
    {
        ResultColumn[] columns = [Column("ID", ResultColumnKind.Integer), Column("NAME", ResultColumnKind.Text)];
        object?[][] rows = [[1L, "Smith, Ann"], [2L, "plain"], [3L, "say \"hi\""]];

        Assert.Equal("ID,NAME\r\n1,\"Smith, Ann\"\r\n2,plain\r\n3,\"say \"\"hi\"\"\"\r\n", ResultExport.ToCsv(columns, rows));
    }

    [Fact]
    public void Exports_WriteValuesInFull_InvariantAndUntruncated()
    {
        ResultColumn[] columns =
        [
            Column("PRICE", ResultColumnKind.Decimal), Column("RATIO", ResultColumnKind.Float),
            Column("BORN", ResultColumnKind.Date), Column("SEEN", ResultColumnKind.Timestamp), Column("DATA", ResultColumnKind.Binary),
        ];
        var bytes = Enumerable.Range(0, 40).Select(i => (byte)i).ToArray();
        object?[][] rows = [[1234.5m, 0.25, new DateOnly(2026, 12, 3), new DateTime(2026, 12, 3, 9, 5, 0), bytes]];

        var line = ResultExport.ToCsv(columns, rows).Split("\r\n")[1];

        Assert.Equal("1234.5,0.25,2026-12-03,2026-12-03 09:05:00,0x" + Convert.ToHexString(bytes), line);
    }

    [Fact]
    public void ToInserts_WritesOneStatementPerRowIntoTheSharedTable()
    {
        ResultColumn[] columns = [Column("ID", ResultColumnKind.Integer), Column("NAME", ResultColumnKind.Text)];
        object?[][] rows = [[1L, "O'Brien"], [2L, null]];

        Assert.Equal(
            "insert into \"EMPLOYEE\" (\"ID\", \"NAME\") values (1, 'O''Brien');\r\n"
            + "insert into \"EMPLOYEE\" (\"ID\", \"NAME\") values (2, null);\r\n",
            ResultExport.ToInserts(columns, rows));
    }

    [Fact]
    public void ToInserts_UsesTypedLiterals()
    {
        ResultColumn[] columns =
        [
            Column("OK", ResultColumnKind.Boolean), Column("PRICE", ResultColumnKind.Decimal), Column("BIG", ResultColumnKind.Decimal),
            Column("RATIO", ResultColumnKind.Float), Column("BORN", ResultColumnKind.Date), Column("AT", ResultColumnKind.Time),
            Column("SEEN", ResultColumnKind.Timestamp), Column("DATA", ResultColumnKind.Binary),
        ];
        object?[][] rows =
        [[
            true, 12.50m, "123456789012345678901234567890.5", 1.5, new DateOnly(2026, 12, 3), new TimeOnly(9, 5, 7),
            new DateTime(2026, 12, 3, 9, 5, 7).AddTicks(1230000), new byte[] { 0x0A, 0x1B },
        ]];

        Assert.Equal(
            "insert into \"EMPLOYEE\" (\"OK\", \"PRICE\", \"BIG\", \"RATIO\", \"BORN\", \"AT\", \"SEEN\", \"DATA\") values ("
            + "true, 12.50, 123456789012345678901234567890.5, 1.5, date '2026-12-03', time '09:05:07', "
            + "timestamp '2026-12-03 09:05:07.1230', x'0A1B');\r\n",
            ResultExport.ToInserts(columns, rows));
    }

    [Fact]
    public void ToInserts_QuotesDigitsInATextColumn()
    {
        ResultColumn[] columns = [Column("CODE", ResultColumnKind.Text)];
        object?[][] rows = [["0123"]];

        Assert.Equal("insert into \"EMPLOYEE\" (\"CODE\") values ('0123');\r\n", ResultExport.ToInserts(columns, rows));
    }

    [Fact]
    public void ToInserts_ColumnsFromSeveralTables_LeaveATableNameToFillIn()
    {
        ResultColumn[] columns = [Column("ID", ResultColumnKind.Integer), Column("DEPT", ResultColumnKind.Text, relation: "DEPARTMENT")];
        object?[][] rows = [[1L, "Sales"]];

        Assert.StartsWith("insert into \"TABLE_NAME\" (", ResultExport.ToInserts(columns, rows), StringComparison.Ordinal);
    }

    [Fact]
    public void ToInserts_UsesTheFieldNameNotTheAlias()
    {
        ResultColumn[] columns = [Column("EMP_NAME", ResultColumnKind.Text, field: "NAME")];
        object?[][] rows = [["Ann"]];

        Assert.Equal("insert into \"EMPLOYEE\" (\"NAME\") values ('Ann');\r\n", ResultExport.ToInserts(columns, rows));
    }

    [Fact]
    public void ToInserts_AnExpressionColumn_UsesItsNameAndTheFillInTable()
    {
        ResultColumn[] columns = [Column("COUNT", ResultColumnKind.Integer, relation: "", field: "")];
        object?[][] rows = [[3L]];

        Assert.Equal("insert into \"TABLE_NAME\" (\"COUNT\") values (3);\r\n", ResultExport.ToInserts(columns, rows));
    }
}
