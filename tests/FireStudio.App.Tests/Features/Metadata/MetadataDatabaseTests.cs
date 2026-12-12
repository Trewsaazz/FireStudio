using System.IO;
using System.Net;
using System.Net.Sockets;
using FireStudio.App.Connections;
using FireStudio.App.Features.Metadata;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Metadata;

[Collection(nameof(CoreRuntimeTests))]
public sealed class MetadataDatabaseTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"firestudio-ddl-{Guid.NewGuid():N}");
    private readonly FirebirdConnector _connector = new();
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public MetadataDatabaseTests()
    {
        Directory.CreateDirectory(_directory);
        CoreRuntime.Initialize((_, _, _) => { });
    }

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExtractMetadata_RecreatesTheSchemaAndPreservesTheSource(bool legacy)
    {
        var sourceSettings = new ConnectionSettings { Database = Path.Combine(_directory, "source data.fdb"), User = "SYSDBA" };
        if (legacy)
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), sourceSettings.Database);
        using var source = legacy
            ? await _connector.ConnectAsync(sourceSettings, Token)
            : await _connector.CreateDatabaseAsync(sourceSettings, 8192, "UTF8", Token);
        Assert.Equal(legacy ? 12 : 13, source.Details.OdsMajor);

        var statements = new[]
        {
            "create table DDL_PARENT (id integer primary key)",
            "create table DDL_DATA (id integer primary key, parent integer references DDL_PARENT(id), amount integer check (amount >= 0))",
            "create index DDL_INDEX on DDL_DATA (amount)",
            "create view DDL_VIEW as select id from DDL_DATA",
            "create sequence DDL_SEQUENCE",
            "create procedure DDL_PROCEDURE returns (n integer) as begin n = 7; suspend; end",
            "create package DDL_PACKAGE as begin function answer returns integer; end",
            "create package body DDL_PACKAGE as begin function answer returns integer as begin return 42; end end",
            "create role DDL_ROLE",
            "grant select on DDL_DATA to role DDL_ROLE",
            "comment on table DDL_DATA is 'café · 水'",
            "create table DDL_TRIGGER_LOG (id integer)",
            "create trigger DDL_CONNECT active on connect position 0 as begin insert into DDL_TRIGGER_LOG values (1); end",
            "insert into DDL_DATA values (1, null, 10)",
        };
        foreach (var statement in statements)
            await source.ExecuteAsync(statement, cancellationToken: Token);

        using var pending = await source.BeginTransactionAsync(Token);
        await pending.ExecuteAsync("update DDL_DATA set amount = 20 where id = 1", cancellationToken: Token);
        var sql = await source.ExtractMetadataAsync(Token);
        Assert.Contains("source data.fdb", sql);
        Assert.Contains("café · 水", sql);
        Assert.Equal(20L, Assert.Single((await pending.ExecuteAsync("select amount from DDL_DATA", cancellationToken: Token)).Rows)[0]);
        await pending.RollbackAsync(Token);
        Assert.Equal(10L, Assert.Single((await source.ExecuteAsync("select amount from DDL_DATA", cancellationToken: Token)).Rows)[0]);
        Assert.Empty((await source.ExecuteAsync("select * from DDL_TRIGGER_LOG", cancellationToken: Token)).Rows);

        var targetSettings = new ConnectionSettings { Database = Path.Combine(_directory, "target.fdb"), User = "SYSDBA" };
        using var target = await _connector.CreateDatabaseAsync(targetSettings, 8192, "UTF8", Token);
        await ReplayAsync(target, sql);

        Assert.Empty((await target.ExecuteAsync("select * from DDL_VIEW", cancellationToken: Token)).Rows);
        Assert.Equal(7L, Assert.Single((await target.ExecuteAsync("select * from DDL_PROCEDURE", cancellationToken: Token)).Rows)[0]);
        Assert.Equal(42L, Assert.Single((await target.ExecuteAsync("select DDL_PACKAGE.answer() from rdb$database", cancellationToken: Token)).Rows)[0]);
        foreach (var kind in new[] { DatabaseObjectType.Table, DatabaseObjectType.View, DatabaseObjectType.Index,
            DatabaseObjectType.Generator, DatabaseObjectType.Procedure, DatabaseObjectType.Package, DatabaseObjectType.Trigger, DatabaseObjectType.Role })
        {
            var original = await source.ListObjectsAsync(kind, cancellationToken: Token);
            var recreated = await target.ListObjectsAsync(kind, cancellationToken: Token);
            // Firebird allocates new names for the indexes behind unnamed constraints.
            static string Identity(DatabaseObjectInfo item) => item.Type == DatabaseObjectType.Index && item.Name.StartsWith("RDB$", StringComparison.Ordinal)
                ? $"{item.Parent}: {string.Join(", ", item.Flags)}" : item.Name;
            Assert.Equal(original.Select(Identity).Order(), recreated.Select(Identity).Order());
        }
        var targetTable = await target.DescribeTableAsync("DDL_DATA", Token);
        Assert.Contains("café · 水", targetTable.Description);
        Assert.Equal("ID", Assert.Single(targetTable.PrimaryKey));
        Assert.Single(targetTable.Checks);
        Assert.Equal("DDL_PARENT", Assert.Single(targetTable.ForeignKeys).ReferencedTable);
        Assert.NotEmpty((await target.ExecuteAsync("select * from rdb$user_privileges where rdb$user = 'DDL_ROLE' and rdb$relation_name = 'DDL_DATA'",
            cancellationToken: Token)).Rows);

        var objectTargetSettings = new ConnectionSettings { Database = Path.Combine(_directory, "objects.fdb"), User = "SYSDBA" };
        using var objectTarget = await _connector.CreateDatabaseAsync(objectTargetSettings, 8192, "UTF8", Token);
        await objectTarget.ExecuteAsync("create role DDL_ROLE", cancellationToken: Token);
        foreach (var (type, name) in new[]
        {
            (DatabaseObjectType.Table, "DDL_PARENT"),
            (DatabaseObjectType.Table, "DDL_DATA"),
            (DatabaseObjectType.Package, "DDL_PACKAGE"),
        })
            await ReplayAsync(objectTarget, MetadataScript.ForObject(sql, type, name, Token));
        Assert.Equal(42L, Assert.Single((await objectTarget.ExecuteAsync("select DDL_PACKAGE.answer() from rdb$database",
            cancellationToken: Token)).Rows)[0]);
        var objectTable = await objectTarget.DescribeTableAsync("DDL_DATA", Token);
        Assert.Single(objectTable.Checks);
        Assert.Single(objectTable.ForeignKeys);
        Assert.Equal("café · 水", objectTable.Description);
        Assert.Contains(await objectTarget.ListObjectsAsync(DatabaseObjectType.Index, cancellationToken: Token), item => item.Name == "DDL_INDEX");
    }

    [Fact]
    public async Task BundledExtractor_AcceptsUnicodePaths()
    {
        var settings = new ConnectionSettings { Database = Path.Combine(_directory, "源 data.fdb"), User = "SYSDBA" };
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), settings.Database);
        var sql = await FirebirdMetadata.ExtractAsync(settings, AppContext.BaseDirectory, Token);
        Assert.Contains("源 data.fdb", sql);
        Assert.Contains("CREATE TABLE CUSTOMERS", sql);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SearchMetadata_UsesTheSamePermissionsAndPreservesOpenWork(bool legacy)
    {
        var settings = new ConnectionSettings { Database = Path.Combine(_directory, "search.fdb"), User = "SYSDBA" };
        if (legacy)
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), settings.Database);
        using var session = legacy ? await _connector.ConnectAsync(settings, Token)
            : await _connector.CreateDatabaseAsync(settings, 8192, "UTF8", Token);
        await session.ExecuteAsync("create table SEARCH_ITEM (n integer)", cancellationToken: Token);
        await session.ExecuteAsync("insert into SEARCH_ITEM values (1)", cancellationToken: Token);
        await session.ExecuteAsync("comment on table SEARCH_ITEM is 'Customer note'", cancellationToken: Token);

        using var pending = await session.BeginTransactionAsync(Token);
        await pending.ExecuteAsync("update SEARCH_ITEM set n = 2", cancellationToken: Token);
        await pending.ExecuteAsync("create table SEARCH_UNCOMMITTED (n integer)", cancellationToken: Token);
        using var checker = new CheckerConnection(session);
        try
        {
            var search = await checker.SearchMetadataAsync("customer NOTE", 5, Token);
            var hit = Assert.Single(search.Matches);
            Assert.Equal("SEARCH_ITEM", hit.Name);
            Assert.Equal(MetadataField.Description, hit.Field);
            Assert.Equal("Customer note", hit.Excerpt);
            Assert.Empty((await checker.SearchMetadataAsync("SEARCH_UNCOMMITTED", 5, Token)).Matches);
            Assert.Equal(2L, Assert.Single((await pending.ExecuteAsync("select n from SEARCH_ITEM", cancellationToken: Token)).Rows)[0]);
        }
        finally
        {
            checker.Dispose();
            await checker.WhenClosed;
        }
        await pending.RollbackAsync(Token);
        Assert.Equal(1L, Assert.Single((await session.ExecuteAsync("select n from SEARCH_ITEM", cancellationToken: Token)).Rows)[0]);
    }

    [Fact]
    public async Task ExtractMetadata_ReportsAMissingRuntimeAndHonorsCancellation()
    {
        var settings = new ConnectionSettings { Database = Path.Combine(_directory, "unused.fdb") };
        var error = await Assert.ThrowsAsync<IOException>(() => FirebirdMetadata.ExtractAsync(settings, _directory, Token));
        Assert.Equal(Strings.Metadata_ExtractorMissing, error.Message);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            FirebirdMetadata.ExtractAsync(settings, _directory, new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task ExtractMetadata_CancelsAnExtractorWaitingForTheServer()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var settings = new ConnectionSettings
        {
            Database = "metadata_test",
            Host = "127.0.0.1",
            Port = ((IPEndPoint)listener.LocalEndpoint).Port,
            User = "SYSDBA",
        };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        cancellation.CancelAfter(TimeSpan.FromSeconds(15));
        var extraction = FirebirdMetadata.ExtractAsync(settings, AppContext.BaseDirectory, cancellation.Token);
        using var client = await listener.AcceptTcpClientAsync(cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => extraction.WaitAsync(Token));
    }

    private static async Task ReplayAsync(IDatabaseSession target, string sql)
    {
        foreach (var statement in SqlScript.Split(sql))
        {
            if (!statement.Text.StartsWith("SET ", StringComparison.OrdinalIgnoreCase) &&
                !statement.Text.StartsWith("COMMIT ", StringComparison.OrdinalIgnoreCase))
                await target.ExecuteAsync(statement.Text, cancellationToken: Token);
        }
    }
}
