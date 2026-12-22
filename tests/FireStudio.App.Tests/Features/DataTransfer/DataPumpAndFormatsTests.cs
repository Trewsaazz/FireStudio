using System.IO;
using System.IO.Compression;
using System.Text;
using FireStudio.App.Connections;
using FireStudio.App.Features.DataTransfer;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Xunit;

namespace FireStudio.App.Tests.Features.DataTransfer;

public sealed class DataFormatsTests
{
    [Fact]
    public void WriteJson_AndReadJson_RoundTrip()
    {
        var cols = new[]
        {
            new ResultColumn { Name = "ID", TypeName = "INTEGER" },
            new ResultColumn { Name = "NAME", TypeName = "VARCHAR" },
            new ResultColumn { Name = "NOTES", TypeName = "VARCHAR" },
        };
        var rows = new object?[][]
        {
            [1, "Alice", null],
            [2, "Bob", "O'Reilly"],
        };

        using var ms = new MemoryStream();
        DataFormats.WriteJson(ms, cols, rows);
        var json = Encoding.UTF8.GetString(ms.ToArray());

        var parsed = DataFormats.ReadJson(json);
        Assert.Equal(["ID", "NAME", "NOTES"], parsed.Columns);
        Assert.Equal(2, parsed.Rows.Count);
        Assert.Equal("1", parsed.Rows[0][0]);
        Assert.Equal("Alice", parsed.Rows[0][1]);
        Assert.Null(parsed.Rows[0][2]);
        Assert.Equal("O'Reilly", parsed.Rows[1][2]);
    }

