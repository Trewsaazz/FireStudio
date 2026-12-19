using System.IO;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.Output;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Features.Welcome;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using ICSharpCode.AvalonEdit.Document;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class QuickWinsTests : IDisposable
{
    private readonly TempSavedConnections _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void ExplorerDragData_ProvidesIdentifierForAllObjects_AndTableDragOnlyForTablesViews()
    {
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var conn = connections.Add(new FakeSession("C:/data/shop.fdb"));
        var dbNode = new DatabaseNodeViewModel(null, conn);

        var tableNode = new ObjectNode(dbNode, new DatabaseObjectInfo { Type = DatabaseObjectType.Table, Name = "My Table" });
        var tableData = ExplorerView.DragData(tableNode);
        Assert.NotNull(tableData);
        Assert.Equal("\"My Table\"", DatabaseObjectDrag.ExtractIdentifier(tableData));
        Assert.NotNull(DatabaseObjectDrag.From(tableData));

        var procNode = new ObjectNode(dbNode, new DatabaseObjectInfo { Type = DatabaseObjectType.Procedure, Name = "P_DO_WORK" });
        var procData = ExplorerView.DragData(procNode);
        Assert.NotNull(procData);
        Assert.Equal("P_DO_WORK", DatabaseObjectDrag.ExtractIdentifier(procData));
        Assert.Null(DatabaseObjectDrag.From(procData));
    }

    [Fact]
    public void SqlAutoClose_HandlesPairsSkipWrapAndBackspace()
    {
        var doc = new TextDocument("SELECT ");
        Assert.True(SqlAutoClose.TryHandleChar(doc, doc.TextLength, 0, '(', out var caret));
        Assert.Equal("SELECT ()", doc.Text);
        Assert.Equal(8, caret);

        Assert.True(SqlAutoClose.TryHandleBackspace(doc, caret, 0));
        Assert.Equal("SELECT ", doc.Text);

        Assert.True(SqlAutoClose.TryHandleChar(doc, doc.TextLength, 0, '\'', out caret));
        Assert.Equal("SELECT ''", doc.Text);
        Assert.True(SqlAutoClose.TryHandleChar(doc, caret, 0, '\'', out caret));
        Assert.Equal(doc.TextLength, caret);

        var wrapDoc = new TextDocument("SELECT abc");
        Assert.True(SqlAutoClose.TryHandleChar(wrapDoc, 7, 3, '"', out caret));
        Assert.Equal("SELECT \"abc\"", wrapDoc.Text);
        Assert.Equal(12, caret);

        var wordDoc = new TextDocument("it");
        Assert.False(SqlAutoClose.TryHandleChar(wordDoc, 2, 0, '\'', out _));
    }

    [Fact]
    public void StartupSqlFile_OpensInSqlTabWithoutConnectedDatabase()
    {
        var sqlPath = Path.Combine(Path.GetTempPath(), $"fs-startup-{Guid.NewGuid():N}.sql");
        File.WriteAllText(sqlPath, "SELECT 42 FROM RDB$DATABASE;");
        try
        {
            var dialogs = new FakeDialogService();
            var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
            var coordinator = TestData.Coordinator(dialogs, connections, _temp.Saved);
            var explorer = new ExplorerViewModel(connections, _temp.Saved, coordinator);
            var shell = new ShellViewModel(
                new CommandRegistry(),
                coordinator,
                connections,
                _temp.CreateRecent(connections),
                explorer,
                new OutputViewModel(),
                new DependenciesViewModel(connections),
                new DebuggerViewModel(new DebuggerService(), dialogs, new BreakpointStore(null), _temp.Settings),
                dialogs,
                _temp.History,
                _temp.Session,
                _temp.Builders,
                _temp.Settings,
                _temp.Saved,
                _temp.License(),
                TimeProvider.System,
                NullLogger<ShellViewModel>.Instance);

            App.OpenStartupFile(shell, sqlPath);

            var editor = Assert.Single(shell.Documents.OfType<SqlEditorViewModel>());
            Assert.Equal("SELECT 42 FROM RDB$DATABASE;", editor.Text);
            Assert.Equal(sqlPath, editor.FilePath);
        }
        finally
        {
            if (File.Exists(sqlPath))
                File.Delete(sqlPath);
        }
    }

    [Fact]
    public void SetupWizard_And_Shell_SyncAutoCloseAndFoldMenuSettings()
    {
        var wizard = new SetupWizardViewModel(_temp.Settings);
        Assert.True(wizard.EditorAutoCloseBrackets);
        Assert.False(wizard.FoldMenu);

        wizard.EditorAutoCloseBrackets = false;
        wizard.FoldMenu = true;
        Assert.False(_temp.Settings.Current.EditorAutoCloseBrackets);
        Assert.True(_temp.Settings.Current.FoldMenu);

        wizard.CurrentStep = 1;
        wizard.UseDefaultCommand.Execute(null);
        Assert.False(wizard.FoldMenu);

        wizard.CurrentStep = 2;
        wizard.UseDefaultCommand.Execute(null);
        Assert.True(wizard.EditorAutoCloseBrackets);
    }
}
