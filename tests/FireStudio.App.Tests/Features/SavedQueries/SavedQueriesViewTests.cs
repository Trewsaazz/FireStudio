using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.SavedQueries;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SavedQueries;

public sealed class SavedQueriesViewTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"firestudio-sq-view-{Guid.NewGuid():N}");

    public SavedQueriesViewTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void SavedQueriesViewAndDialogs_RenderWithoutBindingErrors() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var temp = new TempSavedConnections();
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var dialogs = new FakeDialogService();
        var store = new SavedQueryStore(Path.Combine(_dir, "saved-queries.json"), NullLogger<SavedQueryStore>.Instance);
        var local = new SavedQueryLocalStateStore(Path.Combine(_dir, "saved-queries-local.json"), NullLogger<SavedQueryLocalStateStore>.Instance);
        var now = DateTimeOffset.UtcNow;
        store.Add(new SavedQuery
        {
            Id = Guid.NewGuid(),
            Title = "Sample Diagnostics",
            Description = "Multi-line\ndescription",
            Sql = "select * from rdb$relations where rdb$system_flag = :sys_flag",
            Tags = ["diag"],
            Parameters = [new SavedQueryParameter("sys_flag", "0 for user objects", "smallint", "0")],
            CreatedUtc = now,
            UpdatedUtc = now,
        });

        using var vm = new SavedQueriesViewModel(store, local, temp.Saved, connections, dialogs, action => action());
        var view = new SavedQueriesView { DataContext = vm, Width = 900, Height = 600 };
        ControlGalleryTests.ApplyTheme(view.Resources, AppTheme.Forge);
        view.Measure(new Size(900, 600));
        view.Arrange(new Rect(0, 0, 900, 600));
        view.UpdateLayout();

        Assert.Single(vm.Cards);

        // Verify dialogs bind cleanly too.
        var saveDialog = new SaveQueryDialog(new SaveQueryRequest(
            "My Query", "select 1 from rdb$database", "Ops", ["tag1"],
            [new SaveQueryScopeOption(null, "Global")], null, [new SaveQueryLibraryTarget(null, "My Queries")]));
        ControlGalleryTests.ApplyTheme(saveDialog.Resources, AppTheme.Forge);
        saveDialog.Measure(new Size(480, 400));

        var sharedDialog = new SharedLibrariesDialog(new SharedLibrariesDialogViewModel(
            [new SharedLibraryConfig(Guid.NewGuid(), "Team", _dir)], dialogs));
        ControlGalleryTests.ApplyTheme(sharedDialog.Resources, AppTheme.Forge);
        sharedDialog.Measure(new Size(560, 420));

        var revDialog = new SavedQueryRevisionDialog("Sample", "select 2 from rdb$database",
            [new SavedQueryRevision(now, "select 1 from rdb$database", "Sample")]);
        ControlGalleryTests.ApplyTheme(revDialog.Resources, AppTheme.Forge);
        revDialog.Measure(new Size(760, 480));

        var c1 = connections.Add(new FakeSession("C:/db/a.fdb"));
        var multiDialog = new MultiDbRunDialog("Sample", [c1]);
        ControlGalleryTests.ApplyTheme(multiDialog.Resources, AppTheme.Forge);
        multiDialog.Measure(new Size(460, 400));

        var paramDialog = new ParameterPromptDialog([new SqlParameterInput("sys_flag", "0", false, "0 for user objects", "smallint")]);
        ControlGalleryTests.ApplyTheme(paramDialog.Resources, AppTheme.Forge);
        paramDialog.Measure(new Size(480, 300));

        using var multiVm = new MultiDbQueryResultViewModel("Sample", "select 1 from rdb$database", [c1], connections, dialogs, "multi-1");
        var multiView = new MultiDbQueryResultView { DataContext = multiVm, Width = 800, Height = 500 };
        ControlGalleryTests.ApplyTheme(multiView.Resources, AppTheme.Forge);
        multiView.Measure(new Size(800, 500));
        multiView.Arrange(new Rect(0, 0, 800, 500));
        multiView.UpdateLayout();

        Assert.Empty(errors.Messages);
    });
}
