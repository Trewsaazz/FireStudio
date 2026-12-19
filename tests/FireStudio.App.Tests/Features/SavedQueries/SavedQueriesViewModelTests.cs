using System.IO;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.CommandPalette;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.Output;
using FireStudio.App.Features.SavedQueries;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SavedQueries;

public sealed class SavedQueriesViewModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"firestudio-sq-vm-{Guid.NewGuid():N}");
    private readonly TempSavedConnections _temp = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly ConnectionManager _connections = new(NullLogger<ConnectionManager>.Instance);
    private readonly SavedQueryStore _store;
    private readonly SavedQueryLocalStateStore _localState;

    public SavedQueriesViewModelTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new SavedQueryStore(Path.Combine(_dir, "saved-queries.json"), NullLogger<SavedQueryStore>.Instance);
        _localState = new SavedQueryLocalStateStore(Path.Combine(_dir, "saved-queries-local.json"), NullLogger<SavedQueryLocalStateStore>.Instance);
    }

    public void Dispose()
    {
        _connections.Dispose();
        _temp.Dispose();
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private SavedQueriesViewModel CreateVm() =>
        new(_store, _localState, _temp.Saved, _connections, _dialogs, action => action());

    [Fact]
    public void StarterPack_IsHiddenFromAllAndVisibleOnlyUnderStarterPackNav()
    {
        using var vm = CreateVm();
        Assert.Empty(vm.Cards);

        var starterNav = vm.NavItems.Single(n => n.Kind == SavedQueryNavKind.StarterPack);
        vm.SelectedNav = starterNav;
        Assert.Equal(BuiltInStarterQueries.All.Count, vm.Cards.Count);
        Assert.All(vm.Cards, c => Assert.True(c.IsReadOnly));

        // Cloning a starter query copies it into My Queries.
        vm.Cards[0].DuplicateCommand.Execute(null);
        Assert.Single(_store.Queries);
        Assert.Equal(SavedQueryNavKind.All, vm.SelectedNav.Kind);
        Assert.Single(vm.Cards);
        Assert.False(vm.Cards[0].IsReadOnly);
    }

    [Fact]
    public void InlineEditsSearchSortAndFolders_WorkEndToEnd()
    {
        var now = DateTimeOffset.UtcNow;
        var q1 = _store.Add(new SavedQuery { Id = Guid.NewGuid(), Title = "Alpha", Description = "First", Sql = "select 1 from rdb$database", Folder = "Ops", Tags = ["daily"], CreatedUtc = now, UpdatedUtc = now });
        var q2 = _store.Add(new SavedQuery { Id = Guid.NewGuid(), Title = "Beta", Description = "Second", Sql = "select * from t where id = :id", Folder = "Ops", Tags = ["users"], CreatedUtc = now, UpdatedUtc = now });

        using var vm = CreateVm();
        Assert.Equal(2, vm.Cards.Count);

        // Inline title edit + blank rejection.
        var alpha = vm.Cards.Single(c => c.Title == "Alpha");
        alpha.Title = "   ";
        alpha.CommitTitleCommand.Execute(null);
        Assert.Equal("Alpha", alpha.Title);

        alpha.Title = "Alpha Renamed";
        alpha.CommitTitleCommand.Execute(null);
        Assert.Equal("Alpha Renamed", _store.Queries.Single(q => q.Id == q1.Id).Title);

        // Inline SQL edit records revision and reconciles parameters.
        var beta = vm.Cards.Single(c => c.Title == "Beta");
        beta.EditableSql = "select * from t where id = :id and kind = :kind";
        beta.SaveSqlCommand.Execute(null);
        Assert.Equal(2, _store.Queries.Single(q => q.Id == q2.Id).Parameters.Count);
        Assert.Single(_localState.Get($"local:{q2.Id:N}").Revisions!);

        // Search filters by tag, description, SQL, title.
        vm.SearchText = "users";
        Assert.Single(vm.Cards);
        Assert.Equal("Beta", vm.Cards[0].Title);
        vm.SearchText = string.Empty;

        // Pin + MostUsed sorting keeps pinned first and sorts by RunCount.
        _localState.RecordRun($"local:{q2.Id:N}", now);
        vm.SortMode = SavedQuerySortMode.MostUsed;
        Assert.Equal("Beta", vm.Cards[0].Title);

        vm.Cards.Single(c => c.Title == "Alpha Renamed").TogglePinCommand.Execute(null);
        Assert.Equal("Alpha Renamed", vm.Cards[0].Title);

        // Delete folder moves queries safely without deleting them.
        _dialogs.ConfirmAnswer = true;
        vm.SelectedNav = vm.NavItems.Single(n => n.Kind == SavedQueryNavKind.Folder && n.Folder == "Ops");
        vm.DeleteFolderCommand.Execute(null);
        Assert.Equal(2, _store.Queries.Count);
        Assert.All(_store.Queries, q => Assert.Equal(string.Empty, q.Folder));
    }

    [Fact]
    public void ShellIntegration_RunPromptsOnMultipleConnectionsAndOpenAlwaysCreatesNewTab()
    {
        var commands = new CommandRegistry();
        var coordinator = TestData.Coordinator(_dialogs, _connections, _temp.Saved);
        var explorer = new ExplorerViewModel(_connections, _temp.Saved, coordinator);
        var shell = new ShellViewModel(
            commands, coordinator, _connections, _temp.CreateRecent(_connections),
            explorer, new OutputViewModel(), new DependenciesViewModel(_connections),
            new DebuggerViewModel(new DebuggerService(), _dialogs, new BreakpointStore(null), _temp.Settings),
            _dialogs, _temp.History, _temp.Session, _temp.Builders, _temp.Settings, _temp.Saved,
            _temp.License(), TimeProvider.System, NullLogger<ShellViewModel>.Instance,
            savedQueries: _store, savedQueryLocalState: _localState);

        var s1 = _connections.Add(new FakeSession("C:/db/one.fdb"));
        var s2 = _connections.Add(new FakeSession("C:/db/two.fdb"));

        var now = DateTimeOffset.UtcNow;
        _store.Add(new SavedQuery
        {
            Id = Guid.NewGuid(),
            Title = "Check Version",
            Description = "Checks engine version",
            Sql = "select 1 from rdb$database",
            Tags = ["diag"],
            CreatedUtc = now,
            UpdatedUtc = now,
        });

        commands["view.savedQueries"].Execute(null);
        var doc = Assert.IsType<SavedQueriesViewModel>(shell.ActiveDocument);
        var card = Assert.Single(doc.Cards);

        // Open in Editor always opens a brand new SQL tab.
        card.OpenInEditorCommand.Execute(null);
        card.OpenInEditorCommand.Execute(null);
        Assert.Equal(2, shell.Documents.OfType<SqlEditorViewModel>().Count());

        // Run with 2 connected DBs prompts user to choose target.
        _dialogs.ChooseAnswers.Enqueue("two.fdb");
        card.RunCommand.Execute(null);
        Assert.Single(_dialogs.Chosen);
        Assert.Equal(3, shell.Documents.OfType<SqlEditorViewModel>().Count());

        // Command palette surfaces saved queries.
        shell.CommandPalette.Open(CommandPaletteMode.All);
        shell.CommandPalette.SearchText = "Check Version";
        var item = Assert.Single(shell.CommandPalette.Results, r => r.Group == CommandPaletteGroup.SavedQueries);
        shell.CommandPalette.ExecuteItemCommand.Execute(item);
        Assert.Equal(4, shell.Documents.OfType<SqlEditorViewModel>().Count());
    }
}
