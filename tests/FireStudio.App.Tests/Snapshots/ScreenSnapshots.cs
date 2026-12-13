using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.TableDataCompare;
using FireStudio.App.Features.Welcome;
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

    public void Dispose() => _temp.Dispose();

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

    // Compared, with changed, left-only and right-only rows and the first difference selected.
    [Theory]
    [MemberData(nameof(Themes))]
    public void TableDataCompare_Results(AppTheme theme) => Sta.Run(() =>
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

        var file = Snapshot.Render(new TableDataCompareView { DataContext = vm }, theme, "table-data-compare-results");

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
}
