using System.IO;
using System.Windows.Controls;
using FireStudio.App.Connections;
using FireStudio.App.Features.Monitoring;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.App.Tests.Snapshots;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Monitoring;

[Collection(nameof(MotionSettings))]
public sealed class CodeAnalyzerTests
{
    private static QueryResultData Rows(params object?[][] rows) => new() { Columns = [], Rows = rows };

    private static FakeSession Database() => new()
    {
        Query = (sql, _) =>
        {
            if (sql.Contains("rdb$trigger_inactive", StringComparison.Ordinal))
                return Rows(["T_OFF", "ORDERS"], ["T_DB", null]);
            if (sql.Contains("rdb$valid_blr", StringComparison.Ordinal))
                return Rows(["P", "P_BROKEN"]);
            return Rows(["F", "F_UNUSED"], ["P", "P_UNUSED"], ["V", "V_UNUSED"]);
        },
    };

    [Fact]
    public async Task RefreshListsEachKindOfFindingWithItsEvidence()
    {
        var vm = new CodeAnalyzerViewModel(new ActiveConnection(Database(), null), "Database");
        Assert.False(vm.ShowEmpty);

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        Assert.Equal(6, vm.Findings.Count);
        var inactive = vm.Findings[0];
        Assert.Equal((Strings.Ana_CheckInactive, DatabaseObjectType.Trigger, "T_OFF"), (inactive.Check, inactive.Type, inactive.ObjectName));
        Assert.Contains("ORDERS", inactive.Evidence);
        Assert.Equal(Strings.Ana_EvidenceInactiveDatabase, vm.Findings[1].Evidence);
        var invalid = vm.Findings[2];
        Assert.Equal((Strings.Ana_CheckInvalid, DatabaseObjectType.Procedure, "P_BROKEN"), (invalid.Check, invalid.Type, invalid.ObjectName));
        Assert.Equal([DatabaseObjectType.Function, DatabaseObjectType.Procedure, DatabaseObjectType.View],
            vm.Findings.Skip(3).Select(finding => finding.Type));
        Assert.All(vm.Findings.Skip(3), finding => Assert.Equal(Strings.Ana_CheckUnreferenced, finding.Check));
        Assert.All(vm.Findings, finding => Assert.False(string.IsNullOrWhiteSpace(finding.Evidence)));
        Assert.Equal(Strings.Ana_TypeView, vm.Findings[5].TypeLabel);
    }

    [Fact]
    public async Task TraceEvidenceIsExactAndConnectionScopedAndClearedOnRoutineChanges()
    {
        var connection = new ActiveConnection(Database(), null);
        using var trace = new TraceViewModel(connection, "Database");
        var vm = new CodeAnalyzerViewModel(connection, "Database");
        const string header = "2026-12-17T12:00:00.001 (1:AA) ";
        trace.Accept(header + "EXECUTE_PROCEDURE_FINISH");
        trace.Accept("Procedure P_UNUSED:");
        trace.Accept(header + "EXECUTE_FUNCTION_FINISH");
        trace.Accept("Function PKG.F_UNUSED:");
        trace.Accept(header + "EXECUTE_FUNCTION_FINISH");
        trace.Accept("Function f_unused:");
        trace.Flush();

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.DoesNotContain(vm.Findings, finding => finding.ObjectName == "P_UNUSED");
        Assert.Contains(vm.Findings, finding => finding.ObjectName == "F_UNUSED");
        Assert.Contains(vm.Findings, finding => finding.ObjectName == "P_BROKEN");
        var other = new CodeAnalyzerViewModel(new ActiveConnection(Database(), null), "Other");
        await other.RefreshCommand.ExecuteAsync(null);
        Assert.Contains(other.Findings, finding => finding.ObjectName == "P_UNUSED");
        connection.NotifySchemaChanged(DatabaseObjectType.Procedure);
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Contains(vm.Findings, finding => finding.ObjectName == "P_UNUSED");
    }

    [Fact]
    public async Task NothingFlaggedShowsTheEmptyMessageAndAFailureShowsInline()
    {
        var session = new FakeSession { Query = (_, _) => Rows() };
        var vm = new CodeAnalyzerViewModel(new ActiveConnection(session, null), "Database");

        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.True(vm.ShowEmpty);

        session.Query = (_, _) => throw new CoreException("no access", CoreErrorKind.Database);
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("no access", vm.Error);
        Assert.True(vm.RefreshCommand.CanExecute(null));
    }

