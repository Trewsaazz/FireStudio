using System.IO;
using System.Windows;
using System.Windows.Controls;
using FireStudio.App.Connections;
using FireStudio.App.Features.Connect;
using FireStudio.App.Features.DatabaseProperties;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.Launcher;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.QueryBuilder;
using FireStudio.App.Features.SchemaCompare;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Features.TableData;
using FireStudio.App.Features.TableDataCompare;
using FireStudio.App.Features.Welcome;
using FireStudio.App.Tests.Features.QueryBuilder;
using FireStudio.App.Tests.Features.Welcome;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Snapshots;

// One test per screen and state: each builds the real view over fake data and renders it with
// Snapshot.Render (docs/snapshots.md). Run them alone with eng/snapshots.ps1. Motion is off, so
// every image shows a screen's settled state. MotionSettings.Current is process-wide, hence the
// collection shared with the other motion tests.
[Collection(nameof(MotionSettings))]
[Trait("Category", "Snapshots")]
public sealed class ScreenSnapshots : IDisposable
{
    private readonly TempSavedConnections _temp = new();
    private readonly string _settingsDirectory = Path.Combine(Path.GetTempPath(), $"firestudio-snapshot-settings-{Guid.NewGuid():N}");

    public void Dispose()
    {
        _temp.Dispose();
        if (Directory.Exists(_settingsDirectory))
            Directory.Delete(_settingsDirectory, recursive: true);
    }

    public static TheoryData<AppTheme> Themes => Snapshot.Themes();

