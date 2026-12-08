using FireStudio.App.Features.Scripts;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Scripts;

public sealed class SessionScriptConnectionTests
{
    [Fact]
    public async Task RunAsync_RunsOnTheSessionDirectly()
    {
        var session = new FakeSession();
        using var connection = new SessionScriptConnection(session, "employee.fdb", isProduction: false, ownsSession: false);

        using var cursor = await connection.RunAsync("select 1 from rdb$database", maxRows: 50, TestContext.Current.CancellationToken);

        Assert.Equal(["select 1 from rdb$database"], session.ExecutedSql);
        Assert.False(connection.InTransaction);
        Assert.Null(connection.TransactionIsolation);
    }

    [Fact]
    public async Task RunInTransactionAsync_PassesDdlFlag_AndTracksSchemaChangeOnCommit()
    {
        var session = new FakeSession();
        using var connection = new SessionScriptConnection(session, "employee.fdb", isProduction: false, ownsSession: false);
        var schemaChanged = 0;
        connection.SchemaChanged += (_, _) => schemaChanged++;

        await connection.BeginAsync(TransactionIsolation.Snapshot, TestContext.Current.CancellationToken);
        Assert.True(connection.InTransaction);
        Assert.Equal(TransactionIsolation.Snapshot, connection.TransactionIsolation);

        using (var ddlAuto = await connection.RunInTransactionAsync("create table a (id int)", 100, ddlInOwnTransaction: true, TestContext.Current.CancellationToken))
            Assert.Equal(ResultStatementType.Ddl, ddlAuto.First.StatementType);
        using (var ddlTx = await connection.RunInTransactionAsync("create table b (id int)", 100, ddlInOwnTransaction: false, TestContext.Current.CancellationToken))
            Assert.Equal(ResultStatementType.Ddl, ddlTx.First.StatementType);

        Assert.Equal([true, false], session.LastTransaction!.DdlInOwnTransaction);
        Assert.Equal(0, schemaChanged);

        await connection.CommitAsync(retain: false, TestContext.Current.CancellationToken);

        Assert.Equal(1, schemaChanged);
        Assert.False(connection.InTransaction);
        Assert.Null(connection.TransactionIsolation);
    }

    [Fact]
    public async Task CommitAsync_WithAutoDdlOnly_DoesNotRaiseSchemaChanged()
    {
        var session = new FakeSession();
        using var connection = new SessionScriptConnection(session, "employee.fdb", isProduction: false, ownsSession: false);
        var schemaChanged = 0;
        connection.SchemaChanged += (_, _) => schemaChanged++;

        await connection.BeginAsync(TransactionIsolation.ReadCommitted, TestContext.Current.CancellationToken);
        using (await connection.RunInTransactionAsync("create table a (id int)", 100, ddlInOwnTransaction: true, TestContext.Current.CancellationToken)) { }
        await connection.CommitAsync(retain: false, TestContext.Current.CancellationToken);

        Assert.Equal(0, schemaChanged);
    }

    [Fact]
    public async Task CommitAndRollback_WithRetain_BeginAgainWithTheSameIsolation()
    {
        var session = new FakeSession();
        using var connection = new SessionScriptConnection(session, "employee.fdb", isProduction: false, ownsSession: false);

        await connection.BeginAsync(TransactionIsolation.SnapshotTableStability, TestContext.Current.CancellationToken);
        await connection.CommitAsync(retain: true, TestContext.Current.CancellationToken);

        Assert.True(connection.InTransaction);
        Assert.Equal(TransactionIsolation.SnapshotTableStability, connection.TransactionIsolation);
        Assert.Equal(2, session.Transactions.Count);
        Assert.True(session.Transactions[0].Committed);

        await connection.RollbackAsync(retain: true, TestContext.Current.CancellationToken);

        Assert.True(connection.InTransaction);
        Assert.Equal(TransactionIsolation.SnapshotTableStability, connection.TransactionIsolation);
        Assert.Equal(3, session.Transactions.Count);
        Assert.True(session.Transactions[1].RolledBack);
    }

    [Fact]
    public async Task FailedCommit_KeepsTheTransactionOpen()
    {
        var session = new FakeSession();
        using var connection = new SessionScriptConnection(session, "employee.fdb", isProduction: false, ownsSession: false);
        await connection.BeginAsync(TransactionIsolation.Snapshot, TestContext.Current.CancellationToken);
        session.LastTransaction!.CommitFailure = new CoreException("lock conflict", CoreErrorKind.Database);

        await Assert.ThrowsAsync<CoreException>(() => connection.CommitAsync(retain: false, TestContext.Current.CancellationToken));

        Assert.True(connection.InTransaction);
        Assert.Equal(TransactionIsolation.Snapshot, connection.TransactionIsolation);
    }

    [Fact]
    public async Task Dispose_RollsBackOpenTransaction_AndDisposesSessionOnlyWhenOwned()
    {
        var unowned = new FakeSession();
        var conn1 = new SessionScriptConnection(unowned, "a.fdb", isProduction: false, ownsSession: false);
        await conn1.BeginAsync(TransactionIsolation.Snapshot, TestContext.Current.CancellationToken);
        conn1.Dispose();

        Assert.Equal(1, unowned.LastTransaction!.DisposeCount);
        Assert.Equal(0, unowned.DisposeCount);
        Assert.False(conn1.InTransaction);
        Assert.Null(conn1.TransactionIsolation);

        var owned = new FakeSession();
        var conn2 = new SessionScriptConnection(owned, "b.fdb", isProduction: false, ownsSession: true);
        await conn2.BeginAsync(TransactionIsolation.Snapshot, TestContext.Current.CancellationToken);
        conn2.Dispose();

        Assert.Equal(1, owned.LastTransaction!.DisposeCount);
        Assert.Equal(1, owned.DisposeCount);
    }
}