    [Fact]
    public void WriteSqlScript_GeneratesInsertAndUpdateOrInsert()
    {
        var cols = new[]
        {
            new ResultColumn { Name = "ID", TypeName = "INTEGER" },
            new ResultColumn { Name = "TITLE", TypeName = "VARCHAR" },
        };
        var rows = new object?[][] { [10, "It's OK"] };

        using var sw1 = new StringWriter();
        DataFormats.WriteSqlScript(sw1, "ITEMS", cols, rows, updateOrInsert: false);
        Assert.Contains("insert into \"ITEMS\" (\"ID\", \"TITLE\") values (10, 'It''s OK');", sw1.ToString(), StringComparison.OrdinalIgnoreCase);

        using var sw2 = new StringWriter();
        DataFormats.WriteSqlScript(sw2, "ITEMS", cols, rows, updateOrInsert: true, matchingColumns: ["ID"]);
        Assert.Contains("update or insert into \"ITEMS\" (\"ID\", \"TITLE\") values (10, 'It''s OK') matching (\"ID\");", sw2.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WriteXlsx_ProducesValidWorkbookArchive()
    {
        var cols = new[]
        {
            new ResultColumn { Name = "ID", TypeName = "INTEGER" },
            new ResultColumn { Name = "NAME", TypeName = "VARCHAR" },
        };
        var rows = new object?[][] { [1, "Alpha & <Beta>"] };

        using var ms = new MemoryStream();
        DataFormats.WriteXlsx(ms, "Items", cols, rows);
        ms.Position = 0;

        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        var sheetEntry = zip.GetEntry("xl/worksheets/sheet1.xml");
        Assert.NotNull(sheetEntry);
        using var reader = new StreamReader(sheetEntry!.Open(), Encoding.UTF8);
        var xml = reader.ReadToEnd();
        Assert.Contains("Alpha &amp; &lt;Beta&gt;", xml, StringComparison.Ordinal);
        Assert.Contains("<v>1</v>", xml, StringComparison.Ordinal);
    }
}

[Collection(nameof(CoreRuntimeTests))]
public sealed class DataPumpDatabaseTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("firestudio-datapump-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public DataPumpDatabaseTests() => CoreRuntime.Initialize((_, _, _) => { });

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        _root.Delete(recursive: true);
    }

    [Fact]
    public async Task DataPump_CopiesAndUpsertsRowsAcrossTwoEmbeddedFirebird5Databases()
    {
        var sourcePath = Path.Combine(_root.FullName, "src.fdb");
        var targetPath = Path.Combine(_root.FullName, "dst.fdb");
        var connector = new FirebirdConnector();

        using var source = await connector.CreateDatabaseAsync(new ConnectionSettings { Database = sourcePath, User = "SYSDBA" }, 8192, "UTF8", Token);
        using var target = await connector.CreateDatabaseAsync(new ConnectionSettings { Database = targetPath, User = "SYSDBA" }, 8192, "UTF8", Token);

        await source.ExecuteAsync("create table items (id int not null primary key, name varchar(50))", cancellationToken: Token);
        await target.ExecuteAsync("create table items (id int not null primary key, name varchar(50))", cancellationToken: Token);

        for (var i = 1; i <= 15; i++)
            await source.ExecuteAsync($"insert into items (id, name) values ({i}, 'Row {i}')", cancellationToken: Token);

        var insertResult = await DataPump.RunAsync(
            source,
            target,
            new DataPumpOptions("select id, name from items order by id", "ITEMS", DataPumpMode.Insert, [], false, BatchSize: 6),
            progress: null,
            Token);

        Assert.Equal(15, insertResult.RowsCopied);
        Assert.Equal(3, insertResult.BatchesProcessed);

        var countRes = await target.ExecuteAsync("select count(*) from items", cancellationToken: Token);
        Assert.Equal(15, Convert.ToInt32(countRes.Rows[0][0]));

        // Update row 1 in source and pump with UpdateOrInsert
        await source.ExecuteAsync("update items set name = 'Updated 1' where id = 1", cancellationToken: Token);
        await DataPump.RunAsync(
            source,
            target,
            new DataPumpOptions("select id, name from items where id = 1", "ITEMS", DataPumpMode.UpdateOrInsert, ["ID"], false),
            progress: null,
            Token);

        var updated = await target.ExecuteAsync("select name from items where id = 1", cancellationToken: Token);
        Assert.Equal("Updated 1", (string)updated.Rows[0][0]!);
    }

    [Fact]
    public async Task DataPump_WhenSecondBatchFails_RollsBackClearAndAllBatches()
    {
        var sourcePath = Path.Combine(_root.FullName, "src-fail.fdb");
        var targetPath = Path.Combine(_root.FullName, "dst-fail.fdb");
        var connector = new FirebirdConnector();

        using var source = await connector.CreateDatabaseAsync(new ConnectionSettings { Database = sourcePath, User = "SYSDBA" }, 8192, "UTF8", Token);
        using var target = await connector.CreateDatabaseAsync(new ConnectionSettings { Database = targetPath, User = "SYSDBA" }, 8192, "UTF8", Token);

        await source.ExecuteAsync("create table items (id int not null primary key, name varchar(50))", cancellationToken: Token);
        await target.ExecuteAsync("create table items (id int not null primary key, name varchar(50) not null)", cancellationToken: Token);
        await target.ExecuteAsync("insert into items (id, name) values (100, 'Old 1')", cancellationToken: Token);
        await target.ExecuteAsync("insert into items (id, name) values (101, 'Old 2')", cancellationToken: Token);

        for (var i = 1; i <= 6; i++)
        {
            var value = i == 5 ? "null" : $"'Row {i}'";
            await source.ExecuteAsync($"insert into items (id, name) values ({i}, {value})", cancellationToken: Token);
        }

        await Assert.ThrowsAsync<CoreException>(() => DataPump.RunAsync(
            source,
            target,
            new DataPumpOptions("select id, name from items order by id", "ITEMS", DataPumpMode.Insert, [], ClearTargetFirst: true, BatchSize: 3),
            progress: null,
            Token));

        var remaining = await target.ExecuteAsync("select id, name from items order by id", cancellationToken: Token);
        Assert.Equal(2, remaining.Rows.Count);
        Assert.Equal("Old 1", remaining.Rows[0][1]);
        Assert.Equal("Old 2", remaining.Rows[1][1]);
    }

    [Fact]
    public async Task DataPump_WhenCancelledMidRun_RollsBackClearAndAllBatches()
    {
        var sourcePath = Path.Combine(_root.FullName, "src-cancel.fdb");
        var targetPath = Path.Combine(_root.FullName, "dst-cancel.fdb");
        var connector = new FirebirdConnector();

        using var source = await connector.CreateDatabaseAsync(new ConnectionSettings { Database = sourcePath, User = "SYSDBA" }, 8192, "UTF8", Token);
        using var target = await connector.CreateDatabaseAsync(new ConnectionSettings { Database = targetPath, User = "SYSDBA" }, 8192, "UTF8", Token);

        await source.ExecuteAsync("create table items (id int not null primary key, name varchar(50))", cancellationToken: Token);
        await target.ExecuteAsync("create table items (id int not null primary key, name varchar(50))", cancellationToken: Token);
        await target.ExecuteAsync("insert into items (id, name) values (100, 'Old 1')", cancellationToken: Token);
        await target.ExecuteAsync("insert into items (id, name) values (101, 'Old 2')", cancellationToken: Token);

        for (var i = 1; i <= 15; i++)
            await source.ExecuteAsync($"insert into items (id, name) values ({i}, 'Row {i}')", cancellationToken: Token);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var progress = new SyncProgress(_ => cts.Cancel());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DataPump.RunAsync(
            source,
            target,
            new DataPumpOptions("select id, name from items order by id", "ITEMS", DataPumpMode.Insert, [], ClearTargetFirst: true, BatchSize: 3),
            progress,
            cts.Token));

        var remaining = await target.ExecuteAsync("select id, name from items order by id", cancellationToken: Token);
        Assert.Equal(2, remaining.Rows.Count);
        Assert.Equal("Old 1", remaining.Rows[0][1]);
        Assert.Equal("Old 2", remaining.Rows[1][1]);
    }

