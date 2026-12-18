using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FireStudio.App.Connections;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;
using ICSharpCode.AvalonEdit.Rendering;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SqlEditor;

// Builds the real SQL editor tab in each theme with a script, a result grid, an error (with its
// underline) and the search panel. Fails on binding errors and checks the highlighting reached the text; the images go
// to gallery/<theme>-sql-editor.png for review.
public sealed class SqlEditorViewTests
{
    private const string Script = """
        -- Customers with open orders
        select c.id, c.name, count(o.id) as orders, cast(sum(o.total) as numeric(18, 2)) as total
        from customers c
        join orders o on o.customer_id = c.id
        where o.status = 'OPEN' and o.created >= :since
        group by c.id, c.name;

        execute block returns (n integer)
        as
        begin
            n = 0;
            while (n < 3) do
            begin
                n = n + 1;
                suspend;
            end
        end;

        select * from custmers;
        """;

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void SqlEditor_RendersWithoutBindingErrors_AndHighlights(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var session = new FakeSession
        {
            Query = (_, _) => new QueryResultData
            {
                Columns =
                [
                    new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer },
                    new ResultColumn { Name = "NAME", TypeName = "VARCHAR(40)", Kind = ResultColumnKind.Text },
                    new ResultColumn { Name = "ORDERS", TypeName = "BIGINT", Kind = ResultColumnKind.Integer },
                    new ResultColumn { Name = "TOTAL", TypeName = "NUMERIC(18,2)", Kind = ResultColumnKind.Decimal },
                ],
                Rows =
                [
                    [1L, "Ana Torres", 3L, 1240.50m],
                    [2L, "Bruno DÃ­az", 1L, 99.90m],
                    [3L, null, 7L, 18320.00m],
                ],
            },
        };
        // Statements run on the editor's own connection.
        var main = new FakeSession { Another = session };
        var dialogs = new FakeDialogService
        {
            PromptSqlParametersHandler = _ => new Dictionary<string, SqlParameterValue>(StringComparer.OrdinalIgnoreCase)
            {
                ["since"] = new("'2026-01-01'", false),
            },
        };
        var editor = new SqlEditorViewModel(connections, connections.Add(main), "employee.fdb", 1, dialogs);

