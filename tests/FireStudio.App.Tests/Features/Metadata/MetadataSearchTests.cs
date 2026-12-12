using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.Metadata;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Metadata;

public sealed class MetadataSearchTests
{
    private static MetadataSearchData ResultsFor(string name, bool hasMore = false) => new()
    {
        HasMore = hasMore,
        Matches = [new MetadataMatchData
        {
            Type = DatabaseObjectType.Table,
            Name = name,
            Parent = "",
            Member = "ORDER_ID",
            Field = MetadataField.Column,
            Excerpt = "ORDER_ID",
        }],
    };

    [Fact]
    public async Task Search_OnlyPublishesTheLatestRequestAndReportsLimits()
    {
        var old = new TaskCompletionSource<MetadataSearchData>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken oldToken = default;
        using var main = new FakeSession
        {
            Another = new FakeSession
            {
                SearchMetadata = (text, limit, token) =>
                {
                    Assert.Equal(500, limit);
                    if (text == "old")
                    {
                        oldToken = token;
                        return old.Task;
                    }
                    Assert.Equal("new", text);
                    return Task.FromResult(ResultsFor("NEW", hasMore: true));
                },
            },
        };
        using var checker = new CheckerConnection(main);
        using var search = new MetadataSearchViewModel("employee.fdb", checker, (_, _) => Task.FromResult(true));
        Assert.False(search.SearchCommand.CanExecute(null));
        search.SearchText = "old";
        var previous = search.SearchCommand.ExecuteAsync(null);
        Assert.Equal(Strings.MetadataSearch_Searching, search.Status);

        search.SearchText = " new ";
        var current = search.SearchCommand.ExecuteAsync(null);
        Assert.True(oldToken.IsCancellationRequested);
        old.SetResult(ResultsFor("OLD"));
        await Task.WhenAll(previous, current).WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal("NEW", Assert.Single(search.Results).Name);
        Assert.Contains("first 1", search.Status);
        Assert.Null(search.Error);
        checker.Dispose();
        await checker.WhenClosed;
    }

    [Fact]
    public async Task Search_ReportsErrorsEmptyResultsAndMissingObjects()
    {
        using var another = new FakeSession
        {
            SearchMetadata = (_, _, _) => Task.FromException<MetadataSearchData>(new CoreException("Permission denied", CoreErrorKind.Database)),
        };
        using var main = new FakeSession { Another = another };
        using var checker = new CheckerConnection(main);
        using var search = new MetadataSearchViewModel("employee.fdb", checker, (_, _) => Task.FromResult(false)) { SearchText = "order" };
        await search.SearchCommand.ExecuteAsync(null);
        Assert.Equal("Permission denied", search.Error);
        Assert.Empty(search.Results);

        another.SearchMetadata = null;
        await search.SearchCommand.ExecuteAsync(null);
        Assert.Equal(Strings.MetadataSearch_Empty, search.Status);
        Assert.Null(search.Error);

        another.SearchMetadata = (_, _, _) => Task.FromResult(ResultsFor("ORDERS"));
        await search.SearchCommand.ExecuteAsync(null);
        search.SelectedMatch = Assert.Single(search.Results);
        await search.RevealCommand.ExecuteAsync(null);
        Assert.Contains("ORDERS", search.Error);
        search.Disconnect();
        Assert.Equal(Strings.MetadataSearch_Disconnected, search.Status);
        Assert.Empty(search.Results);
        Assert.False(search.SearchCommand.CanExecute(null));
        Assert.False(search.RevealCommand.CanExecute(null));
        checker.Dispose();
        await checker.WhenClosed;
    }

    [Theory]
    [InlineData(AppTheme.Linen)]
    [InlineData(AppTheme.Merlot)]
    public void SearchDialog_BindsKeyboardSearchAndReveal(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var main = new FakeSession { Another = new FakeSession { SearchMetadata = (_, _, _) => Task.FromResult(ResultsFor("ORDERS")) } };
        using var checker = new CheckerConnection(main);
        using var search = new MetadataSearchViewModel("employee.fdb", checker, (_, _) => Task.FromResult(true));
        var dialog = new MetadataSearchDialog(search) { ShowActivated = false, Left = -10000, Top = -10000 };
        ControlGalleryTests.ApplyTheme(dialog.Resources, theme);
        try
        {
            dialog.Show();
            dialog.UpdateLayout();
            var input = Assert.IsType<TextBox>(dialog.FindName("SearchBox"));
            var list = Assert.IsType<ListBox>(dialog.FindName("MatchesList"));
            var searchKey = Assert.IsType<KeyBinding>(Assert.Single(input.InputBindings.Cast<InputBinding>()));
            var revealKey = Assert.IsType<KeyBinding>(Assert.Single(list.InputBindings.Cast<InputBinding>()));
            Assert.Equal(Key.Enter, searchKey.Key);
            Assert.Equal(Key.Enter, revealKey.Key);
            Assert.Same(search.SearchCommand, searchKey.Command);
            Assert.Same(search.RevealCommand, revealKey.Command);

            input.Text = "order";
            search.SearchCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            dialog.UpdateLayout();
            list.SelectedIndex = 0;
            Assert.Equal("ORDERS", Assert.IsType<MetadataSearchRow>(list.SelectedItem).Name);
            Assert.True(search.RevealCommand.CanExecute(null));
            search.RevealCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Assert.False(dialog.IsVisible);
        }
        finally
        {
            if (dialog.IsVisible)
                dialog.Close();
        }
        Assert.Empty(errors.Messages);
    });
}