    private sealed class SyncProgress(Action<DataPumpProgress> report) : IProgress<DataPumpProgress>
    {
        public void Report(DataPumpProgress value) => report(value);
    }
}

public sealed class DataPumpViewModelTests
{
    private static QueryResultData SingleRowSource() => new()
    {
        Columns = [new ResultColumn { Name = "ID", TypeName = "INTEGER" }],
        Rows = [[1]],
        Truncated = false,
    };

    [Fact]
    public async Task DataPump_UsesSeparateAttachments_WithoutUsingMainSessions()
    {
        var sourceAttachment = new FakeSession("src.fdb") { Query = (_, _) => SingleRowSource() };
        var targetAttachment = new FakeSession("dst.fdb");
        var sourceMain = new FakeSession("src.fdb") { Another = sourceAttachment };
        var targetMain = new FakeSession("dst.fdb") { Another = targetAttachment };

        var result = await DataPump.RunAsync(
            sourceMain,
            targetMain,
            new DataPumpOptions("select id from items", "ITEMS", DataPumpMode.Insert, [], ClearTargetFirst: false),
            progress: null,
            TestContext.Current.CancellationToken);

        Assert.Equal(1, result.RowsCopied);
        Assert.Equal(1, result.BatchesProcessed);
        Assert.Equal(1, sourceMain.OpenAnotherCalls);
        Assert.Equal(1, targetMain.OpenAnotherCalls);
        Assert.Empty(sourceMain.ExecutedSql);
        Assert.Empty(targetMain.ExecutedSql);
        Assert.Single(sourceAttachment.ExecutedSql);
        var tx = Assert.Single(targetAttachment.Transactions);
        Assert.True(tx.Committed);
        Assert.Single(tx.ExecutedSql);
    }