    // Two tables picked, nothing compared yet: the screen as it first opens.
    [Theory]
    [MemberData(nameof(Themes))]
    public void TableDataCompare_BeforeCompare(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var motion = MotionSettings.Current.OverrideForTest(false);
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var active = connections.Add(PeopleDatabase());
        using var vm = new TableDataCompareViewModel(connections, 1, active, "PEOPLE");
        vm.Right.Table = "PEOPLE_COPY";

        var file = Snapshot.Render(new TableDataCompareView { DataContext = vm }, theme, "table-data-compare-before");

        Assert.True(File.Exists(file));
        Assert.Empty(errors.Messages);
    });

    // Comparison in flight: activity line, Cancel button in place of Compare, and progress guidance.
    [Theory]
    [MemberData(nameof(Themes))]
    public void TableDataCompare_Running(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var motion = MotionSettings.Current.OverrideForTest(false);
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var session = PeopleDatabase();
        var attachment = session.Another!;
        var originalQuery = attachment.TransactionQuery!;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        attachment.TransactionQuery = (sql, maxRows) =>
        {
            entered.TrySetResult();
            release.Task.Wait(TimeSpan.FromSeconds(10));
            return originalQuery(sql, maxRows);
        };

        var active = connections.Add(session);
        using var vm = new TableDataCompareViewModel(connections, 1, active, "PEOPLE");
        vm.Right.Table = "PEOPLE_COPY";
        vm.Preparing.GetAwaiter().GetResult();

        var comparing = vm.CompareCommand.ExecuteAsync(null);
        TableDataCompareView? view = null;
        try
        {
            Assert.True(entered.Task.Wait(TimeSpan.FromSeconds(10)));
            Assert.True(vm.IsComparing);

            view = new TableDataCompareView { DataContext = vm };
            var file = Snapshot.Render(view, theme, "table-data-compare-running");

            Assert.True(File.Exists(file));
            Assert.Empty(errors.Messages);
        }
        finally
        {
            if (view is not null)
                view.DataContext = null;
            vm.CancelCommand.Execute(null);
            release.TrySetResult();
            comparing.GetAwaiter().GetResult();
        }
    });

    // Compared, with changed, left-only and right-only rows and the first difference selected.
    [Theory]
    [MemberData(nameof(Themes))]
    public void TableDataCompare_Results(AppTheme theme) => RenderTableDataCompareResults(theme, AppDensity.Comfortable, "table-data-compare-results");

    [Theory]
    [MemberData(nameof(Themes))]
    public void TableDataCompare_Results_Compact(AppTheme theme) => RenderTableDataCompareResults(theme, AppDensity.Compact, "table-data-compare-results-compact");

    private static void RenderTableDataCompareResults(AppTheme theme, AppDensity density, string screen) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var motion = MotionSettings.Current.OverrideForTest(false);
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var active = connections.Add(PeopleDatabase());
        using var vm = new TableDataCompareViewModel(connections, 1, active, "PEOPLE");
        vm.Right.Table = "PEOPLE_COPY";
        vm.CompareCommand.ExecuteAsync(null).GetAwaiter().GetResult(); // The fake completes synchronously.
        Assert.NotEmpty(vm.Rows);
        vm.SelectedRow = vm.Rows[0];

        var file = Snapshot.Render(new TableDataCompareView { DataContext = vm }, theme, screen,
            configure: host => AppearanceSettings.ApplyDensity(host.Resources, density));

        Assert.True(File.Exists(file));
        Assert.Empty(errors.Messages);
    });

    // The welcome page with two saved connections, one of them marked production.
    [Theory]
    [MemberData(nameof(Themes))]
    public void WelcomePage(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var motion = MotionSettings.Current.OverrideForTest(false);
        _temp.Saved.Add(new SavedConnection { Name = "Employee", IsLocal = true, Database = "C:/data/employee.fdb" });
        _temp.Saved.Add(new SavedConnection { Name = "Orders", IsLocal = true, Database = "C:/data/orders.fdb", IsProduction = true });
        var vm = WelcomeFixtures.Create(_temp);

        var file = Snapshot.Render(new WelcomeView { DataContext = vm }, theme, "welcome");

        Assert.True(File.Exists(file));
        Assert.Empty(errors.Messages);
    });

    // SQL editor with a statement selected and its result grid populated.
    [Theory]
    [MemberData(nameof(Themes))]
    public void SqlEditor(AppTheme theme) => RenderSqlEditor(theme, AppDensity.Comfortable, "sql-editor");

    [Theory]
    [MemberData(nameof(Themes))]
    public void SqlEditor_Compact(AppTheme theme) => RenderSqlEditor(theme, AppDensity.Compact, "sql-editor-compact");

    private static void RenderSqlEditor(AppTheme theme, AppDensity density, string screen) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var motion = MotionSettings.Current.OverrideForTest(false);
        const string script = """
            -- Customers with open orders
            select c.id, c.name, count(o.id) as orders, cast(sum(o.total) as numeric(18, 2)) as total
            from customers c
            join orders o on o.customer_id = c.id
            where o.status = 'OPEN'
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
            """;
        var session = new FakeSession
        {
            Query = (_, _) => new QueryResultData
            {
                Columns =
                [
                    new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer },
                    new ResultColumn { Name = "NAME", TypeName = "VARCHAR(40)", Kind = ResultColumnKind.Text, IsNullable = true },
                    new ResultColumn { Name = "ORDERS", TypeName = "BIGINT", Kind = ResultColumnKind.Integer },
                    new ResultColumn { Name = "TOTAL", TypeName = "NUMERIC(18,2)", Kind = ResultColumnKind.Decimal },
                ],
                Rows =
                [
                    [1L, "Ana Torres", 3L, 1240.50m],
                    [2L, "Bruno Díaz", 1L, 99.90m],
                    [3L, null, 7L, 18320.00m],
                    [4L, "Clara Lindqvist", 2L, 450.00m],
                ],
            },
        };
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var main = new FakeSession("C:/data/employee.fdb") { Another = session };
        using var vm = new SqlEditorViewModel(connections, connections.Add(main), "employee.fdb", 1, new FakeDialogService());
        vm.Text = script;
        var selectStart = script.IndexOf("select c.id", StringComparison.Ordinal);
        var selectEnd = script.IndexOf("group by c.id, c.name;", StringComparison.Ordinal) + "group by c.id, c.name;".Length;
        vm.CaretOffset = selectStart;
        vm.RunCommand.ExecuteAsync(null).GetAwaiter().GetResult();

        var view = new SqlEditorView();
        var file = Snapshot.Render(view, theme, screen, configure: host =>
        {
            AppearanceSettings.ApplyDensity(host.Resources, density);
            view.DataContext = vm;
            ((SqlTextEditor)view.FindName("Editor")).Select(selectStart, selectEnd - selectStart);
        });

        Assert.True(File.Exists(file));
        Assert.Empty(errors.Messages);
    });

    // Table data grid with modified, deleted and added staged rows, NULLs and a BLOB chip.
    [Theory]
    [MemberData(nameof(Themes))]
    public void TableData(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var motion = MotionSettings.Current.OverrideForTest(false);
        var session = new FakeSession
        {
            Query = (_, _) => new QueryResultData
            {
                Columns =
                [
                    new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer },
                    new ResultColumn { Name = "NAME", TypeName = "VARCHAR(40)", Kind = ResultColumnKind.Text, IsNullable = true },
                    new ResultColumn { Name = "SALARY", TypeName = "NUMERIC(10,2)", Kind = ResultColumnKind.Decimal, IsNullable = true },
                    new ResultColumn { Name = "HIRED", TypeName = "DATE", Kind = ResultColumnKind.Date, IsNullable = true },
                    new ResultColumn { Name = "NOTES", TypeName = "VARCHAR(80)", Kind = ResultColumnKind.Text, IsNullable = true },
                    new ResultColumn { Name = "PHOTO", TypeName = "BLOB SUB_TYPE BINARY", Kind = ResultColumnKind.Binary, IsNullable = true },
                ],
                Rows =
                [
                    [1L, "Robert Nelson", 105900.00m, new DateOnly(1988, 12, 28), "Founder", new byte[12_288]],
                    [2L, "Bruce Young", 97500.00m, new DateOnly(1988, 12, 28), null, null],
                    [4L, "Kim Lambert", 102750.00m, new DateOnly(1989, 2, 6), "", null],
                    [5L, "Leslie Johnson", 64635.00m, new DateOnly(1989, 4, 5), null, new byte[900]],
                    [8L, "Phil Forest", 75060.00m, new DateOnly(1989, 4, 17), "Remote", null],
                ],
                Truncated = false,
            },
        };
        session.PrimaryKeys["EMPLOYEE"] = ["ID"];
        var table = new TableDataViewModel(new ActiveConnection(session, null), "employee.fdb", "EMPLOYEE", new FakeDialogService());
        table.LoadAsync().GetAwaiter().GetResult();
        table.Rows[1][1] = "Bruce W. Young";
        table.DeleteRowsCommand.Execute(new List<TableRow> { table.Rows[3] });
        table.AddNewRowCommand.Execute(null);
        table.Rows[^1][0] = 9L;
        table.Rows[^1][1] = "New hire";

        var view = new TableDataView();
        var file = Snapshot.Render(view, theme, "table-data", configure: host =>
        {
            var grid = (DataGrid)view.FindName("Grid");
            grid.RowStyle = RebaseStyle(grid.RowStyle, (Style)host.FindResource(typeof(DataGridRow)));
            view.DataContext = table;
        });

        Assert.True(File.Exists(file));
        Assert.Empty(errors.Messages);
    });

    // Explorer tree with a connected database expanded to its tables.
    [Theory]
    [MemberData(nameof(Themes))]
    public void Explorer(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var motion = MotionSettings.Current.OverrideForTest(false);
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var explorer = new ExplorerViewModel(connections, _temp.Saved,
            TestData.Coordinator(new FakeDialogService(), connections, _temp.Saved));
        var session = new FakeSession("C:/data/employee.fdb")
            .WithObjects(DatabaseObjectType.Table, "COUNTRY", "CUSTOMER", "DEPARTMENT", "EMPLOYEE", "PROJECT", "SALES")
            .WithObjects(DatabaseObjectType.View, "PHONE_LIST")
            .WithObjects(DatabaseObjectType.Procedure, "ADD_EMP_PROJ")
            .WithObjects(DatabaseObjectType.Trigger, "SET_EMP_NO")
            .WithObjects(DatabaseObjectType.Generator, "EMP_NO_GEN")
            .WithObjects(DatabaseObjectType.Index, "NAMEX");
        connections.Add(session);
        var database = Assert.Single(explorer.Databases);
        database.IsExpanded = true;
        foreach (var folder in database.Children.OfType<ObjectFolderNode>()
                     .Where(f => f.Type == DatabaseObjectType.Table))
        {
            folder.IsExpanded = true;
        }

        var view = new ExplorerView { DataContext = explorer };
        var file = Snapshot.Render(view, theme, "explorer", new Size(320, 720), configure: host =>
        {
            var tree = (TreeView)view.FindName("Tree");
            tree.ItemContainerStyle = RebaseStyle(tree.ItemContainerStyle, (Style)host.FindResource(typeof(TreeViewItem)));
        });

        Assert.True(File.Exists(file));
        Assert.Empty(errors.Messages);
    });

    // Table object editor with columns, constraints, selected column details and DDL preview.
    [Theory]
    [MemberData(nameof(Themes))]
    public void ObjectEditor_Table(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var motion = MotionSettings.Current.OverrideForTest(false);
        var session = new FakeSession().WithObjects(DatabaseObjectType.Table, "COUNTRY", "CUSTOMER");
        session.Definitions["CUSTOMER"] = new TableDefinition
        {
            Name = "CUSTOMER",
            Description = "Customers and billing regions",
            PrimaryKeyName = "PK_CUSTOMER",
            PrimaryKey = ["CUST_NO"],
            Columns =
            [
                new FireStudio.Bridge.ColumnDefinition { Name = "CUST_NO", DataType = "INTEGER", NotNull = true },
                new FireStudio.Bridge.ColumnDefinition
                {
                    Name = "CUSTOMER", DataType = "VARCHAR(25)", NotNull = true, Collation = "UNICODE_CI", Description = "Who buys",
                },
                new FireStudio.Bridge.ColumnDefinition { Name = "COUNTRY", DataType = "VARCHAR(15)", Domain = "COUNTRYNAME" },
                new FireStudio.Bridge.ColumnDefinition { Name = "ON_HOLD", DataType = "CHAR(1)", DefaultValue = "NULL" },
                new FireStudio.Bridge.ColumnDefinition { Name = "LABEL", DataType = "VARCHAR(60)", ComputedBy = "customer || ' (' || country || ')'" },
            ],
            Checks = [new CheckConstraint { Name = "INTEG_61", Condition = "on_hold is null or on_hold = '*'" }],
            UniqueKeys = [new UniqueConstraint { Name = "UQ_CUSTOMER", Columns = ["CUSTOMER", "COUNTRY"] }],
            ForeignKeys =
            [
                new ForeignKeyConstraint
                {
                    Name = "INTEG_60", Columns = ["COUNTRY"], ReferencedTable = "COUNTRY", ReferencedColumns = ["COUNTRY"],
                    OnUpdate = "CASCADE", OnDelete = "NO ACTION",
                },
            ],
        };
        var editor = new TableEditorViewModel(new ActiveConnection(session, null), "employee.fdb", "CUSTOMER");
        editor.LoadAsync().GetAwaiter().GetResult();
        editor.AddColumnCommand.Execute(null);
        editor.Columns[^1].Name = "phone_no";
        editor.Columns[^1].DataType = "varchar(20)";
        editor.Columns[^1].Description = "With the country code";
        editor.SelectedColumn = editor.Columns[1];

        var file = Snapshot.Render(new ObjectEditorView { DataContext = editor }, theme, "object-editor-table", new Size(1280, 960));

        Assert.True(File.Exists(file));
        Assert.Empty(errors.Messages);
    });

    // Schema compare with added, modified and removed objects and the first difference selected.
    [Theory]
    [MemberData(nameof(Themes))]
    public void SchemaCompare(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var motion = MotionSettings.Current.OverrideForTest(false);
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var srcSession = new FakeSession("C:/data/source.fdb")
            .WithObjects(DatabaseObjectType.Generator, "SEQ_INVOICE")
            .WithObjects(DatabaseObjectType.Table, "CUSTOMER");
        srcSession.Definitions["SEQ_INVOICE"] = new GeneratorDefinition
        {
            Name = "SEQ_INVOICE", InitialValue = 1000, Increment = 1, Description = "Invoice numbering",
        };
        srcSession.Definitions["CUSTOMER"] = new TableDefinition
        {
            Name = "CUSTOMER",
            PrimaryKeyName = "PK_CUSTOMER",
            PrimaryKey = ["CUST_NO"],
            Columns =
            [
                new FireStudio.Bridge.ColumnDefinition { Name = "CUST_NO", DataType = "INTEGER", NotNull = true },
                new FireStudio.Bridge.ColumnDefinition { Name = "CUSTOMER", DataType = "VARCHAR(40)", NotNull = true },
                new FireStudio.Bridge.ColumnDefinition { Name = "VAT_ID", DataType = "VARCHAR(20)" },
            ],
        };

        var tgtSession = new FakeSession("C:/data/target.fdb")
            .WithObjects(DatabaseObjectType.Table, "CUSTOMER")
            .WithObjects(DatabaseObjectType.View, "V_LEGACY_SALES");
        tgtSession.Definitions["CUSTOMER"] = new TableDefinition
        {
            Name = "CUSTOMER",
            PrimaryKeyName = "PK_CUSTOMER",
            PrimaryKey = ["CUST_NO"],
            Columns =
            [
                new FireStudio.Bridge.ColumnDefinition { Name = "CUST_NO", DataType = "INTEGER", NotNull = true },
                new FireStudio.Bridge.ColumnDefinition { Name = "CUSTOMER", DataType = "VARCHAR(40)", NotNull = true },
            ],
        };
        tgtSession.Definitions["V_LEGACY_SALES"] = new ViewDefinition
        {
            Name = "V_LEGACY_SALES", Columns = ["CUST_NO"], Source = "SELECT cust_no FROM customer",
        };

        var src = connections.Add(new FakeSession(srcSession.Settings.Database) { Another = srcSession });
        var tgt = connections.Add(new FakeSession(tgtSession.Settings.Database) { Another = tgtSession });
        using var vm = new DatabaseCompareViewModel(connections, new FakeDialogService(), 1, src, tgt);
        vm.CompareCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Assert.NotEmpty(vm.FilteredItems);
        vm.SelectedItem = vm.FilteredItems[0];

        var file = Snapshot.Render(new DatabaseCompareView { DataContext = vm }, theme, "schema-compare");

        Assert.True(File.Exists(file));
        Assert.Empty(errors.Messages);
    });

    // Query builder with two joined tables, aggregate, alias, criterion and sort.
    [Theory]
    [MemberData(nameof(Themes))]
    public void QueryBuilder(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var motion = MotionSettings.Current.OverrideForTest(false);
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var connection = connections.Add(new FakeSession("C:/data/shop.fdb")
        {
            Outline = new SchemaOutline
            {
                Relations = [QueryModelTests.Customers, QueryModelTests.Orders, QueryModelTests.Lines,
                    QueryModelTests.Relation("CUSTOMER_TOTALS", ["CUSTOMER_ID", "TOTAL"], view: true)],
                Routines = [],
                Packages = [],
                ForeignKeys = QueryModelTests.Keys,
            },
        });
        var builder = new QueryBuilderViewModel(connections, connection, "shop.fdb", 1);
        builder.LoadTablesAsync().GetAwaiter().GetResult();
        var customers = builder.AddTableAsync("CUSTOMERS", 24, 24).GetAwaiter().GetResult()!;
        var orders = builder.AddTableAsync("ORDERS", 340, 80).GetAwaiter().GetResult()!;
        builder.Model.SetKind(builder.Model.Joins[0], QueryJoinKind.Left);
        customers.Column("NAME")!.IsSelected = true;
        orders.Column("AMOUNT")!.IsSelected = true;
        builder.Model.Columns[1].Aggregate = QueryAggregate.Sum;
        builder.Model.Columns[1].OutputName = "total";
        builder.Model.Columns[0].Criteria = "like 'A%'";
        builder.Model.Columns[0].Sort = QuerySort.Ascending;

        var file = Snapshot.Render(new QueryBuilderView { DataContext = builder }, theme, "query-builder");

        Assert.True(File.Exists(file));
        Assert.Empty(errors.Messages);
    });

    // Preferences dialog content showing the Appearance page and theme swatches.
    [Theory]
    [MemberData(nameof(Themes))]
    public void PreferencesDialog(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var motion = MotionSettings.Current.OverrideForTest(false);
        var store = new SettingsStore(Path.Combine(_settingsDirectory, "settings.json"), NullLogger<SettingsStore>.Instance);
        store.Update(settings => settings with { Theme = theme });
        var vm = new PreferencesViewModel(store, new FireStudio.App.Features.Preferences.LicensePageViewModel(
            new FireStudio.App.Tests.Licensing.FakeLicense(new FireStudio.App.Licensing.LicenseStatus(FireStudio.App.Licensing.LicenseState.Trial)), TimeProvider.System));
        var dialog = new PreferencesDialog(vm);
        FrameworkElement content = null!;

        var file = Snapshot.Render(content = DetachDialogContent(dialog, vm), theme, "preferences-dialog", new Size(720, 520),
            host => RebaseDialogResources(dialog, content, host));

        var picker = Assert.IsType<ListBox>(dialog.FindName("ThemeTiles"));
        Assert.Equal(theme, Assert.IsType<ThemeChoice>(picker.SelectedItem).Value);
        Assert.True(File.Exists(file));
        Assert.Empty(errors.Messages);
    });

    // Connect dialog content populated with a server connection ready to save.
    [Theory]
    [MemberData(nameof(Themes))]
    public void ConnectDialog(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var motion = MotionSettings.Current.OverrideForTest(false);
        var vm = new ConnectDialogViewModel(new FakeConnector(), new FakeProtector())
        {
            Host = "db.internal",
            Port = 3050,
            Database = "/var/lib/firebird/employee.fdb",
            User = "SYSDBA",
            SaveConnection = true,
            ConnectionName = "Staging Employee",
        };
        var dialog = new ConnectDialog(vm);
        FrameworkElement content = null!;

        var file = Snapshot.Render(content = DetachDialogContent(dialog, vm), theme, "connect-dialog", new Size(480, 520),
            host => RebaseDialogResources(dialog, content, host));

        Assert.True(File.Exists(file));
        Assert.Empty(errors.Messages);
    });

    // Dependencies panel showing Uses and Used by entries for a table.
    [Theory]
    [MemberData(nameof(Themes))]
    public void Dependencies(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var motion = MotionSettings.Current.OverrideForTest(false);
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var session = new FakeSession();
        var connection = connections.Add(session);
        session.Dependencies[(DatabaseObjectType.Table, "ORDERS")] = new DependencyList
        {
            Uses =
            [
                DepInfo(DatabaseObjectType.Table, "COUNTRY", DependencyKind.ForeignKey, "FK_ORDERS_COUNTRY", parts: ["CODE"]),
                DepInfo(DatabaseObjectType.Domain, "D_MONEY", DependencyKind.Column, "AMOUNT"),
                DepInfo(DatabaseObjectType.Generator, "SEQ_ORDERS", DependencyKind.CheckConstraint, "CHK_ID"),
                DepInfo(DatabaseObjectType.Function, "F_TAX", DependencyKind.ComputedColumn, "TAX"),
            ],
            UsedBy =
            [
                DepInfo(DatabaseObjectType.View, "V_ORDERS", DependencyKind.Reference, parts: ["AMOUNT", "ID"]),
                DepInfo(DatabaseObjectType.Trigger, "ORDERS_BI", DependencyKind.Trigger, parent: "ORDERS"),
                DepInfo(DatabaseObjectType.Index, "IX_ORDERS_EXPR", DependencyKind.Index, parent: "ORDERS", parts: ["AMOUNT"]),
                DepInfo(DatabaseObjectType.Procedure, "P_TOTAL", DependencyKind.Reference, parts: ["AMOUNT"]),
                DepInfo(DatabaseObjectType.Package, "PK_UTIL", DependencyKind.Reference, parts: ["F_COUNT"]),
            ],
        };
        var panel = new DependenciesViewModel(connections);
        panel.ShowAsync(new DependencySubject(connection, "employee.fdb", DatabaseObjectType.Table, "ORDERS", string.Empty))
            .GetAwaiter().GetResult();

        var file = Snapshot.Render(new DependenciesView { DataContext = panel }, theme, "dependencies", new Size(960, 320));

        Assert.True(File.Exists(file));
        Assert.Empty(errors.Messages);
    });

    // Database properties document with description and secondary file.
    [Theory]
    [MemberData(nameof(Themes))]
    public void DatabaseProperties(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var motion = MotionSettings.Current.OverrideForTest(false);
        var session = new FakeSession();
        session.Properties.Description = "Orders, customers and stock of the main warehouse";
        session.Properties.SecondaryFiles = [new SecondaryFileInfo { Name = @"C:\DATA\EMPLOYEE.FD2", StartPage = 50000 }];
        var properties = new DatabasePropertiesViewModel(new ActiveConnection(session, null), "employee.fdb");
        properties.LoadAsync().GetAwaiter().GetResult();

        var file = Snapshot.Render(new DatabasePropertiesView { DataContext = properties }, theme, "database-properties", new Size(1000, 900));

        Assert.True(File.Exists(file));
        Assert.Empty(errors.Messages);
    });

    private static DependencyInfo DepInfo(
        DatabaseObjectType type, string name, DependencyKind kind, string via = "", string parent = "", string[]? parts = null) => new()
    {
        Type = type, Name = name, Parent = parent, Kind = kind, Via = via, Parts = parts ?? [],
    };

    private static Style RebaseStyle(Style source, Style newBase)
    {
        var rebased = new Style(source.TargetType, newBase);
        foreach (var setter in source.Setters)
            rebased.Setters.Add(setter);
        foreach (var trigger in source.Triggers)
            rebased.Triggers.Add(trigger);
        return rebased;
    }

    private static FrameworkElement DetachDialogContent(Window dialog, object dataContext)
    {
        var content = (FrameworkElement)dialog.Content;
        var scope = System.Windows.NameScope.GetNameScope(dialog);
        dialog.Content = null;
        if (scope is not null)
            System.Windows.NameScope.SetNameScope(content, scope);
        content.DataContext = dataContext;
        return content;
    }

    private static void RebaseDialogResources(Window dialog, FrameworkElement content, Border host)
    {
        foreach (var key in dialog.Resources.Keys)
        {
            var value = dialog.Resources[key];
            if (value is Style style && style.TargetType is { } targetType && host.TryFindResource(targetType) is Style themeBase)
                content.Resources[key] = RebaseStyle(style, themeBase);
            else
                content.Resources[key] = value;
        }
    }

    // employee.fdb with PEOPLE and a drifted copy, PEOPLE_COPY: one row changed in each of two
    // places, one only on the left, one only on the right, the rest identical.
    private static FakeSession PeopleDatabase()
    {
        var columns = new ResultColumn[]
        {
            new() { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer },
            new() { Name = "FULL_NAME", TypeName = "VARCHAR(40)", Kind = ResultColumnKind.Text },
            new() { Name = "DEPARTMENT", TypeName = "VARCHAR(30)", Kind = ResultColumnKind.Text },
        };
        object?[][] left =
        [
            [1L, "Robert Nelson", "Founder"],
            [2L, "Bruce Young", "Engineering"],
            [4L, "Kim Lambert", "Sales"],
            [5L, "Leslie Johnson", "Marketing"],
            [8L, "Phil Forest", "Engineering"],
            [9L, "K. J. Weston", "Sales"],
        ];
        object?[][] right =
        [
            [1L, "Robert Nelson", "Founder"],
            [2L, "Bruce Young", "Research"],
            [4L, "Kim Lambert", "Sales"],
            [8L, "Phil Forest", "Engineering"],
            [9L, "Kj Weston", "Sales"],
            [11L, "Mary Page", "Finance"],
        ];

        var attachment = new FakeSession("C:/data/employee.fdb").WithObjects(DatabaseObjectType.Table, "PEOPLE", "PEOPLE_COPY");
        foreach (var table in new[] { "PEOPLE", "PEOPLE_COPY" })
        {
            attachment.Definitions[table] = new TableDefinition
            {
                Name = table,
                Columns = columns.Select(column => new FireStudio.Bridge.ColumnDefinition { Name = column.Name, DataType = column.TypeName }).ToList(),
                PrimaryKey = ["ID"],
            };
        }
        attachment.Query = (_, _) => new QueryResultData { Columns = columns, Rows = [] };
        attachment.TransactionQuery = (sql, _) => new QueryResultData
        {
            Columns = columns,
            Rows = sql.Contains("where", StringComparison.Ordinal) ? []
                : sql.Contains("\"PEOPLE\"", StringComparison.Ordinal) ? left : right,
        };
        return new FakeSession("C:/data/employee.fdb") { Another = attachment };
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void Launcher_Default(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var motion = MotionSettings.Current.OverrideForTest(false);
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var prod = new SavedConnection
        {
            Id = Guid.NewGuid(),
            Name = "Production Orders",
            Host = "db.internal",
            Database = "/var/lib/firebird/orders.fdb",
            IsLocal = false,
            IsProduction = true,
        };
        _temp.Saved.Add(prod);
        var recent = _temp.CreateRecent(connections);
        recent.Items.Add(new RecentConnection
        {
            Name = prod.Name,
            Host = prod.Host,
            Database = prod.Database,
            IsLocal = false,
            SavedConnectionId = prod.Id,
            LastUsed = DateTimeOffset.UtcNow.AddMinutes(-12),
        });
        recent.Items.Add(new RecentConnection
        {
            Name = "Employee",
            Database = "C:/data/employee.fdb",
            IsLocal = true,
            LastUsed = DateTimeOffset.UtcNow.AddHours(-3),
        });

        var vm = new LauncherViewModel("0.1.0", recent, _temp.Saved, _temp.License(), TimeProvider.System);
        var window = new LauncherWindow(vm);
        var root = (Border)window.Content;
        window.Content = null;
        root.DataContext = vm;

        var file = Snapshot.Render(root, theme, "launcher", new Size(720, 460));

        Assert.True(File.Exists(file));
        Assert.Empty(errors.Messages);
    });

    [Theory]
    [MemberData(nameof(Themes))]
    public void MainWindow_EmptyWorkspace(AppTheme theme) => RenderMainWindow(theme, AppDensity.Comfortable, "main-window");

    [Theory]
    [MemberData(nameof(Themes))]
    public void MainWindow_EmptyWorkspace_Compact(AppTheme theme) => RenderMainWindow(theme, AppDensity.Compact, "main-window-compact");

    private static void RenderMainWindow(AppTheme theme, AppDensity density, string screen) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var motion = MotionSettings.Current.OverrideForTest(false);

        using var harness = new Shell.MainWindowTests.Harness(theme, includePaneTemplates: true);
        AppearanceSettings.ApplyDensity(harness.Window.Resources, density);
        harness.Shell.Recent.Items.Add(new RecentConnection
        {
            Name = "Employee",
            Database = "C:/data/employee.fdb",
            IsLocal = true,
            LastUsed = DateTimeOffset.UtcNow.AddHours(-1),
        });

        var file = Snapshot.RenderWindow(harness.Window, theme, screen);

        Assert.True(File.Exists(file));
        Assert.Empty(errors.Messages);
    });
}
