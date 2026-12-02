using FireStudio.App.Connections;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.Dependencies;

public sealed class DependenciesViewModelTests
{
    private readonly ConnectionManager _connections = new(NullLogger<ConnectionManager>.Instance);
    private readonly FakeSession _session = new();
    private readonly ActiveConnection _connection;
    private readonly DependenciesViewModel _panel;

    public DependenciesViewModelTests()
    {
        _connection = _connections.Add(_session);
        _panel = new DependenciesViewModel(_connections);

        // ORDERS uses COUNTRY through a foreign key and the domain D_MONEY for a column; the view
        // V_ORDERS and the trigger ORDERS_BI use it.
        _session.Dependencies[(DatabaseObjectType.Table, "ORDERS")] = new DependencyList
        {
            Uses =
            [
                Info(DatabaseObjectType.Table, "COUNTRY", kind: DependencyKind.ForeignKey, via: "FK_ORDERS_COUNTRY", parts: ["CODE"]),
                Info(DatabaseObjectType.Domain, "D_MONEY", kind: DependencyKind.Column, via: "AMOUNT"),
            ],
            UsedBy =
            [
                Info(DatabaseObjectType.View, "V_ORDERS", parts: ["AMOUNT", "ID"]),
                Info(DatabaseObjectType.Trigger, "ORDERS_BI", parent: "ORDERS", kind: DependencyKind.Trigger),
            ],
        };
        _session.Dependencies[(DatabaseObjectType.View, "V_ORDERS")] = new DependencyList
        {
            Uses = [Info(DatabaseObjectType.Table, "ORDERS", parts: ["AMOUNT", "ID"])],
            UsedBy = [],
        };
    }

    private static DependencyInfo Info(
        DatabaseObjectType type, string name, string parent = "", DependencyKind kind = DependencyKind.Reference,
        string via = "", string[]? parts = null) => new()
    {
        Type = type, Name = name, Parent = parent, Kind = kind, Via = via, Parts = parts ?? [],
    };

    private DependencySubject Subject(DatabaseObjectType type, string name, string parent = "") =>
        new(_connection, "employee.fdb", type, name, parent);

    [Fact]
    public void Initially_ShowsNothing()
    {
        Assert.False(_panel.HasSubject);
        Assert.False(_panel.ShowsLists);
        Assert.Empty(_panel.Uses);
        Assert.Empty(_panel.UsedBy);
    }

    [Fact]
    public async Task Show_ListsBothDirectionsWithHowEachDepends()
    {
        await _panel.ShowAsync(Subject(DatabaseObjectType.Table, "ORDERS"));

        Assert.Equal("ORDERS", _panel.Header);
        Assert.Equal("Table · employee.fdb", _panel.Caption);
        Assert.Equal("Uses (2)", _panel.UsesTitle);
        Assert.Equal("Used by (2)", _panel.UsedByTitle);
        Assert.Equal(new[] { "COUNTRY", "D_MONEY" }, _panel.Uses.Select(r => r.DisplayName));
        Assert.Equal(new[] { "foreign key FK_ORDERS_COUNTRY (CODE)", "column AMOUNT" }, _panel.Uses.Select(r => r.Detail));
        Assert.Equal(new[] { "V_ORDERS", "ORDERS_BI (ORDERS)" }, _panel.UsedBy.Select(r => r.DisplayName));
        Assert.Equal(new[] { "uses AMOUNT, ID", "trigger on it" }, _panel.UsedBy.Select(r => r.Detail));
        Assert.False(_panel.UsesNothing);
        Assert.False(_panel.IsLoading);
    }

    [Fact]
    public async Task AnObjectNothingUses_SaysSo()
    {
        await _panel.ShowAsync(Subject(DatabaseObjectType.View, "V_ORDERS"));

        Assert.False(_panel.UsesNothing);
        Assert.True(_panel.UsedByNothing);
        Assert.Equal("Used by (0)", _panel.UsedByTitle);
    }

    [Fact]
    public async Task Open_ShowsTheEntryAndBackReturns()
    {
        await _panel.ShowAsync(Subject(DatabaseObjectType.Table, "ORDERS"));
        Assert.False(_panel.CanGoBack);
        Assert.False(_panel.GoBackCommand.CanExecute(null));

        await _panel.OpenCommand.ExecuteAsync(_panel.UsedBy[0]);

        Assert.Equal("V_ORDERS", _panel.Subject?.Name);
        Assert.Equal(DatabaseObjectType.View, _panel.Subject?.Type);
        Assert.Equal("ORDERS", Assert.Single(_panel.Uses).Name);
        Assert.True(_panel.GoBackCommand.CanExecute(null));

        await _panel.GoBackCommand.ExecuteAsync(null);

        Assert.Equal("ORDERS", _panel.Subject?.Name);
        Assert.Equal(2, _panel.UsedBy.Count);
        Assert.False(_panel.CanGoBack);
    }

