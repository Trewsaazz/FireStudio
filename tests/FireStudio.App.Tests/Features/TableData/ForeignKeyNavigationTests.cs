using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.Output;
using FireStudio.App.Features.TableData;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.TableData;

public sealed class ForeignKeyNavigationTests
{
    [Fact]
    public void GetOutgoingTargets_HandlesSingleCompositeNullAndEscaping()
    {
        var columns = new ResultColumn[]
        {
            new() { Name = "ID", Kind = ResultColumnKind.Integer, TypeName = "INTEGER" },
            new() { Name = "DEPT_NO", Kind = ResultColumnKind.Text, TypeName = "VARCHAR(10)" },
            new() { Name = "COMPANY_ID", Kind = ResultColumnKind.Integer, TypeName = "INTEGER" },
            new() { Name = "PARENT_ID", Kind = ResultColumnKind.Integer, TypeName = "INTEGER" },
        };

        var fks = new OutlineForeignKey[]
        {
            new()
            {
                Name = "FK_EMP_DEPT",
                Table = "EMPLOYEE",
                Columns = ["COMPANY_ID", "DEPT_NO"],
                ReferencedTable = "DEPARTMENT",
                ReferencedColumns = ["COMPANY_ID", "DEPT_NO"],
            },
            new()
            {
                Name = "FK_EMP_SELF",
                Table = "EMPLOYEE",
                Columns = ["PARENT_ID"],
                ReferencedTable = "EMPLOYEE",
                ReferencedColumns = ["ID"],
            },
        };

        var row = new TableRow([10L, "R'D", 1L, null], isNew: false);

        // Clicking DEPT_NO resolves composite FK with escaped string literal.
        var deptTargets = ForeignKeyNavigation.GetOutgoingTargets(row, 1, columns, fks);
        var dept = Assert.Single(deptTargets);
        Assert.Equal("DEPARTMENT", dept.TargetTable);
        Assert.Equal("\"COMPANY_ID\" = 1 and \"DEPT_NO\" = 'R''D'", dept.Filter);
        Assert.True(dept.IsOutgoing);

        // Clicking NULL PARENT_ID produces no target.
        Assert.Empty(ForeignKeyNavigation.GetOutgoingTargets(row, 3, columns, fks));

        // Clicking non-FK ID produces no outgoing target.
        Assert.Empty(ForeignKeyNavigation.GetOutgoingTargets(row, 0, columns, fks));
    }

    [Fact]
    public void GetIncomingTargets_HandlesSingleCompositeSelfRefAndSkipsNewRows()
    {
        var columns = new ResultColumn[]
        {
            new() { Name = "ID", Kind = ResultColumnKind.Integer, TypeName = "INTEGER" },
            new() { Name = "TENANT", Kind = ResultColumnKind.Text, TypeName = "VARCHAR(20)" },
        };

        var fks = new OutlineForeignKey[]
        {
            new()
            {
                Name = "FK_ORDER_CUST",
                Table = "ORDERS",
                Columns = ["CUST_ID"],
                ReferencedTable = "CUSTOMERS",
                ReferencedColumns = ["ID"],
            },
            new()
            {
                Name = "FK_INV_CUST",
                Table = "INVOICES",
                Columns = ["TENANT_ID", "CUSTOMER_ID"],
                ReferencedTable = "CUSTOMERS",
                ReferencedColumns = ["TENANT", "ID"],
            },
        };

        var savedRow = new TableRow([42L, "acme"], isNew: false);
        var incoming = ForeignKeyNavigation.GetIncomingTargets(savedRow, columns, fks);
        Assert.Equal(2, incoming.Count);
        Assert.Equal("INVOICES", incoming[0].TargetTable);
        Assert.Equal("\"TENANT_ID\" = 'acme' and \"CUSTOMER_ID\" = 42", incoming[0].Filter);
        Assert.Equal("ORDERS", incoming[1].TargetTable);
        Assert.Equal("\"CUST_ID\" = 42", incoming[1].Filter);

        var newRow = new TableRow([42L, "acme"], isNew: true);
        Assert.Empty(ForeignKeyNavigation.GetIncomingTargets(newRow, columns, fks));
    }

