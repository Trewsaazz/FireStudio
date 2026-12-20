using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.TableDataCompare;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.TableDataCompare;

[Collection(nameof(CoreRuntimeTests))]
public sealed class TableComparisonDatabaseTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"firestudio-row-compare-{Guid.NewGuid():N}");
    private readonly FirebirdConnector _connector = new();
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public TableComparisonDatabaseTests()
    {
        Directory.CreateDirectory(_directory);
        CoreRuntime.Initialize((_, _, _) => { });
    }

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        Directory.Delete(_directory, recursive: true);
    }

    private async Task<IDatabaseSession> OpenAsync(string name, bool legacy = false)
    {
        var path = Path.Combine(_directory, name);
        var settings = new ConnectionSettings { Database = path, User = "SYSDBA" };
        if (!legacy)
            return await _connector.CreateDatabaseAsync(settings, 8192, "UTF8", Token);

        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), path);
        return await _connector.ConnectAsync(settings, Token);
    }

    private static async Task ExecuteAsync(IDatabaseSession session, params string[] statements)
    {
        foreach (var statement in statements)
            await session.ExecuteAsync(statement, cancellationToken: Token);
    }

    private static async Task<ComparisonShape> ShapeAsync(IDatabaseSession left, IDatabaseSession right, string a, string b) =>
        TableComparison.MatchColumns(await TableComparison.DescribeAsync(left, a, Token), await TableComparison.DescribeAsync(right, b, Token));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AcrossDatabases_UsesTheCompositeKeyAndReportsCoverage(bool legacy)
    {
        using var left = await OpenAsync("left.fdb", legacy);
        using var right = await OpenAsync("right.fdb", legacy);
        await ExecuteAsync(left,
            """create table "Left table" ("key" integer not null, PART integer not null, MSG varchar(20), PHOTO varchar(4) character set octets, SIDE_COL integer, MISMATCH integer, FILE_DATA blob, POINTS integer[1:2], CALC computed by (PART + 1), primary key ("key", PART))""",
            """insert into "Left table" ("key", PART, MSG, PHOTO) values (1, 1, null, x'0011')""",
            """insert into "Left table" ("key", PART, MSG, PHOTO) values (1, 2, 'Case', x'0022')""",
            """insert into "Left table" ("key", PART, MSG, PHOTO) values (1, 3, 'same', x'0033')""",
            """insert into "Left table" ("key", PART) values (2, 1)""");
        await ExecuteAsync(right,
            """create table "Right table" (MSG varchar(30), PART integer not null, "key" integer not null, FILE_DATA blob, PHOTO varchar(4) character set octets, MISMATCH varchar(5), POINTS integer[1:2], CALC computed by (PART + 1), primary key (PART, "key"))""",
            """insert into "Right table" ("key", PART, MSG, PHOTO) values (1, 1, '', x'0011')""",
            """insert into "Right table" ("key", PART, MSG, PHOTO) values (1, 2, 'case', x'0023')""",
            """insert into "Right table" ("key", PART, MSG, PHOTO) values (1, 3, 'same', x'0033')""",
            """insert into "Right table" ("key", PART) values (3, 1)""");

        var shape = await ShapeAsync(left, right, "Left table", "Right table");
        Assert.Equal(["key", "PART"], shape.DefaultKey);
        Assert.Equal(["key", "PART", "MSG", "PHOTO"], shape.Columns.Select(column => column.Name));
        Assert.Equal(5, shape.Omissions.Count);
        Assert.Contains(shape.Omissions, omission => omission.StartsWith("MISMATCH (incompatible", StringComparison.Ordinal));
        var result = await TableComparison.CompareAsync(left, right, "Left table", "Right table", shape, shape.DefaultKey, Token);

        Assert.Equal((1, 1, 2, 1), (result.LeftOnly, result.RightOnly, result.Changed, result.Equal));
        var nullChanged = Assert.Single(result.Differences, difference => difference.Kind == RowDifferenceKind.Changed && Equals(difference.Left![1], 1L));
        Assert.Null(nullChanged.Left![2]);
        Assert.Equal(string.Empty, nullChanged.Right![2]);
        var otherChanged = Assert.Single(result.Differences, difference => difference.Kind == RowDifferenceKind.Changed && Equals(difference.Left![1], 2L));
        Assert.Equal(new byte[] { 0, 0x22 }, Assert.IsType<byte[]>(otherChanged.Left![3]));
        Assert.Equal(new byte[] { 0, 0x23 }, Assert.IsType<byte[]>(otherChanged.Right![3]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnOneConnection_UsesCommittedDataAndTreatsEmptyTablesAsEqual(bool legacy)
    {
        using var session = await OpenAsync("snapshot.fdb", legacy);
        await ExecuteAsync(session, "create table T_LEFT (ID integer not null primary key, V integer)",
            "create table T_RIGHT (ID integer not null primary key, V integer)");
        var shape = await ShapeAsync(session, session, "T_LEFT", "T_RIGHT");
        var empty = await TableComparison.CompareAsync(session, session, "T_LEFT", "T_RIGHT", shape, shape.DefaultKey, Token);
        Assert.Empty(empty.Differences);
        Assert.Equal(0, empty.Equal);

        await ExecuteAsync(session, "insert into T_LEFT values (1, 7)", "insert into T_RIGHT values (1, 7)");
        using var pending = await session.BeginTransactionAsync(Token);
        await pending.ExecuteAsync("update T_LEFT set V = 8 where ID = 1", cancellationToken: Token);
        var committed = await TableComparison.CompareAsync(session, session, "T_LEFT", "T_RIGHT", shape, shape.DefaultKey, Token);
        Assert.Equal(1, committed.Equal);
        await pending.CommitAsync(Token);
        var updated = await TableComparison.CompareAsync(session, session, "T_LEFT", "T_RIGHT", shape, shape.DefaultKey, Token);
        Assert.Equal(1, updated.Changed);

        using var snapshot = await session.BeginReadOnlySnapshotAsync(Token);
        await Assert.ThrowsAsync<CoreException>(() => snapshot.ExecuteAsync("update T_LEFT set V = 0", cancellationToken: Token));
    }

    [Fact]
    public async Task HighPrecisionNumbers_DetectDifferencesBeyondDecimalPrecision()
    {
        using var session = await OpenAsync("precision.fdb");
        await ExecuteAsync(session,
            "create table T_LEFT (ID integer not null primary key, AMOUNT numeric(38,30), SCI decfloat(34))",
            "create table T_RIGHT (ID integer not null primary key, AMOUNT numeric(38,30), SCI decfloat(34))",
            "insert into T_LEFT values (1, cast('1.000000000000000000000000000001' as numeric(38,30)), cast('1.23400E+3' as decfloat(34)))",
            "insert into T_RIGHT values (1, cast('1.000000000000000000000000000002' as numeric(38,30)), cast('1234.0' as decfloat(34)))");
        var shape = await ShapeAsync(session, session, "T_LEFT", "T_RIGHT");
        var result = await TableComparison.CompareAsync(session, session, "T_LEFT", "T_RIGHT", shape, shape.DefaultKey, Token);
        var changed = Assert.Single(result.Differences);
        Assert.Equal("1.000000000000000000000000000001", changed.Left![1]);
        Assert.Equal("1.000000000000000000000000000002", changed.Right![1]);
        Assert.True(TableComparison.ValuesEqual(changed.Left[2], changed.Right[2], shape.Columns[2]));
    }

    [Fact]
    public async Task DetectsAColumnAddedAfterTheTablesWereSelected()
    {
        using var session = await OpenAsync("changed-schema.fdb");
        await ExecuteAsync(session, "create table T_LEFT (ID integer not null primary key)",
            "create table T_RIGHT (ID integer not null primary key)");
        var shape = await ShapeAsync(session, session, "T_LEFT", "T_RIGHT");
        await ExecuteAsync(session, "alter table T_RIGHT add EXTRA integer");

        var error = await Assert.ThrowsAsync<TableComparisonException>(() =>
            TableComparison.CompareAsync(session, session, "T_LEFT", "T_RIGHT", shape, shape.DefaultKey, Token));
        Assert.Contains("The columns in T_RIGHT changed", error.Message);
    }

    [Fact]
    public async Task FetchesPastTheFirstBatchOnBothSides()
    {
        using var session = await OpenAsync("batch.fdb");
        await ExecuteAsync(session, "create table T_LEFT (ID integer not null primary key, V integer)",
            "create table T_RIGHT (ID integer not null primary key, V integer)",
            "execute block as declare I integer = 1; begin while (I <= 260) do begin insert into T_LEFT values (:I, :I); I = I + 1; end end",
            "insert into T_RIGHT select ID, V from T_LEFT",
            "update T_RIGHT set V = 0 where ID = 259");
        var shape = await ShapeAsync(session, session, "T_LEFT", "T_RIGHT");
        var result = await TableComparison.CompareAsync(session, session, "T_LEFT", "T_RIGHT", shape, shape.DefaultKey, Token);

        Assert.Equal(259, result.Equal);
        Assert.Equal(259L, Assert.Single(result.Differences).Left![0]);
    }

    [Fact]
    public async Task RejectsAmbiguousKeysAndInputAboveTheLimits()
    {
        using var session = await OpenAsync("limits.fdb");
        await ExecuteAsync(session, "create table T_LEFT (ID integer)", "create table T_RIGHT (ID integer)",
            "insert into T_LEFT values (1)", "insert into T_LEFT values (1)", "insert into T_RIGHT values (null)");
        var shape = await ShapeAsync(session, session, "T_LEFT", "T_RIGHT");
        Assert.Empty(shape.DefaultKey);
        Task<TableComparisonResult> Compare(int maxRows = 100, long maxBytes = 1_000_000) =>
            TableComparison.CompareAsync(session, session, "T_LEFT", "T_RIGHT", shape, ["ID"], Token, maxRows, maxBytes);

        Assert.Contains("Left table contains a duplicate", (await Assert.ThrowsAsync<TableComparisonException>(() => Compare())).Message);
        Assert.Contains("comparison limit", (await Assert.ThrowsAsync<TableComparisonException>(() => Compare(maxRows: 1))).Message);
        Assert.Contains("memory budget", (await Assert.ThrowsAsync<TableComparisonException>(() => Compare(maxBytes: 16))).Message);
        await ExecuteAsync(session, "delete from T_LEFT");
        Assert.Contains("Right table contains a NULL", (await Assert.ThrowsAsync<TableComparisonException>(() => Compare())).Message);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TableComparison.CompareAsync(session, session, "T_LEFT", "T_RIGHT", shape, ["ID"], new CancellationToken(true)));
    }

    [Fact]
    public async Task StreamingComparison_HandlesLargeDataWithinSmallMemoryBudget()
    {
        using var session = await OpenAsync("streaming.fdb");
        await ExecuteAsync(session,
            "create table T_LEFT (ID integer not null primary key, PAYLOAD varchar(250))",
            "create table T_RIGHT (ID integer not null primary key, PAYLOAD varchar(250))",
            """
            execute block as
                declare I integer = 1;
                declare PAD varchar(200);
            begin
                PAD = lpad('x', 200, 'x');
                while (I <= 1500) do
                begin
                    insert into T_LEFT values (:I, :PAD);
                    if (I <> 1200) then
                        insert into T_RIGHT values (:I, case when :I = 750 then 'changed' else :PAD end);
                    I = I + 1;
                end
            end
            """);

        var shape = await ShapeAsync(session, session, "T_LEFT", "T_RIGHT");
        // Scanned data is > 1 MB, while a 16 KB retained-memory budget is plenty for 2 differences.
        var result = await TableComparison.CompareAsync(session, session, "T_LEFT", "T_RIGHT", shape, shape.DefaultKey, Token, maxBytes: 16_384);

        Assert.Equal((1, 0, 1, 1498), (result.LeftOnly, result.RightOnly, result.Changed, result.Equal));
        Assert.Contains(result.Differences, d => d.Kind == RowDifferenceKind.Changed && Equals(d.Left![0], 750L));
        Assert.Contains(result.Differences, d => d.Kind == RowDifferenceKind.LeftOnly && Equals(d.Left![0], 1200L));
    }
}