    [Fact]
    public async Task ShowingAnotherObject_StartsANewHistory()
    {
        await _panel.ShowAsync(Subject(DatabaseObjectType.Table, "ORDERS"));
        await _panel.OpenCommand.ExecuteAsync(_panel.UsedBy[0]);

        await _panel.ShowAsync(Subject(DatabaseObjectType.Table, "COUNTRY"));

        Assert.False(_panel.CanGoBack);
    }

    [Fact]
    public async Task Refresh_ReadsTheObjectAgain()
    {
        await _panel.ShowAsync(Subject(DatabaseObjectType.Table, "ORDERS"));
        _session.Dependencies[(DatabaseObjectType.Table, "ORDERS")] = new DependencyList { Uses = [], UsedBy = [] };

        await _panel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(2, _session.DependencyCalls);
        Assert.True(_panel.UsesNothing);
        Assert.True(_panel.UsedByNothing);
    }

    [Fact]
    public async Task AFailedRead_ShowsTheError()
    {
        _session.DependencyFailure = new CoreException("connection lost", CoreErrorKind.Connection);

        await _panel.ShowAsync(Subject(DatabaseObjectType.Table, "ORDERS"));

        Assert.Equal("connection lost", _panel.ErrorMessage);
        Assert.False(_panel.ShowsLists);
        Assert.False(_panel.IsLoading);
    }

    [Fact]
    public async Task ASlowReadOvertakenByANewerOne_IsIgnored()
    {
        var gate = new TaskCompletionSource();
        _session.DependencyGate = gate;
        var slow = _panel.ShowAsync(Subject(DatabaseObjectType.Table, "ORDERS"));
        var fast = _panel.ShowAsync(Subject(DatabaseObjectType.View, "V_ORDERS"));
        Assert.True(_panel.IsLoading);

        gate.SetResult();
        await Task.WhenAll(slow, fast);

        Assert.Equal("V_ORDERS", _panel.Subject?.Name);
        Assert.Equal("ORDERS", Assert.Single(_panel.Uses).Name);
        Assert.Empty(_panel.UsedBy);
    }

    [Fact]
    public async Task Follow_WaitsWhileHiddenAndShowsOnceOpened()
    {
        _panel.IsVisible = false;

        await _panel.FollowAsync(Subject(DatabaseObjectType.Table, "ORDERS"));
        Assert.Equal(0, _session.DependencyCalls);
        Assert.False(_panel.HasSubject);

        _panel.Show();

        Assert.Equal(1, _session.DependencyCalls);
        Assert.Equal("ORDERS", _panel.Subject?.Name);
    }

    [Fact]
    public async Task Follow_TheObjectAlreadyShown_DoesNotReadItAgain()
    {
        await _panel.FollowAsync(Subject(DatabaseObjectType.Table, "ORDERS"));
        await _panel.FollowAsync(Subject(DatabaseObjectType.Table, "ORDERS"));

        Assert.Equal(1, _session.DependencyCalls);
    }

    [Fact]
    public async Task DisconnectingTheDatabase_ClearsThePanel()
    {
        await _panel.ShowAsync(Subject(DatabaseObjectType.Table, "ORDERS"));
        await _panel.OpenCommand.ExecuteAsync(_panel.UsedBy[0]);

        _connections.Disconnect(_connection);

        Assert.False(_panel.HasSubject);
        Assert.Empty(_panel.Uses);
        Assert.False(_panel.CanGoBack);
    }

    [Theory]
    [InlineData(DependencyKind.Reference, DatabaseObjectType.Procedure, "", "", false, "")]
    [InlineData(DependencyKind.Reference, DatabaseObjectType.Package, "", "F_COUNT", false, "calls F_COUNT")]
    [InlineData(DependencyKind.ForeignKey, DatabaseObjectType.Table, "FK_A", "", true, "foreign key FK_A")]
    [InlineData(DependencyKind.CheckConstraint, DatabaseObjectType.Table, "CHK_AMOUNT", "AMOUNT", true, "check constraint CHK_AMOUNT · uses AMOUNT")]
    [InlineData(DependencyKind.ComputedColumn, DatabaseObjectType.Table, "TOTAL", "", true, "computed column TOTAL")]
    [InlineData(DependencyKind.Trigger, DatabaseObjectType.Table, "", "", false, "its table")]
    [InlineData(DependencyKind.Index, DatabaseObjectType.Index, "", "CODE", true, "index on it · uses CODE")]
    public void Describe_SaysHowItDepends(DependencyKind kind, DatabaseObjectType type, string via, string part, bool usedBy, string expected)
    {
        var info = Info(type, "X", kind: kind, via: via, parts: part.Length == 0 ? [] : [part]);

        Assert.Equal(expected, DependencyRow.Describe(info, usedBy));
    }
}
