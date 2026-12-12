using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FireStudio.App.Connections;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class ExecutionPlanTests : IDisposable
{
    private const string Query = "select 1 from rdb$database";
    private const string Detailed = """
        Select Expression
          -> Table "T" as "ALIAS" Full Scan
          -> Index "I" Full Scan
          -> Index "J" Range Scan (full match)
          -> Unknown operation
        """;
    private const string Compact = "\nPLAN (T NATURAL)\n";

    private readonly ConnectionManager _connections = new(NullLogger<ConnectionManager>.Instance);
    private readonly FakeSession _main = new();
    private readonly FakeSession _checker = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly ActiveConnection _connection;
    private readonly SqlEditorViewModel _editor;

    public ExecutionPlanTests()
    {
        _main.Another = _checker;
        _checker.EstimatePlan = (_, _) => Task.FromResult(Plan());
        _connection = _connections.Add(_main);
        _editor = new SqlEditorViewModel(_connections, _connection, "employee.fdb", 1, _dialogs)
        {
            CheckAsYouType = false,
            Text = Query,
        };
    }

    public void Dispose()
    {
        _editor.Dispose();
        _connections.Dispose();
    }

    private static ExecutionPlanData Plan() => new() { Detailed = Detailed, Compact = Compact };

    [Theory]
    [InlineData(false, "select 2 from rdb$database")]
    [InlineData(true, Query)]
    public async Task Explain_PreparesOnlyTheStatementAtTheCaretOrInTheSelection(bool selectFirst, string expected)
    {
        // Both caret lookup and selecting SQL with its custom terminator use the splitter.
        _editor.Text = $"set term ^ ;\n{Query}^\nselect 2 from rdb$database^";
        _editor.CaretOffset = _editor.Text.IndexOf("select 2", StringComparison.Ordinal) + 1;
        if (selectFirst)
        {
            _editor.SelectionStart = _editor.Text.IndexOf(Query, StringComparison.Ordinal);
            _editor.SelectionLength = Query.Length + 1;
        }

        string? prepared = null;
        _checker.EstimatePlan = (sql, _) =>
        {
            prepared = sql;
            return Task.FromResult(Plan());
        };

        await _editor.ExplainPlanCommand.ExecuteAsync(null);

        Assert.Equal(expected, prepared);
        Assert.Equal(1, _main.OpenAnotherCalls);
        Assert.Empty(_main.ExecutedSql);
        Assert.Empty(_checker.ExecutedSql);
        var plan = Assert.Single(_dialogs.ExecutionPlans);
        Assert.Equal(Detailed, plan.PlanText);
        Assert.True(plan.HasBothFormats);
        Assert.Equal("Full table scans: 1 · Index operations: 2 · Full index scans: 1", plan.Summary);
        plan.ShowCompact = true;
        Assert.Equal(Compact, plan.PlanText);
    }

    [Theory]
    [InlineData(0, "Select a SQL statement or place the caret in one.")]
    [InlineData(1, "Select one SQL statement to explain.")]
    [InlineData(2, "Client-side script commands have no execution plan.")]
    [InlineData(3, "Client-side script commands have no execution plan.")]
    public async Task Explain_ReportsSelectionsThatCannotBePrepared(int input, string message)
    {
        switch (input)
        {
            case 0:
                _editor.Text += ";\n-- selected comment";
                _editor.SelectionStart = Query.Length + 2;
                _editor.SelectionLength = _editor.Text.Length - _editor.SelectionStart;
                break;
            case 1:
                _editor.Text += "; " + Query;
                _editor.SelectionLength = _editor.Text.Length;
                break;
            case 2:
                _editor.Text = "commit;\n" + Query;
                break;
            case 3:
                _editor.Text = "set term ^ ;\n" + Query + "^";
                _editor.CaretOffset = 5;
                break;
        }

        await _editor.ExplainPlanCommand.ExecuteAsync(null);

        Assert.Equal(0, _main.OpenAnotherCalls);
        Assert.Equal(message, Assert.Single(_dialogs.ExecutionPlans).Error);
        Assert.Null(_editor.ErrorMessage);
    }

    [Fact]
    public async Task Explain_UsesCompactOnlyAndShowsNoPlanOrFirebirdErrorsInTheDialog()
    {
        _checker.EstimatePlan = (_, _) => Task.FromResult(new ExecutionPlanData { Detailed = "", Compact = Compact });
        await _editor.ExplainPlanCommand.ExecuteAsync(null);
        var compact = Assert.Single(_dialogs.ExecutionPlans);
        Assert.Equal(Compact, compact.PlanText);
        Assert.False(compact.HasBothFormats);
        Assert.Null(compact.Summary);

        _checker.EstimatePlan = null;
        await _editor.ExplainPlanCommand.ExecuteAsync(null);
        var empty = _dialogs.ExecutionPlans[^1];
        Assert.False(empty.HasPlan);
        Assert.Equal(Strings.SqlPlan_NoPlan, empty.Status);

        const string message = "Dynamic SQL Error\nToken unknown";
        _checker.EstimatePlan = (_, _) => Task.FromException<ExecutionPlanData>(new CoreException(message, CoreErrorKind.Database));
        await _editor.ExplainPlanCommand.ExecuteAsync(null);
        var invalid = _dialogs.ExecutionPlans[^1];
        Assert.Equal(message, invalid.Error);
        Assert.Null(invalid.Status);
        Assert.Null(_editor.ErrorMessage);
        Assert.Equal(0, _checker.DisposeCount);
    }

    [Fact]
    public async Task Explain_DisablesOnDisconnectAndWhileRunning()
    {
        _checker.Pending = new TaskCompletionSource<QueryResultData>();
        var command = _editor.ExplainPlanCommand;
        Assert.True(command.CanExecute(null));

        var run = _editor.RunCommand.ExecuteAsync(null);
        Assert.False(command.CanExecute(null));
        _checker.Pending.SetResult(FakeSession.DefaultQueryResult(Query));
        await run;
        Assert.True(command.CanExecute(null));

        _connections.Disconnect(_connection);
        Assert.False(command.CanExecute(null));
        await command.ExecuteAsync(null);
        Assert.Empty(_dialogs.ExecutionPlans);
    }

    [Theory]
    [InlineData("dialog")]
    [InlineData("tab")]
    [InlineData("disconnect")]
    public async Task Explain_DiscardsAnInFlightPlanWhenClosed(string close)
    {
        var pending = new TaskCompletionSource<ExecutionPlanData>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token = default;
        _checker.EstimatePlan = (_, cancellation) =>
        {
            token = cancellation;
            return pending.Task;
        };
        _dialogs.ExecutionPlanHandler = plan =>
        {
            Assert.Equal(Strings.SqlPlan_Loading, plan.Status);
            if (close == "tab")
                _editor.Dispose();
            else if (close == "disconnect")
                _connections.Disconnect(_connection);

            // For a tab close or disconnect, cancel before the dialog itself returns.
            Assert.Equal(close != "dialog", token.IsCancellationRequested);
        };

        var request = _editor.ExplainPlanCommand.ExecuteAsync(null);
        Assert.True(token.IsCancellationRequested);
        pending.SetResult(Plan());
        await request;

        var closed = Assert.Single(_dialogs.ExecutionPlans);
        Assert.False(closed.HasPlan);
        Assert.Null(closed.Error);
        Assert.Equal(Strings.SqlPlan_Cancelled, closed.Status);
    }

    [Fact]
    public async Task Explain_CancelsWhileTheCheckerIsBusy()
    {
        _checker.CheckGate = new TaskCompletionSource();
        var check = _connection.Checker.CheckAsync(Query, TestContext.Current.CancellationToken);
        _checker.EstimatePlan = (_, _) => throw new InvalidOperationException("The queued plan should never reach the session.");

        await _editor.ExplainPlanCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(Strings.SqlPlan_Cancelled, Assert.Single(_dialogs.ExecutionPlans).Status);

        _checker.CheckGate.SetResult();
        await check;
    }

    [Theory]
    [InlineData(AppTheme.Linen)]
    [InlineData(AppTheme.Merlot)]
    public void Dialog_RendersThePlanAndSwitchesFormatsInThePalette(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var model = new ExecutionPlanViewModel();
        var dialog = new ExecutionPlanDialog(model) { ShowActivated = false, Left = -10000, Top = -10000 };
        ControlGalleryTests.ApplyTheme(dialog.Resources, theme);
        try
        {
            dialog.Show();
            dialog.UpdateLayout();

            var status = Assert.IsType<TextBlock>(dialog.FindName("PlanStatus"));
            var box = Assert.IsType<TextBox>(dialog.FindName("PlanBox"));
            var format = Assert.IsType<CheckBox>(dialog.FindName("CompactPlanCheckBox"));
            var copy = Assert.IsType<Button>(dialog.FindName("CopyPlanButton"));
            Assert.Equal(Strings.SqlPlan_Loading, status.Text);
            Assert.Equal(Visibility.Collapsed, box.Visibility);
            Assert.False(copy.IsEnabled);

            model.LoadAsync(_connection.Checker, Query).GetAwaiter().GetResult();
            dialog.UpdateLayout();
            Assert.Equal(Visibility.Collapsed, status.Visibility);
            Assert.Equal(Visibility.Visible, box.Visibility);
            Assert.Equal(Visibility.Visible, format.Visibility);
            Assert.True(box.IsReadOnly);
            Assert.True(copy.IsEnabled);
            Assert.Contains("Unknown operation", box.Text);
            Assert.Equal(((SolidColorBrush)box.FindResource("Brush.Text.Primary")).Color, ((SolidColorBrush)box.Foreground).Color);
            Assert.Equal(box.FindResource("Font.Code"), box.FontFamily);

            format.SetCurrentValue(CheckBox.IsCheckedProperty, true);
            dialog.UpdateLayout();
            Assert.Equal(Compact, model.PlanText);
            Assert.Contains("PLAN (T NATURAL)", box.Text);
        }
        finally
        {
            dialog.Close();
        }

        Assert.Empty(errors.Messages);
    });
}