    [Fact]
    public async Task RunCommand_ProductionTarget_CancelledConfirmation_ExecutesNothing()
    {
        var source = new FakeSession("src.fdb");
        var target = new FakeSession("prod.fdb");
        var dialogs = new FakeDialogService();
        var vm = new DataPumpViewModel(
            [new ActiveConnection(source, null), new ActiveConnection(target, null, isProduction: true)],
            dialogs)
        {
            SourceSql = "select id from items",
            TargetTable = "ITEMS",
        };

        await vm.RunCommand.ExecuteAsync(null);

        var prompt = Assert.Single(dialogs.ConfirmedTyped);
        Assert.Equal("ITEMS", prompt.Expected);
        Assert.Equal(0, source.OpenAnotherCalls);
        Assert.Equal(0, target.OpenAnotherCalls);
    }

    [Fact]
    public async Task RunCommand_ClearTargetFirst_CancelledConfirmation_ExecutesNothing()
    {
        var source = new FakeSession("src.fdb");
        var target = new FakeSession("dev.fdb");
        var dialogs = new FakeDialogService();
        var vm = new DataPumpViewModel(
            [new ActiveConnection(source, null), new ActiveConnection(target, null, isProduction: false)],
            dialogs)
        {
            SourceSql = "select id from items",
            TargetTable = "ITEMS",
            ClearTargetFirst = true,
        };

        await vm.RunCommand.ExecuteAsync(null);

        var prompt = Assert.Single(dialogs.ConfirmedTyped);
        Assert.Equal("ITEMS", prompt.Expected);
        Assert.Equal(0, source.OpenAnotherCalls);
        Assert.Equal(0, target.OpenAnotherCalls);
    }

    [Fact]
    public async Task RunCommand_ProductionAndClearTarget_TypedTableName_RunsPump()
    {
        var sourceAttachment = new FakeSession("src.fdb") { Query = (_, _) => SingleRowSource() };
        var targetAttachment = new FakeSession("prod.fdb");
        var source = new FakeSession("src.fdb") { Another = sourceAttachment };
        var target = new FakeSession("prod.fdb") { Another = targetAttachment };
        var dialogs = new FakeDialogService();
        dialogs.ConfirmTypedInputs.Enqueue("ITEMS");
        var vm = new DataPumpViewModel(
            [new ActiveConnection(source, null), new ActiveConnection(target, null, isProduction: true)],
            dialogs)
        {
            SourceSql = "select id from items",
            TargetTable = "ITEMS",
            ClearTargetFirst = true,
        };

        await vm.RunCommand.ExecuteAsync(null);

        var prompt = Assert.Single(dialogs.ConfirmedTyped);
        Assert.Equal("ITEMS", prompt.Expected);
        Assert.Equal(string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.DataPump_Completed, 1, 1), vm.StatusText);
        Assert.Equal(1, source.OpenAnotherCalls);
        Assert.Equal(1, target.OpenAnotherCalls);
    }

    [Fact]
    public async Task RunCommand_NonProductionWithoutClear_DoesNotPrompt()
    {
        var sourceAttachment = new FakeSession("src.fdb") { Query = (_, _) => SingleRowSource() };
        var targetAttachment = new FakeSession("dev.fdb");
        var source = new FakeSession("src.fdb") { Another = sourceAttachment };
        var target = new FakeSession("dev.fdb") { Another = targetAttachment };
        var dialogs = new FakeDialogService();
        var vm = new DataPumpViewModel(
            [new ActiveConnection(source, null), new ActiveConnection(target, null, isProduction: false)],
            dialogs)
        {
            SourceSql = "select id from items",
            TargetTable = "ITEMS",
            ClearTargetFirst = false,
        };

        await vm.RunCommand.ExecuteAsync(null);

        Assert.Empty(dialogs.ConfirmedTyped);
        Assert.Equal(1, source.OpenAnotherCalls);
        Assert.Equal(1, target.OpenAnotherCalls);
    }
}
