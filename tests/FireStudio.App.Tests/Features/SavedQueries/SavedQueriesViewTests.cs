using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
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
        var view = new SavedQueriesView { DataContext = vm };
        ControlGalleryTests.ApplyTheme(view.Resources, AppTheme.Forge);
        var host = new Window
        {
            Content = view,
            Width = 620,
            Height = 600,
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -10000,
            Top = -10000,
        };
        host.Show();
        try
        {
            view.UpdateLayout();

            var card = Assert.Single(vm.Cards);
            var container = Assert.IsAssignableFrom<DependencyObject>(
                ((ItemsControl)view.FindName("CardsList")).ItemContainerGenerator.ContainerFromItem(card));
            var titleBox = FindVisualChild<TextBox>(container, "TitleBox");
            Assert.NotNull(titleBox);
            Assert.True(titleBox.ActualWidth >= 200, $"Expected narrow-layout title width >= 200, got {titleBox.ActualWidth}.");

            var scopeChip = FindVisualChild<Border>(container, "ScopeChip");
            var scopeChipText = FindVisualChild<TextBlock>(container, "ScopeChipText");
            Assert.NotNull(scopeChip);
            Assert.NotNull(scopeChipText);
            Assert.Equal(0, scopeChip.Margin.Left);
            Assert.Equal(VerticalAlignment.Center, scopeChipText.VerticalAlignment);

            var previewBlock = FindVisualChild<TextBlock>(container, "SqlPreviewText");
            Assert.NotNull(previewBlock);
            Assert.True(previewBlock.Inlines.OfType<Run>().Count() > 1, "Expected SqlSyntaxText to split SQL into highlighted Run inlines.");

            // Expand SQL editor, verify AvalonEdit SqlTextEditor loads and syncs edits & revert.
            card.ToggleSqlExpandedCommand.Execute(null);
            host.Width = 1200;
            host.Height = 700;
            view.UpdateLayout();

            var editor = FindVisualChild<SqlTextEditor>(container, "CardSqlEditor");
            Assert.NotNull(editor);
            Assert.Equal(card.EditableSql, editor.Text);
            editor.Text = "select 1 from rdb$database";
            Assert.Equal("select 1 from rdb$database", card.EditableSql);
            card.RevertSqlCommand.Execute(null);
            Assert.Equal(card.Entry.Query.Sql, editor.Text);
        }
        finally
        {
            host.Close();
        }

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

    private static T? FindVisualChild<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && match.Name == name)
                return match;
            if (FindVisualChild<T>(child, name) is { } nested)
                return nested;
        }
        return null;
    }
}