    [Fact]
    public async Task OpenSelectedAsksForTheFindingsEditor()
    {
        var vm = new CodeAnalyzerViewModel(new ActiveConnection(Database(), null), "Database");
        await vm.RefreshCommand.ExecuteAsync(null);
        AnalyzerFinding? asked = null;
        vm.OpenRequested += (_, finding) => asked = finding;
        Assert.False(vm.OpenSelectedCommand.CanExecute(null));

        vm.SelectedFinding = vm.Findings[2];
        vm.OpenSelectedCommand.Execute(null);

        Assert.Equal("P_BROKEN", asked?.ObjectName);
    }

    [Theory]
    [InlineData(AppTheme.Forge)]
    [InlineData(AppTheme.Ignition)]
    [Trait("Category", "Snapshots")]
    public void ThemedViewResolvesBindings(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var vm = new CodeAnalyzerViewModel(new ActiveConnection(Database(), null), "Database");
        vm.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        vm.SelectedFinding = vm.Findings[0];

        var view = new CodeAnalyzerView { DataContext = vm };
        Assert.True(File.Exists(Snapshot.Render(view, theme, "code-analyzer")));
        foreach (var name in new[] { "RefreshButton", "OpenButton", "FindingsGrid" })
            Assert.True(view.FindName(name) is Control { Focusable: true, IsEnabled: true }, name);
        Assert.Empty(errors.Messages);
    });
}

[Collection(nameof(CoreRuntimeTests))]
public sealed class CodeAnalyzerDatabaseTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("firestudio-analyzer-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public CodeAnalyzerDatabaseTests() => CoreRuntime.Initialize((_, _, _) => { });

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        _root.Delete(recursive: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FlagsUnreferencedCodeAndInactiveTriggersButNotWhatIsUsed(bool legacy)
    {
        var path = Path.Combine(_root.FullName, "analyzer.fdb");
        var settings = new ConnectionSettings { Database = path, User = "SYSDBA" };
        var connector = new FirebirdConnector();
        if (legacy)
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), path);
        using var session = legacy ? await connector.ConnectAsync(settings, Token)
            : await connector.CreateDatabaseAsync(settings, 8192, "UTF8", Token);
        string[] ddl =
        [
            "create table an_t (id integer not null primary key, v integer)",
            "create view an_v_used as select id from an_t",
            "create view an_v_orphan as select v from an_t",
            "create function an_f_used returns integer as begin return 1; end",
            "create function an_f_orphan returns integer as begin return 2; end",
            "create procedure an_p_used as begin end",
            "create procedure an_p_orphan as begin end",
            "create procedure an_p_caller as begin execute procedure an_p_used; end",
            "create procedure an_p_f as declare x integer; begin x = an_f_used(); end",
            "create procedure an_p_views as declare n integer; begin select count(*) from an_v_used into :n; end",
            "create trigger an_t_on for an_t active before insert as begin end",
            "create trigger an_t_off for an_t inactive before update as begin end",
        ];
        foreach (var statement in ddl)
        {
            using var work = await session.BeginTransactionAsync(TransactionIsolation.ReadCommitted, Token);
            await work.ExecuteAsync(statement, cancellationToken: Token);
            await work.CommitAsync(Token);
        }
        var vm = new CodeAnalyzerViewModel(new ActiveConnection(session, null), "Database");

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Null(vm.Error);
        bool Flagged(string check, string name) => vm.Findings.Any(finding => finding.Check == check && finding.ObjectName == name);
        Assert.True(Flagged(Strings.Ana_CheckInactive, "AN_T_OFF"));
        Assert.False(Flagged(Strings.Ana_CheckInactive, "AN_T_ON"));
        foreach (var orphan in new[] { "AN_V_ORPHAN", "AN_F_ORPHAN", "AN_P_ORPHAN", "AN_P_CALLER", "AN_P_F", "AN_P_VIEWS" })
            Assert.True(Flagged(Strings.Ana_CheckUnreferenced, orphan), orphan);
        foreach (var used in new[] { "AN_V_USED", "AN_F_USED", "AN_P_USED" })
            Assert.False(Flagged(Strings.Ana_CheckUnreferenced, used), used);
        Assert.DoesNotContain(vm.Findings, finding => finding.Check == Strings.Ana_CheckInvalid);
    }
}
