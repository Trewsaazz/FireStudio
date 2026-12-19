using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.Monitoring;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Xunit;

namespace FireStudio.App.Tests.Features.Monitoring;

public sealed class SessionControlTests
{
    private static QueryResultData MakeResult(string[] columns, object?[][] rows) => new()
    {
        Columns = columns.Select(name => new ResultColumn { Name = name, TypeName = "BIGINT" }).ToArray(),
        Rows = rows,
    };

    [Fact]
    public async Task ActiveTransactions_IdentifiesOat_AndTerminatesConfirmedAttachment()
    {
        var observer = new FakeSession
        {
            TransactionQuery = (_, _) => MakeResult(
                ["ID", "ATT", "USER", "STATE", "TS", "AGE", "ISO", "RO", "OIT", "OAT", "OST", "NEXT"],
                [
                    [12L, 99L, "SYSDBA", 1L, new DateTime(2026, 12, 19, 10, 0, 0), 42L, 1L, 0L, 10L, 12L, 11L, 15L],
                    [14L, 100L, "APP", 0L, new DateTime(2026, 12, 19, 10, 1, 0), 5L, 2L, 1L, 10L, 12L, 11L, 15L],
                ]),
        };

        var dialogs = new FakeDialogService { ConfirmAnswer = true };
        using var vm = new ActiveTransactionsViewModel(
            new ActiveConnection(new FakeSession { Another = observer }, null),
            "db.fdb",
            dialogs);

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.Transactions.Count);
        Assert.True(vm.Transactions[0].IsOldestActive);
        Assert.False(vm.Transactions[1].IsOldestActive);
        Assert.Contains("12", vm.HorizonSummary, StringComparison.Ordinal);

        vm.SelectedTransaction = vm.Transactions[0];
        Assert.True(vm.TerminateAttachmentCommand.CanExecute(null));
        await vm.TerminateAttachmentCommand.ExecuteAsync(null);

        Assert.Single(dialogs.ConfirmMessages);
        var idx = observer.ExecutedSql.FindIndex(s => s.Contains("delete from mon$attachments", StringComparison.OrdinalIgnoreCase));
        Assert.True(idx >= 0);
        Assert.Equal(["99"], observer.ExecutedParameters[idx]);
    }

    [Fact]
    public async Task SqlMonitor_CancelStatement_RequiresActiveOrStalledAndConfirmation()
    {
        var observer = new FakeSession
        {
            TransactionQuery = (_, _) => MakeResult(
                ["ID", "ATT", "TX", "USER", "STATE", "TS", "AGE", "SQL", "OAT"],
                [
                    [501L, 77L, 200L, "SYSDBA", 1L, new DateTime(2026, 12, 19, 10, 0, 0), 3L, "select 1 from rdb$database", 200L],
                    [502L, 78L, null, "SYSDBA", 0L, null, null, "select 2 from rdb$database", 200L],
                ]),
        };

        var declined = new FakeDialogService { ConfirmAnswer = false };
        using var vmDeclined = new SqlMonitorViewModel(
            new ActiveConnection(new FakeSession { Another = observer }, null),
            "db.fdb",
            declined) { ShowIdle = true };

        await vmDeclined.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(2, vmDeclined.Statements.Count);
        Assert.True(vmDeclined.Statements[0].IsOldestActive);

        vmDeclined.SelectedStatement = vmDeclined.Statements[1]; // Idle
        Assert.False(vmDeclined.CancelStatementCommand.CanExecute(null));
        Assert.True(vmDeclined.TerminateAttachmentCommand.CanExecute(null));

        vmDeclined.SelectedStatement = vmDeclined.Statements[0]; // Active
        Assert.True(vmDeclined.CancelStatementCommand.CanExecute(null));
        await vmDeclined.CancelStatementCommand.ExecuteAsync(null);
        Assert.Single(declined.ConfirmMessages);
        Assert.DoesNotContain(observer.ExecutedSql, s => s.Contains("delete from mon$statements", StringComparison.OrdinalIgnoreCase));

        var accepted = new FakeDialogService { ConfirmAnswer = true };
        using var vmAccepted = new SqlMonitorViewModel(
            new ActiveConnection(new FakeSession { Another = observer }, null),
            "db.fdb",
            accepted);
        await vmAccepted.RefreshCommand.ExecuteAsync(null);
        vmAccepted.SelectedStatement = vmAccepted.Statements[0];
        await vmAccepted.CancelStatementCommand.ExecuteAsync(null);

        var idx = observer.ExecutedSql.FindIndex(s => s.Contains("delete from mon$statements", StringComparison.OrdinalIgnoreCase));
        Assert.True(idx >= 0);
        Assert.Equal(["501"], observer.ExecutedParameters[idx]);
    }
}

[Collection(nameof(CoreRuntimeTests))]
public sealed class SessionControlDatabaseTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("firestudio-session-ctl-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public SessionControlDatabaseTests() => CoreRuntime.Initialize((_, _, _) => { });

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        _root.Delete(recursive: true);
    }

    [Fact]
    public async Task TerminateAttachment_RemovesOtherConnectionFromActiveTransactions()
    {
        var path = Path.Combine(_root.FullName, "sessionctl.fdb");
        var settings = new ConnectionSettings { Database = path, User = "SYSDBA" };
        var connector = new FirebirdConnector();
        using var session = await connector.CreateDatabaseAsync(settings, 8192, "UTF8", Token);
        using var worker = await session.OpenAnotherAsync(Token);
        using var tx = await worker.BeginTransactionAsync(TransactionIsolation.Snapshot, Token);
        await tx.ExecuteAsync("select current_transaction from rdb$database", cancellationToken: Token);

        using var vm = new ActiveTransactionsViewModel(new ActiveConnection(session, null), "sessionctl.fdb");
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        var observed = Assert.Single(vm.Transactions);

        vm.SelectedTransaction = observed;
        await vm.TerminateAttachmentCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        Assert.Empty(vm.Transactions);
    }
}
