using System.Text.RegularExpressions;
using System.Windows;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.FindInTabs;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Features.Output;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.FindInTabs;

public sealed class FindInTabsTests : IDisposable
{
    private readonly TempSavedConnections _temp = new();

    public void Dispose() => _temp.Dispose();

    private (ShellViewModel Shell, ConnectionManager Connections, FakeDialogService Dialogs) CreateShell()
    {
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var dialogs = new FakeDialogService();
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
        Keymaps.Apply(shell.Commands, _temp.Settings.Current);
        return (shell, connections, dialogs);
    }

    [Fact]
    public void Engine_SearchesMultipleTabTypes_RespectsCaseWholeWordRegexAndTruncation()
    {
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var active = connections.Add(new FakeSession("app.fdb"));
        var dialogs = new FakeDialogService();

        var sql = new SqlEditorViewModel(connections, active, "app.fdb", 1, dialogs)
        {
            Text = "SELECT user_id, id FROM users;\nSELECT ID FROM orders;",
        };
        var proc = new ProcedureEditorViewModel(active, "app.fdb", "CALC")
        {
            Body = "BEGIN\n  id = id + 1;\nEND",
        };
        var pkg = new PackageEditorViewModel(active, "app.fdb", "PKG_UTIL")
        {
            HeaderSource = "PROCEDURE P(id INTEGER);",
            BodySource = "PROCEDURE P(id INTEGER) AS BEGIN END",
            IncludeBody = true,
        };
        var roSource = new PsqlSourceDocumentViewModel(active, "app.fdb", DatabaseObjectType.Function, "FN_RO");

        var targets = FindInTabsEngine.ExtractTargets([sql, proc, pkg, roSource]);
        Assert.Equal(5, targets.Count); // sql, proc, pkg header, pkg body, roSource

        // Whole word + case sensitive
        var exact = FindInTabsEngine.Search(targets, "ID", new FindInTabsOptions(MatchCase: true, WholeWord: true), out var truncated);
        Assert.False(truncated);
        var match = Assert.Single(exact);
        Assert.Equal(2, match.Line);
        Assert.Equal(8, match.Column);
        Assert.Equal("ID", match.MatchText);

        // Regex with capture group + truncation limit
        var regexMatches = FindInTabsEngine.Search(targets, @"(\w+)_id", new FindInTabsOptions(UseRegex: true), out _);
        Assert.Single(regexMatches);

        var capped = FindInTabsEngine.Search(targets, "id", new FindInTabsOptions(), out var wasTruncated, maxMatches: 2);
        Assert.True(wasTruncated);
        Assert.Equal(2, capped.Count);
    }

    [Fact]
    public void Engine_ReplaceSingleAndReplaceAll_SupportRegexGroupsLiteralDollarAndSkipReadOnly()
    {
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var active = connections.Add(new FakeSession("app.fdb"));
        var dialogs = new FakeDialogService();

        var sql = new SqlEditorViewModel(connections, active, "app.fdb", 1, dialogs)
        {
            Text = "SELECT user_id, order_id FROM t;",
        };
        var proc = new ProcedureEditorViewModel(active, "app.fdb", "P_TEST")
        {
            Body = "BEGIN\n  x = item_id;\nEND",
        };
        var readOnlyTarget = new FindInTabsTarget(sql, "RO", "", () => "item_id", null, null, IsReadOnly: true);
        var targets = FindInTabsEngine.ExtractTargets([sql, proc]).Append(readOnlyTarget).ToList();

        // Regex replace single with capture group
        var optsRegex = new FindInTabsOptions(UseRegex: true);
        var matches = FindInTabsEngine.Search(targets, @"(\w+)_id", optsRegex, out _);
        Assert.True(FindInTabsEngine.ReplaceSingle(matches[0], @"(\w+)_id", "id_$1", optsRegex));
        Assert.Equal("SELECT id_user, order_id FROM t;", sql.Text);

        // Stale match offset returns false
        Assert.False(FindInTabsEngine.ReplaceSingle(matches[0], @"(\w+)_id", "id_$1", optsRegex));

        // Literal mode keeps $1 literal
        var literalMatches = FindInTabsEngine.Search(targets, "order_id", new FindInTabsOptions(UseRegex: false), out _);
        Assert.True(FindInTabsEngine.ReplaceSingle(Assert.Single(literalMatches), "order_id", "$1_val", new FindInTabsOptions(UseRegex: false)));
        Assert.Equal("SELECT id_user, $1_val FROM t;", sql.Text);

        // ReplaceAll skips read-only target
        var summary = FindInTabsEngine.ReplaceAll(targets, "item_id", "new_id", new FindInTabsOptions());
        Assert.Equal(1, summary.TotalReplacements);
        Assert.Equal(1, summary.TabsModified);
        Assert.Equal(1, summary.ReadOnlyTabsSkipped);
        Assert.Contains("new_id", proc.Body);
    }

