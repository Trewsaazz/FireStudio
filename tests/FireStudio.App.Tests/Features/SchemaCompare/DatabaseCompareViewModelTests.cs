using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.SchemaCompare;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SchemaCompare;

public sealed class DatabaseCompareViewModelTests
{
    private static (ConnectionManager Connections, ActiveConnection Source, ActiveConnection Target, FakeSession SourceSession, FakeSession TargetSession) CreatePair()
    {
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var srcSession = new FakeSession("C:/data/source.fdb");
        var tgtSession = new FakeSession("C:/data/target.fdb");
        var src = connections.Add(srcSession, null);
        var tgt = connections.Add(tgtSession, null);
        return (connections, src, tgt, srcSession, tgtSession);
    }

    [Fact]
    public void SwapAndCompareCanExecute_RespondToConnections()
    {
        var (connections, src, tgt, _, _) = CreatePair();
        using var vm = new DatabaseCompareViewModel(connections, new FakeDialogService(), 1, src, tgt);

        Assert.Equal(src, vm.SourceConnection!.Connection);
        Assert.Equal(tgt, vm.TargetConnection!.Connection);
        Assert.True(vm.CompareCommand.CanExecute(null));

        vm.SwapCommand.Execute(null);
        Assert.Equal(tgt, vm.SourceConnection!.Connection);
        Assert.Equal(src, vm.TargetConnection!.Connection);

        vm.TargetConnection = vm.SourceConnection;
        Assert.False(vm.CompareCommand.CanExecute(null));
    }

    [Fact]
    public async Task Compare_PopulatesDiffs_UpdatesScriptOnToggleAndOptions_WithoutReloading()
    {
        var (connections, src, tgt, srcSession, tgtSession) = CreatePair();
        var srcAttachment = new FakeSession("C:/data/source.fdb");
        var tgtAttachment = new FakeSession("C:/data/target.fdb");
        srcSession.Another = srcAttachment;
        tgtSession.Another = tgtAttachment;
        srcAttachment.Objects[DatabaseObjectType.Generator] = [new() { Type = DatabaseObjectType.Generator, Name = "G_NEW" }];
        srcAttachment.Definitions["G_NEW"] = new GeneratorDefinition { Name = "G_NEW", InitialValue = 1, Increment = 1 };
        tgtAttachment.Objects[DatabaseObjectType.Generator] = [new() { Type = DatabaseObjectType.Generator, Name = "G_OLD" }];
        tgtAttachment.Definitions["G_OLD"] = new GeneratorDefinition { Name = "G_OLD", InitialValue = 1, Increment = 1 };

        using var vm = new DatabaseCompareViewModel(connections, new FakeDialogService(), 1, src, tgt);
        await vm.CompareCommand.ExecuteAsync(null);

        Assert.Equal(1, srcSession.OpenAnotherCalls);
        Assert.Equal(1, tgtSession.OpenAnotherCalls);
        Assert.Equal(0, srcSession.ListCalls);
        Assert.Equal(0, tgtSession.ListCalls);
        Assert.Equal(0, srcSession.DescribeCalls);
        Assert.Equal(0, tgtSession.DescribeCalls);

        var listCalls = srcAttachment.ListCalls + tgtAttachment.ListCalls;
        Assert.Equal(2, vm.FilteredItems.Count);
        Assert.Contains("G_NEW", vm.SyncScript);
        Assert.Contains("G_OLD", vm.SyncScript);

        // Unchecking a row removes it from the sync script without re-querying.
        var gNew = vm.FilteredItems.Single(r => r.Name == "G_NEW");
        gNew.IsIncluded = false;
        Assert.DoesNotContain("G_NEW", vm.SyncScript);
        Assert.Equal(listCalls, srcAttachment.ListCalls + tgtAttachment.ListCalls);

        // Toggling IncludeDrops off hides drops from the script without re-querying.
        vm.IncludeDrops = false;
        Assert.DoesNotContain("G_OLD", vm.SyncScript);
        Assert.Equal(listCalls, srcAttachment.ListCalls + tgtAttachment.ListCalls);

        vm.SelectAllCommand.Execute(null);
        Assert.Contains("G_NEW", vm.SyncScript);

        vm.FilterText = "NEW";
        Assert.Single(vm.FilteredItems);
    }