    [Fact]
    public async Task ShellNavigation_OpensTargetFiltered_ReusesCleanTab_AndPreservesDirtyTab()
    {
        using var temp = new TempSavedConnections();
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var dialogs = new FakeDialogService();
        var commands = new CommandRegistry();
        var coordinator = TestData.Coordinator(dialogs, connections, temp.Saved);
        var explorer = new ExplorerViewModel(connections, temp.Saved, coordinator);
        var recent = temp.CreateRecent(connections);

        var shell = new ShellViewModel(
            commands,
            coordinator,
            connections,
            recent,
            explorer,
            new OutputViewModel(),
            new DependenciesViewModel(connections),
            new DebuggerViewModel(new DebuggerService(), dialogs, new BreakpointStore(null), temp.Settings),
            dialogs,
            temp.History,
            temp.Session,
            temp.Builders,
            temp.Settings,
            temp.Saved,
            temp.License(),
            TimeProvider.System,
            NullLogger<ShellViewModel>.Instance);

        var session = new FakeSession("C:/data/sales.fdb")
        {
            Outline = new SchemaOutline
            {
                Relations = [],
                Routines = [],
                Packages = [],
                ForeignKeys =
                [
                    new()
                    {
                        Name = "FK_ORDER_CUST",
                        Table = "ORDERS",
                        Columns = ["CUST_ID"],
                        ReferencedTable = "CUSTOMERS",
                        ReferencedColumns = ["ID"],
                    },
                ],
            },
            Query = (sql, _) => sql.Contains("\"ORDERS\"", StringComparison.Ordinal)
                ? new QueryResultData
                {
                    Columns =
                    [
                        new() { Name = "ID", Kind = ResultColumnKind.Integer, TypeName = "INTEGER" },
                        new() { Name = "CUST_ID", Kind = ResultColumnKind.Integer, TypeName = "INTEGER" },
                    ],
                    Rows = [[1L, 7L]],
                }
                : new QueryResultData
                {
                    Columns =
                    [
                        new() { Name = "ID", Kind = ResultColumnKind.Integer, TypeName = "INTEGER" },
                        new() { Name = "NAME", Kind = ResultColumnKind.Text, TypeName = "VARCHAR(40)" },
                    ],
                    Rows = [[7L, "Ada"]],
                },
        };
        session.PrimaryKeys["CUSTOMERS"] = ["ID"];
        connections.Add(session);

        var dbNode = Assert.Single(explorer.Databases);
        var ordersNode = new ObjectNode(dbNode, new DatabaseObjectInfo { Type = DatabaseObjectType.Table, Name = "ORDERS" });
        explorer.OpenDataCommand.Execute(ordersNode);

        var ordersDoc = Assert.IsType<TableDataViewModel>(shell.ActiveDocument);
        await WaitUntilAsync(() => !ordersDoc.IsLoading);

        var outgoing = ordersDoc.GetOutgoingForeignKeys(ordersDoc.Rows[0], 1);
        var target = Assert.Single(outgoing);
        ordersDoc.NavigateForeignKey(target);

        var customersDoc = Assert.IsType<TableDataViewModel>(shell.ActiveDocument);
        Assert.Equal("CUSTOMERS", customersDoc.Table);
        Assert.Equal("\"ID\" = 7", customersDoc.AppliedFilter);
        await WaitUntilAsync(() => !customersDoc.IsLoading);

        // Navigating again while CUSTOMERS is clean reuses the same tab and updates its filter.
        ordersDoc.NavigateForeignKey(target with { Filter = "\"ID\" = 9" });
        Assert.Same(customersDoc, shell.ActiveDocument);
        Assert.Equal("\"ID\" = 9", customersDoc.AppliedFilter);
        await WaitUntilAsync(() => !customersDoc.IsLoading);

        // Staging an edit makes CUSTOMERS dirty -> next FK navigation opens a new tab instead of discarding edits.
        customersDoc.AddRow();
        Assert.True(customersDoc.HasChanges);
        ordersDoc.NavigateForeignKey(target with { Filter = "\"ID\" = 11" });
        var secondCustomersDoc = Assert.IsType<TableDataViewModel>(shell.ActiveDocument);
        Assert.NotSame(customersDoc, secondCustomersDoc);
        Assert.Equal("\"ID\" = 11", secondCustomersDoc.AppliedFilter);
        Assert.Equal("\"ID\" = 9", customersDoc.AppliedFilter);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
            await Task.Delay(10);
        Assert.True(condition());
    }
}