    [Fact]
    public void ViewModelAndShell_OpenPrefillNavigateReplaceAndConfirmReplaceAll()
    {
        var (shell, connections, dialogs) = CreateShell();
        var active = connections.Add(new FakeSession("app.fdb"));

        var sql1 = new SqlEditorViewModel(connections, active, "app.fdb", 1, dialogs)
        {
            Text = "SELECT old_col FROM customers;",
            SelectionStart = 7,
            SelectionLength = 7,
        };
        var sql2 = new SqlEditorViewModel(connections, active, "app.fdb", 2, dialogs)
        {
            Text = "SELECT old_col FROM orders;",
        };
        shell.OpenDocument(sql1);
        shell.OpenDocument(sql2);
        shell.ActiveDocument = sql1;

        shell.Commands["edit.findInTabs"].Execute(null);
        Assert.True(shell.FindInTabs.IsVisible);
        Assert.Equal("old_col", shell.FindInTabs.SearchText);
        Assert.Equal(2, shell.FindInTabs.Matches.Count);

        // Navigate to match in sql2 activates sql2 and sets selection
        (int Start, int Length)? revealed = null;
        sql2.SelectionRevealRequested += (_, span) => revealed = span;
        shell.FindInTabs.NavigateMatchCommand.Execute(shell.FindInTabs.Matches[1]);
        Assert.Same(sql2, shell.ActiveDocument);
        Assert.Equal((7, 7), revealed);

        // Invalid regex shows error without throwing
        shell.FindInTabs.UseRegex = true;
        shell.FindInTabs.SearchText = "[unclosed";
        Assert.NotNull(shell.FindInTabs.ErrorMessage);
        Assert.Empty(shell.FindInTabs.Matches);

        // Confirm ReplaceAll: false cancels, true replaces across both tabs
        shell.FindInTabs.UseRegex = false;
        shell.FindInTabs.SearchText = "old_col";
        shell.FindInTabs.ReplaceText = "new_col";

        dialogs.ConfirmAnswer = false;
        shell.FindInTabs.ReplaceAllCommand.Execute(null);
        Assert.Contains("old_col", sql1.Text);
        Assert.Contains("old_col", sql2.Text);

        dialogs.ConfirmAnswer = true;
        shell.FindInTabs.ReplaceAllCommand.Execute(null);
        Assert.Equal("SELECT new_col FROM customers;", sql1.Text);
        Assert.Equal("SELECT new_col FROM orders;", sql2.Text);
        Assert.Empty(shell.FindInTabs.Matches);
    }

    [Theory]
    [InlineData(AppTheme.Merlot)]
    [InlineData(AppTheme.Linen)]
    public void FindInTabsView_RendersMatchesAndErrorsWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var active = connections.Add(new FakeSession("app.fdb"));
        var sql = new SqlEditorViewModel(connections, active, "app.fdb", 1, new FakeDialogService())
        {
            Text = "SELECT alpha_id FROM t1;\nSELECT alpha_id FROM t2;",
        };

        var vm = new FindInTabsViewModel(() => [sql], _ => { });
        vm.OpenAndFocus("alpha_id");

        var view = new FindInTabsView { DataContext = vm, Width = 640, Height = 280 };
        var host = new Window
        {
            Width = 640,
            Height = 280,
            Content = view,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            Left = -10000,
            Top = -10000,
        };
        ControlGalleryTests.ApplyTheme(host.Resources, theme);

        try
        {
            host.Show();
            host.UpdateLayout();
            Assert.Equal(2, vm.Matches.Count);

            vm.UseRegex = true;
            vm.SearchText = "(";
            host.UpdateLayout();
            Assert.NotNull(vm.ErrorMessage);
        }
        finally
        {
            host.Close();
        }
    });
}