        var view = new SqlEditorView { Width = 1000, Height = 760 };
        var border = new Border { Child = view };
        border.SetResourceReference(Border.BackgroundProperty, "Brush.Surface.Panel");
        border.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "Font.UI");
        border.SetResourceReference(System.Windows.Documents.TextElement.FontSizeProperty, "FontSize.Body");
        border.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.Text.Primary");
        ControlGalleryTests.ApplyTheme(border.Resources, theme);
        editor.Text = Script;
        view.DataContext = editor;

        // A run that returns rows, then one that fails where Firebird says.
        editor.CaretOffset = Script.IndexOf("select c.id", StringComparison.Ordinal);
        editor.RunCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        session.QueryFailure = new CoreException(
            "Dynamic SQL Error\n-SQL error code = -204\n-Table unknown\n-CUSTMERS\n-At line 1, column 15", CoreErrorKind.Database);
        editor.CaretOffset = Script.IndexOf("custmers", StringComparison.Ordinal);
        editor.RunCommand.ExecuteAsync(null).GetAwaiter().GetResult();

        // The search panel (Ctrl+F), open on a word. It lives in the adorner layer, as in the window.
        var root = new AdornerDecorator { Child = border };
        root.Measure(new Size(view.Width, view.Height));
        root.Arrange(new Rect(root.DesiredSize));
        var text = (SqlTextEditor)view.FindName("Editor");
        text.SearchPanel.SearchPattern = "orders";
        text.SearchPanel.Open();

        ControlGalleryTests.Save(root, $"{theme}-sql-editor.png");

        Assert.Empty(errors.Messages);
        Assert.Equal(Script, text.Text);
        Assert.Equal(Script.IndexOf("custmers", StringComparison.Ordinal), text.ErrorOffset);

        // "select" on line 2 is drawn in the theme's keyword colour.
        var line = text.TextArea.TextView.GetOrConstructVisualLine(text.Document.GetLineByNumber(2));
        var select = line.Elements.First(e => e.VisualColumn == 0);
        var expected = (SolidColorBrush)border.FindResource("Brush.Syntax.Keyword");
        Assert.Equal(expected.Color, ((SolidColorBrush)select.TextRunProperties.ForegroundBrush).Color);
        Assert.Equal(4, ((DataGrid)view.FindName("Grid")).Columns.Count);
    });

    [Fact]
    public void FileRunDocument_ShowsTheFilePanelInsteadOfTheEditor_WithoutBindingErrors() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var path = Path.Combine(Path.GetTempPath(), $"firestudio-view-{Guid.NewGuid():N}.sql");
        File.WriteAllText(path, "select 1 from rdb$database;");
        try
        {
            var editor = new SqlEditorViewModel(connections, connections.Add(new FakeSession { Another = new FakeSession() }), "employee.fdb", 1, new FakeDialogService());
            editor.ConfigureFileRun(path, new System.Text.UTF8Encoding(false, true), 28);
            var view = new SqlEditorView { Width = 1000, Height = 760, DataContext = editor };
            var root = new AdornerDecorator { Child = view };
            void Flush() => view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

            root.Measure(new Size(view.Width, view.Height));
            root.Arrange(new Rect(root.DesiredSize));
            Flush();

            var encoding = (TextBox)view.FindName("FileEncoding");
            var text = (SqlTextEditor)view.FindName("Editor");
            Assert.Equal("utf-8", encoding.Text);
            Assert.True(encoding.IsEnabled);
            Assert.True(encoding.Focusable);
            Assert.Equal(Visibility.Collapsed, ((Border)text.Parent).Visibility);
            Assert.True(editor.IsEditorReadOnly);
            Assert.Empty(errors.Messages);
        }
        finally
        {
            File.Delete(path);
        }
    });

    [Fact]
    public void WhileRunning_StopAppearsBesideADisabledRun_AndCtrlBreakStops() => Sta.Run(() =>
    {
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var session = new FakeSession { Pending = new TaskCompletionSource<QueryResultData>() };
        var editor = new SqlEditorViewModel(connections, connections.Add(new FakeSession { Another = session }), "employee.fdb", 1, new FakeDialogService());
        var view = new SqlEditorView { DataContext = editor };
        var run = (Button)view.FindName("RunButton");
        var stop = (Button)view.FindName("StopButton");
        var explain = (Button)view.FindName("ExplainPlanButton");

        // Bindings attach on the dispatcher queue: let it run before looking.
        void Flush() => view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

        Flush();
        Assert.Equal(Visibility.Visible, run.Visibility);
        Assert.Equal(Visibility.Collapsed, stop.Visibility);
        Assert.Same(editor.ExplainPlanCommand, explain.Command);
        Assert.True(explain.IsEnabled);

        // Neither takes keyboard focus, so Ctrl+Break still reaches the editor after a click on Run.
        Assert.False(run.Focusable);
        Assert.False(stop.Focusable);

        editor.Text = "select 1 from rdb$database";
        _ = editor.RunCommand.ExecuteAsync(null);
        Flush();

        // Run stays where it was, disabled, so a double-click on Run does not land on Stop.
        Assert.Equal(Visibility.Visible, run.Visibility);
        Assert.False(run.IsEnabled);
        Assert.False(explain.IsEnabled);
        Assert.Equal(Visibility.Visible, stop.Visibility);
        Assert.True(stop.IsEnabled);

        var ctrlBreak = view.InputBindings.OfType<KeyBinding>()
            .Single(b => b.Key == Key.Cancel && b.Modifiers == ModifierKeys.Control);
        Assert.Same(editor.StopCommand, ctrlBreak.Command);
    });

    [Fact]
    public void FormatAndZoom_HaveTheirKeys_TheFontFollowsTheZoom_AndTheChipResetsIt() => Sta.Run(() =>
    {
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var editor = new SqlEditorViewModel(connections, connections.Add(new FakeSession()), "employee.fdb", 1, new FakeDialogService());
        var view = new SqlEditorView { DataContext = editor };
        var textEditor = (SqlTextEditor)view.FindName("Editor");
        var zoomButton = (Button)view.FindName("ZoomButton");
        void Flush() => view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

        ICommand? Bound(Key key, ModifierKeys modifiers) =>
            view.InputBindings.OfType<KeyBinding>().SingleOrDefault(b => b.Key == key && b.Modifiers == modifiers)?.Command;

        Flush();
        Assert.Same(editor.FormatCommand, Bound(Key.F, ModifierKeys.Control | ModifierKeys.Shift));
        Assert.Same(editor.ZoomInCommand, Bound(Key.OemPlus, ModifierKeys.Control));
        Assert.Same(editor.ZoomOutCommand, Bound(Key.OemMinus, ModifierKeys.Control));
        Assert.Same(editor.ResetZoomCommand, Bound(Key.D0, ModifierKeys.Control));
        Assert.Equal(13, textEditor.FontSize);
        Assert.Equal(Visibility.Collapsed, zoomButton.Visibility);

        editor.ZoomInCommand.Execute(null);
        editor.ZoomInCommand.Execute(null);
        Flush();
        Assert.Equal(15.6, textEditor.FontSize);
        Assert.Equal(Visibility.Visible, zoomButton.Visibility);

        zoomButton.Command.Execute(null);
        Flush();
        Assert.Equal(13, textEditor.FontSize);
    });

    [Fact]
    public void Results_LoadMoreShowsWhileRowsRemain_SortShowsItsArrow_AndCopyTakesTheSelection() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var session = new FakeSession
        {
            Query = (_, _) => new QueryResultData
            {
                Columns =
                [
                    new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer },
                    new ResultColumn { Name = "NAME", TypeName = "VARCHAR(40)", Kind = ResultColumnKind.Text },
                ],
                Rows = [[1L, "Ann"], [2L, "Cy"], [3L, "Bea"]],
                Truncated = true,
            },
            MoreRows = _ => [[4L, "Dee"]],
        };
        var editor = new SqlEditorViewModel(connections, connections.Add(new FakeSession { Another = session }), "employee.fdb", 1, new FakeDialogService());
        var view = new SqlEditorView { DataContext = editor, Width = 800, Height = 600 };
        var border = new Border { Child = view };
        ControlGalleryTests.ApplyTheme(border.Resources, AppTheme.Linen);
        void Flush()
        {
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            border.Measure(new Size(view.Width, view.Height));
            border.Arrange(new Rect(border.DesiredSize));
        }

        editor.Text = "select id, name from t";
        editor.RunCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Flush();

        var loadMore = (Button)view.FindName("LoadMoreButton");
        var loadAll = (Button)view.FindName("LoadAllButton");
        Assert.Equal(Visibility.Visible, loadMore.Visibility);
        Assert.Equal(Visibility.Visible, loadAll.Visibility);
        Assert.NotNull(view.FindName("FilterBox"));

        // A header click sorts in the view model; the arrow follows it.
        var grid = (DataGrid)view.FindName("Grid");
        Assert.True(grid.CanUserSortColumns);
        editor.SortBy(1);
        Flush();
        Assert.Equal(ListSortDirection.Ascending, grid.Columns[1].SortDirection);
        Assert.Null(grid.Columns[0].SortDirection);

        // Copy takes the selected cells, in the order shown; with nothing selected, every row shown.
        grid.SelectedCells.Add(new DataGridCellInfo(editor.ResultRows[1], grid.Columns[1]));
        grid.SelectedCells.Add(new DataGridCellInfo(editor.ResultRows[0], grid.Columns[1]));
        Assert.Equal("NAME\r\nAnn\r\nBea\r\n", view.SelectionText(ResultCopyFormat.Tsv));
        grid.UnselectAllCells();
        Assert.Equal("ID,NAME\r\n1,Ann\r\n3,Bea\r\n2,Cy\r\n", view.SelectionText(ResultCopyFormat.Csv));
        Assert.Contains(grid.CommandBindings.OfType<CommandBinding>(), binding => binding.Command == ApplicationCommands.Copy);
        Assert.Equal(3, grid.ContextMenu.Items.Count);

        editor.LoadMoreCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Flush();
        Assert.Equal(Visibility.Collapsed, loadMore.Visibility);
        Assert.Empty(errors.Messages);
    });

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void TransactionToolbar_ShowsTheOpenTransaction_OnAProductionDatabase(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var active = connections.Add(new FakeSession { Another = new FakeSession() }, isProduction: true);
        var dialogs = new FakeDialogService();
        var editor = new SqlEditorViewModel(connections, active, "sales.fdb", 1, dialogs) { Text = "update orders set status = 'SHIPPED' where id = 7" };

        var view = new SqlEditorView { Width = 1100, Height = 360 };
        var border = new Border { Child = view };
        border.SetResourceReference(Border.BackgroundProperty, "Brush.Surface.Panel");
        border.SetResourceReference(TextElement.FontFamilyProperty, "Font.UI");
        border.SetResourceReference(TextElement.FontSizeProperty, "FontSize.Body");
        border.SetResourceReference(TextElement.ForegroundProperty, "Brush.Text.Primary");
        ControlGalleryTests.ApplyTheme(border.Resources, theme);
        view.DataContext = editor;
        void Flush() => view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

        var autoCommit = (CheckBox)view.FindName("AutoCommitBox");
        var commit = (Button)view.FindName("CommitButton");
        var chip = (FrameworkElement)view.FindName("TransactionChip");
        Flush();
        Assert.Equal(Visibility.Collapsed, commit.Visibility);
        Assert.Equal(Visibility.Collapsed, chip.Visibility);
        Assert.Equal(Visibility.Visible, ((FrameworkElement)view.FindName("ProductionChip")).Visibility);

        autoCommit.IsChecked = false;
        editor.RunCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        border.Measure(new Size(view.Width, view.Height));
        border.Arrange(new Rect(border.DesiredSize));
        Flush();

        Assert.False(editor.AutoCommit);
        Assert.Equal(Visibility.Visible, commit.Visibility);
        Assert.True(commit.IsEnabled);
        Assert.Equal(Visibility.Visible, chip.Visibility);
        Assert.False(((ComboBox)view.FindName("IsolationBox")).IsEnabled);
        ControlGalleryTests.Save(border, $"{theme}-sql-editor-transaction.png");

        // Turning auto-commit on asks first; cancelled, the switch goes back to off.
        autoCommit.IsChecked = true;
        Flush();
        Assert.Single(dialogs.Chosen);
        Assert.False(autoCommit.IsChecked);
        Assert.True(editor.IsInTransaction);
        Assert.Empty(errors.Messages);
    });

    [Fact]
    public void DatabasePicker_ListsTheDatabases_AndIsDisabledWhileATransactionIsOpen() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var active = connections.Add(new FakeSession { Another = new FakeSession() });
        var editor = new SqlEditorViewModel(connections, active, "employee.fdb", 1, new FakeDialogService()) { Text = "insert into t values (1)" };
        editor.DatabaseChoices = () =>
        [
            new SqlDatabaseChoice("employee.fdb", true, true, () => Task.FromResult<ActiveConnection?>(active)),
            new SqlDatabaseChoice("Sales", false, false, () => Task.FromResult<ActiveConnection?>(null)),
        ];
        var view = new SqlEditorView { Width = 1100, Height = 360 };
        var border = new Border { Child = view };
        ControlGalleryTests.ApplyTheme(border.Resources, AppTheme.Merlot);
        view.DataContext = editor;
        void Flush() => view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
        Flush();

        var picker = (Button)view.FindName("DatabasePicker");
        Assert.True(picker.IsEnabled);
        picker.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Flush();
        // The menu cannot pop up in a view that is not shown; its items are what it would list.
        var menu = picker.ContextMenu;
        Assert.Equal(["employee.fdb", "Sales"], menu.Items.Cast<SqlDatabaseChoice>().Select(choice => choice.Name));
        menu.IsOpen = false;

        editor.AutoCommit = false;
        editor.RunCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Flush();
        Assert.False(picker.IsEnabled);
        Assert.Equal(editor.MoveTip, picker.ToolTip);
        Assert.Empty(errors.Messages);
        editor.Dispose();
    });

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void CheckProblems_AreUnderlined_F8GoesToEach_AndEditingAStatementHidesItsOwn(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var another = new FakeSession
        {
            Check = sql => sql.StartsWith("selec ", StringComparison.Ordinal)
                ? new SqlProblem { Kind = SqlProblemKind.Syntax, Line = 1, Column = 1, Message = "Token unknown - line 1, column 1\nselec" }
                : sql.Contains("ordrs", StringComparison.Ordinal)
                    ? new SqlProblem { Kind = SqlProblemKind.UnknownObject, Line = 2, Column = 6, Message = "Table unknown\nORDRS" }
                    : null,
        };
        var active = connections.Add(new FakeSession { Another = another });
        var editor = new SqlEditorViewModel(connections, active, "employee.fdb", 1, new FakeDialogService()) { CheckDelay = TimeSpan.Zero };
        var view = new SqlEditorView { Width = 1100, Height = 360 };
        var border = new Border { Child = view };
        border.SetResourceReference(Border.BackgroundProperty, "Brush.Surface.Panel");
        border.SetResourceReference(TextElement.FontFamilyProperty, "Font.UI");
        border.SetResourceReference(TextElement.FontSizeProperty, "FontSize.Body");
        border.SetResourceReference(TextElement.ForegroundProperty, "Brush.Text.Primary");
        ControlGalleryTests.ApplyTheme(border.Resources, theme);
        view.DataContext = editor;
        void Flush() => view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

        const string text = "selec first_name from employee;\n\nselect *\nfrom ordrs\nwhere id = 7;";
        editor.Text = text;
        editor.WhenChecked.GetAwaiter().GetResult();
        Flush();

        var textEditor = (SqlTextEditor)view.FindName("Editor");
        Assert.Equal([text.IndexOf("selec", StringComparison.Ordinal), text.IndexOf("ordrs", StringComparison.Ordinal)],
            textEditor.VisibleProblems.Select(problem => problem.Offset));
        Assert.Equal(Visibility.Visible, ((FrameworkElement)view.FindName("ProblemsButton")).Visibility);
        ControlGalleryTests.Save(border, $"{theme}-sql-editor-problems.png");

        textEditor.CaretOffset = 0;
        textEditor.GoToProblem(forward: true);
        Assert.Equal(text.IndexOf("ordrs", StringComparison.Ordinal), textEditor.CaretOffset);
        textEditor.GoToProblem(forward: true);
        Assert.Equal(0, textEditor.CaretOffset);
        textEditor.GoToProblem(forward: false);
        Assert.Equal(text.IndexOf("ordrs", StringComparison.Ordinal), textEditor.CaretOffset);

        // Typing in the first statement hides its problem; the other one moves along with the text.
        textEditor.Document.Insert(5, "t");
        Assert.Equal([text.IndexOf("ordrs", StringComparison.Ordinal) + 1], textEditor.VisibleProblems.Select(problem => problem.Offset));
        Assert.Empty(errors.Messages);
        editor.Dispose();
    });

    [Fact]
    public void Format_ReplacesSqlWithExistingSyntaxProblems_AndKeepsUndoHistory() => Sta.Run(() =>
    {
        const string sql = "SELECT c.customer_id, c.full_name, COUNT(o.order_id) AS total_orders " +
            "FROM customers c INNER JOIN orders o ON o.customer_id = c.customer_id " +
            "WHERE o.created_at >= :start_date AND o.total_amount > :min_amount " +
            "GROUP BY c.customer_id, c.full_name HAVING COUNT(o.order_id) >= 3 ORDER BY total_orders DESC ROWS 50;";
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var active = connections.Add(new FakeSession
        {
            Another = new FakeSession
            {
                Check = _ => new SqlProblem { Kind = SqlProblemKind.UnknownObject, Line = 1, Column = 1, Message = "Table unknown" },
            },
        });
        using var editor = new SqlEditorViewModel(connections, active, "employee.fdb", 1, new FakeDialogService())
        {
            CheckDelay = TimeSpan.Zero,
        };
        var view = new SqlEditorView { DataContext = editor };
        var textEditor = (SqlTextEditor)view.FindName("Editor");
        editor.Text = sql;
        editor.WhenChecked.GetAwaiter().GetResult();
        Assert.Single(textEditor.VisibleProblems);

        editor.FormatCommand.Execute(null);
        editor.WhenChecked.GetAwaiter().GetResult();

        Assert.NotEqual(sql, textEditor.Text);
        Assert.Equal(editor.Text, textEditor.Text);
        Assert.True(SqlFormatter.SameMeaning(sql, textEditor.Text));
        Assert.Single(textEditor.VisibleProblems);

        textEditor.Undo();
        Assert.Equal(sql, textEditor.Text);
        Assert.Equal(sql, editor.Text);
    });

    [Fact]
    public void Completion_OffersTheTabsDatabaseNames_AndCtrlSpacePutsASingleMatchInAtOnce() => Sta.Run(() =>
    {
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var session = new FakeSession
        {
            Outline = new SchemaOutline
            {
                Relations =
                [
                    new OutlineRelation
                    {
                        Name = "EMPLOYEE",
                        Columns =
                        [
                            new OutlineItem { Name = "FIRST_NAME", DataType = "VARCHAR(15)" },
                            new OutlineItem { Name = "LAST_NAME", DataType = "VARCHAR(20)" },
                        ],
                    },
                    new OutlineRelation { Name = "EMPLOYEE_PROJECT", Columns = [new OutlineItem { Name = "PROJ_ID", DataType = "CHAR(5)" }] },
                ],
                Routines = [],
                Packages = [],
            },
        };
        var active = connections.Add(session);
        var editor = new SqlEditorViewModel(connections, active, "employee.fdb", 1, new FakeDialogService());
        var view = new SqlEditorView { Width = 900, Height = 300, DataContext = editor };
        var textEditor = (SqlTextEditor)view.FindName("Editor");

        void Complete(string marked, bool explicitly)
        {
            var caret = marked.IndexOf('|', StringComparison.Ordinal);
            textEditor.Text = marked.Remove(caret, 1);
            textEditor.CaretOffset = caret;
            textEditor.ShowCompletionAsync(explicitly).GetAwaiter().GetResult();
        }

        Complete("select * from EMP|", explicitly: false);
        Assert.Equal(["EMPLOYEE", "EMPLOYEE_PROJECT"], textEditor.OfferedCompletions!.Select(i => i.Text));
        Assert.Equal("select * from EMP", textEditor.Text);

        Complete("select e.| from employee e", explicitly: false);
        Assert.Equal(["FIRST_NAME", "LAST_NAME"], textEditor.OfferedCompletions!.Select(i => i.Text));

        // Typing a name that is already complete opens nothing; Ctrl+Space on a single match puts it in.
        Complete("select * from EMPLOYEE_PROJECT|", explicitly: false);
        Assert.Null(textEditor.OfferedCompletions);
        Complete("select * from employee_p|", explicitly: true);
        Assert.Equal("select * from EMPLOYEE_PROJECT", textEditor.Text);

        Assert.Equal(1, session.OutlineCalls);
        Assert.Contains(textEditor.InputBindings.OfType<KeyBinding>(), b => b.Key == Key.Space && b.Modifiers == ModifierKeys.Control);

        // Without a connection there are only keywords.
        connections.Disconnect(active);
        Complete("select * from EMP|", explicitly: true);
        Assert.Null(textEditor.OfferedCompletions);
        Complete("sel|", explicitly: true);
        Assert.Equal("select", textEditor.Text);
        editor.Dispose();
    });

    [Theory]
    [MemberData(nameof(Theming.ControlGalleryTests.Themes), MemberType = typeof(Theming.ControlGalleryTests))]
    public void SearchPanel_AppliesThemeAndCornerRadiusWithoutErrors(FireStudio.App.Theming.AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var active = connections.Add(new FakeSession("C:/data/shop.fdb"));
        using var editor = new SqlEditorViewModel(connections, active, "shop.fdb", 1, new FakeDialogService());
        var sqlView = new SqlEditorView { Width = 800, Height = 300, DataContext = editor };
        var builder = new FireStudio.App.Features.QueryBuilder.QueryBuilderViewModel(connections, active, "shop.fdb", 1);
        var builderView = new FireStudio.App.Features.QueryBuilder.QueryBuilderView { Width = 800, Height = 300, DataContext = builder };

        var host = new StackPanel();
        host.Children.Add(sqlView);
        host.Children.Add(builderView);
        Theming.ControlGalleryTests.ApplyTheme(host.Resources, theme);

        host.Measure(new System.Windows.Size(800, 600));
        host.Arrange(new System.Windows.Rect(0, 0, 800, 600));
        host.UpdateLayout();

        var sqlText = (SqlTextEditor)sqlView.FindName("Editor");
        var previewText = (SqlTextEditor)builderView.FindName("SqlPreview");
        Assert.Equal(2d, sqlText.SearchPanel.MarkerCornerRadius);
        Assert.Equal(2d, previewText.SearchPanel.MarkerCornerRadius);
        Assert.NotNull(sqlText.SearchPanel.Template);
        Assert.NotNull(previewText.SearchPanel.Template);
        Assert.Empty(errors.Messages);
    });
    // Known bug #5: the results had no visible start or end. They now sit in a framed card, 12 px in from
    // the document's edges, below a splitter whose handle shows without hovering.
    [Theory]
    [MemberData(nameof(Theming.ControlGalleryTests.Themes), MemberType = typeof(Theming.ControlGalleryTests))]
    public void Results_SitInAFramedPane_BelowAVisibleGrip(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var session = new FakeSession
        {
            Query = (_, _) => new QueryResultData
            {
                Columns = [new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer }],
                Rows = [[1L], [2L]],
            },
        };
        using var editor = new SqlEditorViewModel(connections, connections.Add(new FakeSession { Another = session }), "employee.fdb", 1, new FakeDialogService());
        editor.Text = "select id from t";
        var view = new SqlEditorView { Width = 900, Height = 520, DataContext = editor };
        var host = new Border { Child = view };
        host.SetResourceReference(Border.BackgroundProperty, "Brush.Surface.Panel");
        host.SetResourceReference(TextElement.FontFamilyProperty, "Font.UI");
        host.SetResourceReference(TextElement.FontSizeProperty, "FontSize.Body");
        host.SetResourceReference(TextElement.ForegroundProperty, "Brush.Text.Primary");
        Theming.ControlGalleryTests.ApplyTheme(host.Resources, theme);

        void Layout()
        {
            host.Measure(new System.Windows.Size(view.Width, view.Height));
            host.Arrange(new System.Windows.Rect(0, 0, view.Width, view.Height));
            host.UpdateLayout();
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            host.UpdateLayout();
        }

        var pane = (Border)view.FindName("ResultsPane");
        var splitter = (GridSplitter)view.FindName("ResultsSplitter");
        var placeholder = (UIElement)view.FindName("ResultsPlaceholder");

        // Before anything has run the card says what it is for.
        Layout();
        Theming.PaneAssert.IsFramedCard(pane);
        Theming.PaneAssert.HasAVisibleGrip(splitter);
        Theming.PaneAssert.IsInside(pane, view, left: 12, right: 12, bottom: 12);
        Assert.Equal(Visibility.Visible, placeholder.Visibility);
        Theming.ControlGalleryTests.Save(host, $"{theme}-sql-results-empty.png");

        // After a run the rows replace it.
        editor.RunCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Layout();
        Assert.Equal(Visibility.Collapsed, placeholder.Visibility);
        Assert.Equal(2, ((DataGrid)view.FindName("Grid")).Items.Count);
        Theming.ControlGalleryTests.Save(host, $"{theme}-sql-results.png");

        // A failed run is not "nothing yet" either.
        session.QueryFailure = new CoreException("Table unknown", CoreErrorKind.Database);
        editor.RunCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Layout();
        Assert.Equal(Visibility.Collapsed, placeholder.Visibility);

        // In the smallest window the editor still has its minimum, and the card its own: it never leaves the view.
        view.Height = 330;
        Layout();
        Theming.PaneAssert.IsInside(pane, view, left: 12, right: 12, bottom: 12);
        Assert.True(pane.ActualHeight >= 96);

        Assert.Empty(errors.Messages);
    });

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void ScriptRun_RendersResultsTabsLogAndGutterMarks_WithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var session = new FakeSession
        {
            Query = (sql, _) => sql.Contains("bad", StringComparison.Ordinal)
                ? throw new CoreException("Table unknown: BAD", CoreErrorKind.Database, [335544580L], -204, "42S02")
                : new QueryResultData
                {
                    Columns = [new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer }],
                    Rows = [[1L]],
                },
        };
        using var editor = new SqlEditorViewModel(connections, connections.Add(new FakeSession { Another = session }), "employee.fdb", 1, new FakeDialogService());
        editor.ScriptMode = ScriptMode.EachStatement;
        editor.ScriptOnError = ScriptOnError.Continue;
        editor.Text = "select 1;\nselect * from bad;\nselect 2;";

        var view = new SqlEditorView { Width = 1000, Height = 700, DataContext = editor };
        var host = new Border { Child = view };
        host.SetResourceReference(Border.BackgroundProperty, "Brush.Surface.Panel");
        host.SetResourceReference(TextElement.FontFamilyProperty, "Font.UI");
        host.SetResourceReference(TextElement.FontSizeProperty, "FontSize.Body");
        host.SetResourceReference(TextElement.ForegroundProperty, "Brush.Text.Primary");
        ControlGalleryTests.ApplyTheme(host.Resources, theme);

        editor.RunScriptCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
        host.Measure(new Size(view.Width, view.Height));
        host.Arrange(new Rect(0, 0, view.Width, view.Height));
        host.UpdateLayout();

        var tabs = (TabControl)view.FindName("OutputTabsControl");
        var logGrid = (DataGrid)view.FindName("LogGrid");
        var textEditor = (SqlTextEditor)view.FindName("Editor");
        Assert.Equal(3, tabs.Items.Count); // Results 1, Results 2, Log
        Assert.True(editor.IsLogTabSelected); // Failed run auto-selects Log.
        Assert.Equal(3, logGrid.Items.Count);
        Assert.Equal(
            [(1, StatementMarkKind.Succeeded), (2, StatementMarkKind.Failed), (3, StatementMarkKind.Succeeded)],
            textEditor.VisibleStatementMarks);

        // Double-clicking the failed row in LogGrid jumps the caret to line 2.
        logGrid.SelectedIndex = 1;
        logGrid.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent });
        Assert.Equal(editor.Text.IndexOf("select * from bad", StringComparison.Ordinal), textEditor.CaretOffset);

        ControlGalleryTests.Save(host, $"{theme}-sql-script-log.png");
        Assert.Empty(errors.Messages);
    });

    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void PauseBanner_RendersAndAllowsEditAndRetry_WithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var session = new FakeSession
        {
            Query = (sql, _) => sql.Contains("bad", StringComparison.Ordinal)
                ? throw new CoreException("Table unknown: BAD", CoreErrorKind.Database, [335544580L], -204, "42S02")
                : new QueryResultData { Columns = [new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer }], Rows = [[1L]] },
        };
        using var editor = new SqlEditorViewModel(connections, connections.Add(new FakeSession { Another = session }), "employee.fdb", 1, new FakeDialogService());
        editor.ScriptMode = ScriptMode.EachStatement;
        editor.ScriptOnError = ScriptOnError.Pause;
        editor.Text = "select 1;\nselect * from bad;";

        var view = new SqlEditorView { Width = 1000, Height = 640, DataContext = editor };
        var host = new Border { Child = view };
        host.SetResourceReference(Border.BackgroundProperty, "Brush.Surface.Panel");
        host.SetResourceReference(TextElement.FontFamilyProperty, "Font.UI");
        host.SetResourceReference(TextElement.FontSizeProperty, "FontSize.Body");
        host.SetResourceReference(TextElement.ForegroundProperty, "Brush.Text.Primary");
        ControlGalleryTests.ApplyTheme(host.Resources, theme);

        void Flush()
        {
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            host.Measure(new Size(view.Width, view.Height));
            host.Arrange(new Rect(0, 0, view.Width, view.Height));
            host.UpdateLayout();
        }

        var run = editor.RunScriptCommand.ExecuteAsync(null);
        Flush();

        var banner = (Border)view.FindName("PauseBanner");
        var textEditor = (SqlTextEditor)view.FindName("Editor");
        Assert.True(editor.IsPaused);
        Assert.Equal(Visibility.Visible, banner.Visibility);
        Assert.False(textEditor.IsReadOnly);
        ControlGalleryTests.Save(host, $"{theme}-sql-script-pause.png");

        // Edit directly in the AvalonEdit document and click Retry.
        var badOffset = textEditor.Text.IndexOf("bad", StringComparison.Ordinal);
        textEditor.Document.Replace(badOffset, 3, "good");
        ((Button)view.FindName("RetryButton")).Command.Execute(null);
        run.GetAwaiter().GetResult();
        Flush();

        Assert.False(editor.IsPaused);
        Assert.Equal(Visibility.Collapsed, banner.Visibility);
        Assert.Equal(0, editor.LogErrorCount);
        Assert.Empty(errors.Messages);
    });

    [Fact]
    public void ScriptOptionsFlyout_AndScriptShortcuts_BindCleanly() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        using var editor = new SqlEditorViewModel(connections, connections.Add(new FakeSession()), "employee.fdb", 1, new FakeDialogService());
        var view = new SqlEditorView { DataContext = editor };
        view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

        ICommand? Bound(Key key, ModifierKeys modifiers) =>
            view.InputBindings.OfType<KeyBinding>().SingleOrDefault(b => b.Key == key && b.Modifiers == modifiers)?.Command;

        Assert.Same(editor.RunScriptCommand, Bound(Key.F5, ModifierKeys.None));
        Assert.Same(editor.RunFromCaretCommand, Bound(Key.F5, ModifierKeys.Shift));
        Assert.Same(editor.ContinueCommand, Bound(Key.F5, ModifierKeys.Control));

        var modeCombo = (ComboBox)view.FindName("ScriptModeCombo");
        var isolationCombo = (ComboBox)view.FindName("ScriptIsolationCombo");
        modeCombo.SelectedValue = ScriptMode.EachStatement;
        view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

        Assert.Equal(ScriptMode.EachStatement, editor.ScriptMode);
        Assert.False(isolationCombo.IsEnabled);
        Assert.Empty(errors.Messages);
    });

    [Fact]
    public void SymbolNavigation_F12AndContextMenu_ResolveAndRaiseEvents() => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var editor = new SqlTextEditor
        {
            Text = "select * from CUSTOMERS",
            CaretOffset = 16,
            CurrentOutline = () => new SchemaOutline
            {
                Relations = [new() { Name = "CUSTOMERS", IsView = false, IsSystem = false, Columns = [], PrimaryKey = [] }],
                Routines = [],
                Packages = [],
                ForeignKeys = [],
            },
        };

        SqlSymbolTarget? definitionTarget = null;
        SqlSymbolTarget? usagesTarget = null;
        editor.GoToDefinitionRequested += (_, target) => definitionTarget = target;
        editor.FindUsagesRequested += (_, target) => usagesTarget = target;

        var window = new Window { Content = editor, Width = 500, Height = 300, ShowActivated = false, Left = -10000, Top = -10000 };
        FireStudio.App.Tests.Theming.ControlGalleryTests.ApplyTheme(window.Resources, FireStudio.App.Theming.AppTheme.Merlot);
        window.Show();
        try
        {
            var source = PresentationSource.FromVisual(editor)!;
            editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.F12)
            {
                RoutedEvent = UIElement.PreviewKeyDownEvent,
            });
            editor.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

            Assert.NotNull(definitionTarget);
            Assert.Equal("CUSTOMERS", definitionTarget!.Name);
            Assert.Equal(DatabaseObjectType.Table, definitionTarget.Type);

            editor.ContextMenu!.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
            var findUsagesItem = Assert.Single(editor.ContextMenu.Items.OfType<MenuItem>(), m => m.InputGestureText == "Shift+F12");
            Assert.True(findUsagesItem.IsEnabled);
            findUsagesItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            editor.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

            Assert.NotNull(usagesTarget);
            Assert.Equal("CUSTOMERS", usagesTarget!.Name);
            Assert.Empty(errors.Messages);
        }
        finally
        {
            window.Close();
        }
    });
}
