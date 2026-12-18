using System.IO;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.Output;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Shell;

public sealed class ShellPolishTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"firestudio-polish-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public async Task ConnectionColor_DroppedFiles_AndTabCloseActions_WorkAsExpected()
    {
        Directory.CreateDirectory(_tempDir);
        using var temp = new TempSavedConnections();
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var dialogs = new FakeDialogService();
        var commands = new CommandRegistry();
        var coordinator = TestData.Coordinator(dialogs, connections, temp.Saved);
        var explorer = new ExplorerViewModel(connections, temp.Saved, coordinator);
        var recent = temp.CreateRecent(connections);

        var shell = new ShellViewModel(
            commands,
            coordinator,
            connections,
            recent,
            explorer,
            new OutputViewModel(),
            new DependenciesViewModel(connections),
            new DebuggerViewModel(new DebuggerService(), dialogs, new BreakpointStore(null), temp.Settings),
            dialogs,
            temp.History,
            temp.Session,
            temp.Builders,
            temp.Settings,
            temp.Saved,
            temp.License(),
            TimeProvider.System,
            NullLogger<ShellViewModel>.Instance);

        var saved = new SavedConnection { Name = "ProdDB", IsLocal = true, Database = "C:/data/prod.fdb" };
        temp.Saved.Add(saved);
        var active = connections.Add(new FakeSession("C:/data/prod.fdb"), saved.Id, isProduction: true, colorTag: null);

        // Connection colour updates saved connection, active connection, explorer node, and shell property.
        coordinator.SetColorTag(saved, "Red");
        Assert.Equal("Red", active.ColorTag);
        Assert.Equal("Red", shell.ActiveConnectionColor);
        Assert.Equal("Red", explorer.Databases.Single().ColorTag);

        // Dropped .sql file opens in a SQL editor tab (and reuses it on second drop).
        var sqlPath = Path.Combine(_tempDir, "query.sql");
        await File.WriteAllTextAsync(sqlPath, "select 1 from RDB$DATABASE;", TestContext.Current.CancellationToken);
        shell.OpenDroppedFiles([sqlPath]);
        var droppedSql = Assert.IsType<SqlEditorViewModel>(shell.ActiveDocument);
        Assert.Equal(sqlPath, droppedSql.FilePath);
        Assert.Contains("select 1", droppedSql.Text);

        shell.OpenDroppedFiles([sqlPath]);
        Assert.Same(droppedSql, shell.ActiveDocument);
        Assert.Single(shell.Documents.OfType<SqlEditorViewModel>());

        // Close to the Right and Close Others.
        shell.Commands["sql.new"].Execute(null);
        shell.Commands["sql.new"].Execute(null);
        Assert.Equal(3, shell.Documents.Count);

        var first = shell.Documents[0];
        var second = shell.Documents[1];
        await shell.CloseDocumentsToRightCommand.ExecuteAsync(second);
        Assert.Equal([first, second], shell.Documents);

        await shell.CloseOtherDocumentsCommand.ExecuteAsync(first);
        Assert.Equal([first], shell.Documents);
    }
}
