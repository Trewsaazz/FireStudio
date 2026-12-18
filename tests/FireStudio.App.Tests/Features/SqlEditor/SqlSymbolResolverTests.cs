using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Features.Output;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class SqlSymbolResolverTests
{
    private static SchemaOutline SampleOutline() => new()
    {
        Relations =
        [
            new() { Name = "CUSTOMERS", IsView = false, IsSystem = false, Columns = [], PrimaryKey = [] },
            new() { Name = "ACTIVE_CUSTOMERS", IsView = true, IsSystem = false, Columns = [], PrimaryKey = [] },
            new() { Name = "Mixed \"Case\"", IsView = false, IsSystem = false, Columns = [], PrimaryKey = [] },
            new() { Name = "RDB$DATABASE", IsView = false, IsSystem = true, Columns = [], PrimaryKey = [] },
        ],
        Routines =
        [
            new() { Kind = OutlineRoutineKind.Procedure, Package = "", Name = "CALC_TOTAL", IsSystem = false, Inputs = [], Outputs = [] },
            new() { Kind = OutlineRoutineKind.Function, Package = "", Name = "FORMAT_TAX", IsSystem = false, Inputs = [], Outputs = [] },
            new() { Kind = OutlineRoutineKind.Function, Package = "BILLING_PKG", Name = "CALC_TAX", IsSystem = false, Inputs = [], Outputs = [] },
        ],
        Packages =
        [
            new() { Name = "BILLING_PKG", IsSystem = false },
        ],
        ForeignKeys = [],
    };

    [Fact]
    public void Resolve_FindsTablesViewsProceduresFunctionsPackagesAndMembers()
    {
        var outline = SampleOutline();

        var sql = "select * from customers c join active_customers v on 1=1";
        var cust = SqlSymbolResolver.Resolve(sql, sql.IndexOf("customers", StringComparison.Ordinal) + 2, outline);
        Assert.Equal((DatabaseObjectType.Table, "CUSTOMERS"), (cust!.Type, cust.Name));

        var view = SqlSymbolResolver.Resolve(sql, sql.IndexOf("active_customers", StringComparison.Ordinal) + 2, outline);
        Assert.Equal((DatabaseObjectType.View, "ACTIVE_CUSTOMERS"), (view!.Type, view.Name));

        var callSql = "execute procedure calc_total(1); select format_tax(1), billing_pkg.calc_tax(1) from rdb$database";
        var proc = SqlSymbolResolver.Resolve(callSql, callSql.IndexOf("calc_total", StringComparison.Ordinal) + 2, outline);
        Assert.Equal((DatabaseObjectType.Procedure, "CALC_TOTAL"), (proc!.Type, proc.Name));

        var func = SqlSymbolResolver.Resolve(callSql, callSql.IndexOf("format_tax", StringComparison.Ordinal) + 2, outline);
        Assert.Equal((DatabaseObjectType.Function, "FORMAT_TAX"), (func!.Type, func.Name));

        var pkg = SqlSymbolResolver.Resolve(callSql, callSql.IndexOf("billing_pkg", StringComparison.Ordinal) + 2, outline);
        Assert.Equal((DatabaseObjectType.Package, "BILLING_PKG"), (pkg!.Type, pkg.Name));
        Assert.Null(pkg.RoutineName);

        var member = SqlSymbolResolver.Resolve(callSql, callSql.IndexOf("calc_tax", StringComparison.Ordinal) + 2, outline);
        Assert.Equal(DatabaseObjectType.Package, member!.Type);
        Assert.Equal("BILLING_PKG", member.Name);
        Assert.Equal("CALC_TAX", member.RoutineName);
        Assert.Equal(OutlineRoutineKind.Function, member.RoutineKind);
    }

    [Fact]
    public void Resolve_RespectsQuotedIdentifiers_AndIgnoresAliasColumnsKeywordsStringsComments()
    {
        var outline = SampleOutline();

        var quotedSql = "select * from \"Mixed \"\"Case\"\"\"";
        var quoted = SqlSymbolResolver.Resolve(quotedSql, quotedSql.IndexOf("Mixed", StringComparison.Ordinal), outline);
        Assert.Equal((DatabaseObjectType.Table, "Mixed \"Case\""), (quoted!.Type, quoted.Name));

        var ignoreSql = "select c.customers, 'customers' from customers c -- customers\nwhere :customers = 1";
        Assert.Null(SqlSymbolResolver.Resolve(ignoreSql, ignoreSql.IndexOf("select", StringComparison.Ordinal), outline));
        Assert.Null(SqlSymbolResolver.Resolve(ignoreSql, ignoreSql.IndexOf("c.customers", StringComparison.Ordinal) + 3, outline));
        Assert.Null(SqlSymbolResolver.Resolve(ignoreSql, ignoreSql.IndexOf("'customers'", StringComparison.Ordinal) + 3, outline));
        Assert.Null(SqlSymbolResolver.Resolve(ignoreSql, ignoreSql.IndexOf("-- customers", StringComparison.Ordinal) + 4, outline));
        Assert.Null(SqlSymbolResolver.Resolve(ignoreSql, ignoreSql.IndexOf(":customers", StringComparison.Ordinal) + 3, outline));
    }

    [Fact]
    public async Task Shell_OpenSymbolDefinitionAndFindUsages_RouteToEditorsViewersAndDependencies()
    {
        using var temp = new TempSavedConnections();
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var dialogs = new FakeDialogService();
        var commands = new CommandRegistry();
        var coordinator = TestData.Coordinator(dialogs, connections, temp.Saved);
        var explorer = new ExplorerViewModel(connections, temp.Saved, coordinator);
        var dependencies = new DependenciesViewModel(connections);
        var recent = temp.CreateRecent(connections);

        var shell = new ShellViewModel(
            commands,
            coordinator,
            connections,
            recent,
            explorer,
            new OutputViewModel(),
            dependencies,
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

        var session = new FakeSession("C:/data/sales.fdb");
        session.Definitions["CUSTOMERS"] = new TableDefinition { Name = "CUSTOMERS", Columns = [], PrimaryKey = [] };
        session.Definitions["CALC_TOTAL"] = new ProcedureDefinition { Name = "CALC_TOTAL", Source = "begin end", Inputs = [], Outputs = [] };
        session.Definitions["FORMAT_TAX"] = new FunctionDefinition { Name = "FORMAT_TAX", Source = "begin return 1; end", Inputs = [] };
        session.Definitions["BILLING_PKG"] = new PackageDefinition
        {
            Name = "BILLING_PKG",
            HeaderSource = "create package BILLING_PKG as begin function CALC_TAX() returns integer; end",
            BodySource = "create package body BILLING_PKG as begin function CALC_TAX() returns integer as begin return 1; end end",
            ValidBody = true,
            Routines = [new PackageRoutineInfo { Kind = OutlineRoutineKind.Function, Name = "CALC_TAX" }],
        };
        session.Dependencies[(DatabaseObjectType.Table, "CUSTOMERS")] = new DependencyList
        {
            Uses = [],
            UsedBy = [new DependencyInfo { Type = DatabaseObjectType.View, Name = "ACTIVE_CUSTOMERS", Kind = DependencyKind.Reference }],
        };
        var active = connections.Add(session);

        shell.OpenSymbolDefinition(active, new SqlSymbolTarget(DatabaseObjectType.Table, "CUSTOMERS", 0, 9));
        var tableEditor = Assert.IsType<TableEditorViewModel>(shell.ActiveDocument);
        Assert.Equal("CUSTOMERS", tableEditor.Name);

        shell.OpenSymbolDefinition(active, new SqlSymbolTarget(DatabaseObjectType.Procedure, "CALC_TOTAL", 0, 10));
        var procEditor = Assert.IsType<ProcedureEditorViewModel>(shell.ActiveDocument);
        Assert.Equal("CALC_TOTAL", procEditor.Name);

        shell.OpenSymbolDefinition(active, new SqlSymbolTarget(DatabaseObjectType.Function, "FORMAT_TAX", 0, 10));
        var funcViewer = Assert.IsType<PsqlSourceDocumentViewModel>(shell.ActiveDocument);
        Assert.Equal("FORMAT_TAX", funcViewer.ObjectName);

        shell.OpenSymbolDefinition(active, new SqlSymbolTarget(DatabaseObjectType.Package, "BILLING_PKG", 0, 8, "CALC_TAX", OutlineRoutineKind.Function));
        await Task.Delay(20, TestContext.Current.CancellationToken);
        var pkgViewer = Assert.IsType<PsqlSourceDocumentViewModel>(shell.ActiveDocument);
        Assert.Equal("BILLING_PKG", pkgViewer.ObjectName);

        shell.FindSymbolUsages(active, new SqlSymbolTarget(DatabaseObjectType.Table, "CUSTOMERS", 0, 9));
        Assert.True(dependencies.IsVisible);
        Assert.Equal("CUSTOMERS", dependencies.Subject?.Name);
        Assert.Single(dependencies.UsedBy);
    }
}
