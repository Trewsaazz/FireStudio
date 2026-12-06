using FireStudio.App.Connections;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.QueryBuilder;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;
using static FireStudio.App.Tests.Features.QueryBuilder.QueryModelTests;

namespace FireStudio.App.Tests.Features.QueryBuilder;

public sealed class QueryBuilderViewModelTests
{
    private readonly ConnectionManager _connections = new(NullLogger<ConnectionManager>.Instance);
    private readonly FakeSession _session = new("C:/data/shop.fdb")
    {
        Outline = new SchemaOutline
        {
            Relations = [Customers, Orders, Lines, Relation("RDB$DATABASE", ["RDB$RELATION_ID"]).WithSystem()],
            Routines = [],
            Packages = [],
            ForeignKeys = Keys,
        },
    };

    private QueryBuilderViewModel NewBuilder(out ActiveConnection connection)
    {
        connection = _connections.Add(_session);
        return new QueryBuilderViewModel(_connections, connection, "shop.fdb", 1);
    }

    [Fact]
    public async Task TheList_OffersTheDatabasesTables_SystemOnesLast_AndSearchNarrowsIt()
    {
        var builder = NewBuilder(out _);
        await builder.LoadTablesAsync();

        Assert.Equal(["CUSTOMERS", "ORDERS", "ORDER_LINES", "RDB$DATABASE"], builder.TableChoices.Select(c => c.Name));
        Assert.True(builder.TableChoices[^1].IsSystem);

        builder.Search = "order";
        Assert.Equal(["ORDERS", "ORDER_LINES"], builder.TableChoices.Select(c => c.Name));
    }

    [Fact]
    public async Task AddingTables_JoinsThemAlongForeignKeys_AndTheSqlFollows()
    {
        var builder = NewBuilder(out _);
        Assert.Equal("", builder.Sql);
        Assert.True(builder.IsEmpty);

        await builder.AddTableAsync("CUSTOMERS");
        await builder.AddTableAsync("ORDERS", 400, 100);

        Assert.Single(builder.Model.Joins);
        Assert.Equal((400d, 100d), (builder.Model.Tables[1].X, builder.Model.Tables[1].Y));
        Assert.Equal(QueryCanvas.Margin, builder.Model.Tables[0].X);
        Assert.Contains("JOIN ORDERS O", builder.Sql);
        Assert.False(builder.IsEmpty);

        await builder.AddTableAsync("ORDER_LINES");
        Assert.Equal(400 + QueryCanvas.CardWidth + QueryCanvas.Gap, builder.Model.Tables[2].X);
    }

    [Fact]
    public async Task AddingAnUnknownTable_DoesNothing()
    {
        var builder = NewBuilder(out _);

        Assert.Null(await builder.AddTableAsync("NOPE"));
        Assert.True(builder.IsEmpty);
    }

    [Fact]
    public async Task KeywordCase_LaysTheSqlOutAsPreferencesSay()
    {
        var builder = NewBuilder(out _);
        await builder.AddTableAsync("CUSTOMERS");

        builder.KeywordCase = KeywordCase.Lower;

        Assert.StartsWith("select", builder.Sql);
    }

    [Fact]
    public async Task JoinCommands_ChangeTheKind_AndRemoveIt()
    {
        var builder = NewBuilder(out _);
        await builder.AddTableAsync("CUSTOMERS");
        await builder.AddTableAsync("ORDERS");
        var join = builder.Model.Joins[0];

        builder.LeftJoinCommand.Execute(join);
        Assert.Equal(QueryJoinKind.Left, join.Kind);
        Assert.Contains("RIGHT JOIN ORDERS O", builder.Sql);

        builder.RemoveJoinCommand.Execute(join);
        Assert.Contains("CROSS JOIN", builder.Sql);
    }

    [Fact]
    public async Task RunAndOpen_HandTheSqlOn_RunOnlyWhileConnected()
    {
        var builder = NewBuilder(out var connection);
        var requests = new List<QuerySqlRequest>();
        builder.SqlRequested += (_, request) => requests.Add(request);
        Assert.False(builder.RunCommand.CanExecute(null));
        Assert.False(builder.OpenInSqlEditorCommand.CanExecute(null));

        await builder.AddTableAsync("CUSTOMERS");
        builder.RunCommand.Execute(null);
        builder.OpenInSqlEditorCommand.Execute(null);

        Assert.Equal([true, false], requests.Select(r => r.Run));
        Assert.All(requests, r => Assert.Equal(builder.Sql, r.Sql));
        Assert.Equal("shop.fdb", requests[0].Target.DatabaseName);

        _connections.Disconnect(connection);
        Assert.False(builder.IsConnected);
        Assert.False(builder.RunCommand.CanExecute(null));
        Assert.True(builder.OpenInSqlEditorCommand.CanExecute(null));
        Assert.Contains("shop.fdb", builder.StatusText);
    }

    [Fact]
    public async Task ADisconnectedBuilder_KeepsItsQuery_AndAttachesWhenItsDatabaseConnects()
    {
        var builder = NewBuilder(out var connection);
        await builder.AddTableAsync("CUSTOMERS");
        _connections.Disconnect(connection);

        var again = _connections.Add(new FakeSession("C:/DATA/SHOP.FDB") { Outline = _session.Outline });
        await builder.LoadTablesAsync();

        Assert.Same(again, builder.Connection);
        Assert.Single(builder.Model.Tables);
        Assert.NotEmpty(builder.TableChoices);
    }

    [Fact]
    public async Task SchemaChanges_ReloadTheList()
    {
        var builder = NewBuilder(out var connection);
        await builder.LoadTablesAsync();
        _session.Outline = new SchemaOutline { Relations = [Customers], Routines = [], Packages = [], ForeignKeys = [] };

        connection.NotifySchemaChanged();
        await builder.LoadTablesAsync();

        Assert.Equal(["CUSTOMERS"], builder.TableChoices.Select(c => c.Name));
    }

    [Fact]
    public async Task ALoadFailure_ShowsInTheStatusLine()
    {
        _session.OutlineFailure = new CoreException("no access", CoreErrorKind.Database);
        var builder = NewBuilder(out _);

        await builder.LoadTablesAsync();

        Assert.Contains("no access", builder.StatusText);
        Assert.Empty(builder.TableChoices);
    }

    [Fact]
    public async Task ChangesToTheQuery_RaiseStateChanged_AndClearEmptiesIt()
    {
        var builder = NewBuilder(out _);
        var changes = 0;
        builder.StateChanged += (_, _) => changes++;

        await builder.AddTableAsync("CUSTOMERS");
        builder.Model.Tables[0].X = 300;
        Assert.True(changes >= 2);

        builder.ClearCommand.Execute(null);
        Assert.True(builder.IsEmpty);
        Assert.False(builder.ClearCommand.CanExecute(null));
    }
}

internal static class OutlineRelationExtensions
{
    public static OutlineRelation WithSystem(this OutlineRelation relation)
    {
        relation.IsSystem = true;
        return relation;
    }
}
