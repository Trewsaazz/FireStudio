using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.Dependencies;

// Reads dependencies from a real database through the bridge and embedded engine, so the panel
// shows what Firebird records.
[Collection(nameof(CoreRuntimeTests))]
public sealed class DependenciesDatabaseTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"firestudio-dependencies-test-{Guid.NewGuid():N}.fdb");
    private readonly ConnectionManager _connections = new(NullLogger<ConnectionManager>.Instance);
    private readonly IDatabaseSession _session;
    private readonly ActiveConnection _connection;

    public DependenciesDatabaseTests()
    {
        CoreRuntime.Initialize((_, _, _) => { });
        var settings = new ConnectionSettings { Database = _path, User = "SYSDBA" };
        DatabaseConnection.Create(settings).Dispose();
        _session = new FirebirdConnector().ConnectAsync(settings).GetAwaiter().GetResult();
        _connection = _connections.Add(_session);
    }

    public void Dispose()
    {
        _session.Dispose();
        CoreRuntime.Shutdown();
        File.Delete(_path);
    }

    // Each statement commits on its own, so later ones see the objects earlier ones made.
    private async Task Run(params string[] statements)
    {
        foreach (var sql in statements)
            await _session.ExecuteAsync(sql, cancellationToken: TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Panel_ShowsBothDirectionsAndFollowsAnEntry()
    {
        await Run(
            "create domain d_money as numeric(10,2)",
            "create table country (code char(2) not null primary key, name varchar(30))",
            "create table orders (id integer not null primary key, country char(2) references country (code), amount d_money)",
            "create view v_orders as select id, amount from orders",
            "create trigger orders_bi for orders before insert as begin new.amount = coalesce(new.amount, 0); end");
        var panel = new DependenciesViewModel(_connections);

        await panel.ShowAsync(new DependencySubject(_connection, "test.fdb", DatabaseObjectType.Table, "ORDERS", string.Empty));

        Assert.Null(panel.ErrorMessage);
        var uses = panel.Uses.ToDictionary(r => r.Name);
        Assert.Equal(DependencyKind.ForeignKey, uses["COUNTRY"].Info.Kind);
        Assert.Equal(new[] { "CODE" }, uses["COUNTRY"].Info.Parts);
        Assert.Equal(DependencyKind.Column, uses["D_MONEY"].Info.Kind);
        Assert.Equal("column AMOUNT", uses["D_MONEY"].Detail);
        var usedBy = panel.UsedBy.ToDictionary(r => r.Name);
        Assert.Equal("uses AMOUNT, ID", usedBy["V_ORDERS"].Detail);
        Assert.Equal(DependencyKind.Trigger, usedBy["ORDERS_BI"].Info.Kind);
        Assert.Equal("ORDERS", usedBy["ORDERS_BI"].Parent);

        await panel.OpenCommand.ExecuteAsync(usedBy["V_ORDERS"]);

        Assert.Equal(DatabaseObjectType.View, panel.Subject?.Type);
        var table = Assert.Single(panel.Uses);
        Assert.Equal(("ORDERS", DatabaseObjectType.Table), (table.Name, table.Type));
        Assert.True(panel.UsedByNothing);
    }
}