    [Fact]
    public async Task Compare_UsesDedicatedAttachments_SoMainSessionStaysUnblocked()
    {
        var (connections, src, tgt, srcSession, tgtSession) = CreatePair();
        var srcAttachment = new FakeSession("C:/data/source.fdb") { ListGate = new TaskCompletionSource() };
        var tgtAttachment = new FakeSession("C:/data/target.fdb");
        srcSession.Another = srcAttachment;
        tgtSession.Another = tgtAttachment;

        using var vm = new DatabaseCompareViewModel(connections, new FakeDialogService(), 1, src, tgt);
        var compareTask = vm.CompareCommand.ExecuteAsync(null);

        var mainObjects = await srcSession.ListObjectsAsync(DatabaseObjectType.Table, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(mainObjects);
        Assert.Equal(1, srcSession.ListCalls);

        srcAttachment.ListGate.SetResult();
        await compareTask;

        Assert.Equal(1, srcSession.OpenAnotherCalls);
        Assert.Equal(1, tgtSession.OpenAnotherCalls);
        Assert.Equal(1, srcSession.ListCalls);
        Assert.Equal(0, tgtSession.ListCalls);
        Assert.Equal(0, srcSession.DescribeCalls);
        Assert.Equal(0, tgtSession.DescribeCalls);
    }

    [Fact]
    public async Task Compare_HandlesCoreExceptionInline()
    {
        var (connections, src, tgt, srcSession, _) = CreatePair();
        srcSession.Another = new FakeSession("C:/data/source.fdb")
        {
            ListFailure = new CoreException("Permission denied.", CoreErrorKind.Database),
        };

        using var vm = new DatabaseCompareViewModel(connections, new FakeDialogService(), 1, src, tgt);
        await vm.CompareCommand.ExecuteAsync(null);

        Assert.Equal("Permission denied.", vm.ErrorMessage);
        Assert.False(vm.IsComparing);
    }

    [Fact]
    public async Task CopySaveAndOpenInSqlEditor_WorkAsExpected()
    {
        var (connections, src, tgt, srcSession, _) = CreatePair();
        var srcAttachment = new FakeSession("C:/data/source.fdb");
        srcAttachment.Objects[DatabaseObjectType.Exception] = [new() { Type = DatabaseObjectType.Exception, Name = "EX_TEST" }];
        srcAttachment.Definitions["EX_TEST"] = new ExceptionDefinition { Name = "EX_TEST", Message = "Boom" };
        srcSession.Another = srcAttachment;

        var tempFile = Path.Combine(Path.GetTempPath(), $"firestudio-compare-{Guid.NewGuid():N}.sql");
        var dialogs = new FakeDialogService { FileToSave = tempFile };

        using var vm = new DatabaseCompareViewModel(connections, dialogs, 1, src, tgt);
        await vm.CompareCommand.ExecuteAsync(null);

        string? copied = null;
        vm.CopyScript(text => copied = text);
        Assert.Equal(vm.SyncScript, copied);

        try
        {
            await vm.SaveScriptCommand.ExecuteAsync(null);
            Assert.True(File.Exists(tempFile));
            Assert.Equal(vm.SyncScript, await File.ReadAllTextAsync(tempFile, TestContext.Current.CancellationToken));
        }
        finally
        {
            File.Delete(tempFile);
        }

        CompareSqlRequest? requested = null;
        vm.SqlRequested += (_, req) => requested = req;
        vm.OpenInSqlEditorCommand.Execute(null);

        Assert.NotNull(requested);
        Assert.Equal(vm.SyncScript, requested.Sql);
        Assert.Equal(tgt.Session.Settings.Database, requested.Target.Database);
    }

    [Fact]
    public void ConnectionRemoved_UpdatesConnectionsList()
    {
        var (connections, src, tgt, _, _) = CreatePair();
        using var vm = new DatabaseCompareViewModel(connections, new FakeDialogService(), 1, src, tgt);

        connections.Disconnect(tgt);
        Assert.Single(vm.Connections);
        Assert.Null(vm.TargetConnection);
        Assert.False(vm.CompareCommand.CanExecute(null));
    }

    [Fact]
    public void Explorer_CompareSchemasCommand_RefreshesCanExecuteAndRaisesEvent()
    {
        using var temp = new TempSavedConnections();
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var coordinator = TestData.Coordinator(new FakeDialogService(), connections, temp.Saved);
        var explorer = new ExplorerViewModel(connections, temp.Saved, coordinator);

        Assert.False(explorer.CompareSchemasCommand.CanExecute(null));

        var session = new FakeSession("C:/data/source.fdb");
        var active = connections.Add(session, null);
        Assert.True(explorer.CompareSchemasCommand.CanExecute(null));

        DatabaseNodeViewModel? requested = null;
        explorer.CompareSchemasRequested += (_, node) => requested = node;
        explorer.CompareSchemasCommand.Execute(null);
        Assert.NotNull(requested);
        Assert.Same(active, requested.Active);

        connections.Disconnect(active);
        Assert.False(explorer.CompareSchemasCommand.CanExecute(null));
    }
}
