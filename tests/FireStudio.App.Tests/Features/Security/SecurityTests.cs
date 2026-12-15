using System.IO;
using System.Windows.Media;
using FireStudio.App.Connections;
using FireStudio.App.Features.Security;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.App.Tests.Snapshots;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Security;

[Collection(nameof(MotionSettings))]
public sealed class SecurityTests
{
    internal static FakeSession Model() => new()
    {
        Query = (sql, _) => sql.Contains("SEC$USERS", StringComparison.Ordinal)
            ? Rows(["ALEX", "Srp", "Alex", "", "Miller", true, false]) : Rows(),
        TransactionQuery = (sql, _) => sql switch
        {
            _ when sql.Contains("count(*)", StringComparison.Ordinal) => Rows([1L]),
            _ when sql.Contains("from RDB\u0024ROLES", StringComparison.Ordinal) =>
                Rows(["WRITER", "SYSDBA", 0, "Writes to purchasing", new byte[8]]),
            _ when sql.Contains("from RDB\u0024USER_PRIVILEGES", StringComparison.Ordinal) =>
                Rows(["ALEX", 8, "SYSDBA", "M", "WRITER", "D", 13, 2],
                    ["WRITER", 13, "SYSDBA", "U", "ORDERS", "STATUS", 0, 0],
                    ["PUBLIC", 8, "SYSDBA", "S", "ORDERS", null, 0, 0]),
            _ when sql.Contains("from RDB\u0024RELATIONS", StringComparison.Ordinal) => Rows(["ORDERS", 0]),
            _ => Rows()
        }
    };

    private static QueryResultData Rows(params object?[][] rows) => new() { Columns = [], Rows = rows };

    [Fact]
    public async Task AccountsAndRolePathsShowWherePrivilegesComeFrom()
    {
        var fake = Model();
        var dialogs = new FakeDialogService { ConfirmAnswer = true };
        using var vm = new SecurityViewModel(new ActiveConnection(fake, null), "Billing", dialogs);
        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("ALEX", vm.Selected!.Name);
        Assert.Equal(["PUBLIC", "WRITER"], vm.AccessMap.Single().Children.Select(node => node.Name).Order());
        Assert.Contains(vm.Grants, grant => grant is { Grantee: "WRITER", Field: "STATUS", Privilege: "UPDATE" });
        Assert.Contains(vm.Grants, grant => grant is { Grantee: "PUBLIC", Privilege: "SELECT" });
        vm.SelectedGrant = Assert.Single(vm.Grants, grant => grant.Grantee == "WRITER");
        vm.InspectGranteeCommand.Execute(null);
        Assert.Equal("WRITER", vm.Selected.Name);
        vm.InspectGranteeCommand.Execute(Assert.Single(vm.RoleMembers));
        Assert.Equal("ALEX", vm.Selected.Name);
        vm.OnlyDirect = true;
        Assert.Single(vm.Grants);
        vm.SelectedGrant = vm.Grants[0];
        await vm.RevokeOptionCommand.ExecuteAsync(null);
        Assert.Contains("revoke admin option for \"WRITER\" from user \"ALEX\"", dialogs.ConfirmMessages[0]);
        Assert.Contains(fake.Transactions, tran => tran.Committed && tran.ExecutedSql.Any(sql => sql.StartsWith("revoke ")));
    }

    [Fact]
    public async Task AccountFailureDoesNotExposePassword()
    {
        var fake = Model();
        var secret = "local'test";
        using var vm = new SecurityViewModel(new ActiveConnection(fake, null), "Billing", new FakeDialogService());
        vm.NewAccountCommand.Execute(null);
        vm.FormName = "new_user";
        vm.First = "O'Brian";
        vm.Plugin = "Srp";
        fake.TransactionFailure = new CoreException("Bad SQL near " + secret, CoreErrorKind.Database);
        await vm.SaveAccountAsync(secret);

        Assert.NotEmpty(vm.Error!);
        Assert.DoesNotContain(secret, vm.Error);
        Assert.Contains("firstname 'O''Brian' using plugin \"Srp\"", fake.LastTransaction!.ExecutedSql.Single());
        Assert.False(fake.LastTransaction.Committed);
    }

    [Fact]
    public void RevokeTargetsOneGranteeColumnAndGrantor()
    {
        var grant = new SecurityGrant("Write\"Role", PrincipalKind.Role, "OWNER", "U", "Order History",
            "Status", 0, 1);
        Assert.Equal("revoke grant option for UPDATE (\"Status\") on \"Order History\" from role \"Write\"\"Role\" granted by \"OWNER\"",
            SecuritySql.Revoke(grant, "SYSDBA", optionOnly: true));
    }

    [Theory]
    [InlineData(AppTheme.Forge)]
    [InlineData(AppTheme.Ignition)]
    [Trait("Category", "Snapshots")]
    public void SecurityDocumentRendersGrantAndAccessViews(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var vm = new SecurityViewModel(new ActiveConnection(Model(), null), "Billing", new FakeDialogService());
        vm.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        var view = new SecurityView { DataContext = vm };
        var file = Snapshot.Render(view, theme, "database-security");
        Assert.True(File.Exists(file));
        var diagram = new SecurityView { DataContext = vm };
        diagram.SecurityTabs.SelectedItem = diagram.AccessDiagramTab;
        Assert.True(File.Exists(Snapshot.Render(diagram, theme, "database-security-diagram")));
        var foreground = Assert.IsType<SolidColorBrush>(diagram.FindResource("Brush.Text.Primary"));
        Assert.Equal(foreground.Color, Assert.IsType<SolidColorBrush>(diagram.GrantTargetLabel.Foreground).Color);
        Assert.Empty(errors.Messages);
    });
}

[Collection(nameof(CoreRuntimeTests))]
public sealed class SecurityDatabaseTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("firestudio-role-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public SecurityDatabaseTests() => CoreRuntime.Initialize((_, _, _) => { });

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        _root.Delete(recursive: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RolesAndColumnGrantsRoundTripOnBothEngines(bool legacy)
    {
        var path = Path.Combine(_root.FullName, "permissions.fdb");
        var settings = new ConnectionSettings { Database = path, User = "SYSDBA" };
        var connector = new FirebirdConnector();
        if (legacy)
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), path);
        using var session = legacy ? await connector.ConnectAsync(settings, Token)
            : await connector.CreateDatabaseAsync(settings, 8192, "UTF8", Token);
        await session.ExecuteAsync("create table PERMISSION_TEST (ID int, FLAG int)", cancellationToken: Token);

        var dialogs = new FakeDialogService { ConfirmAnswer = true };
        using var vm = new SecurityViewModel(new ActiveConnection(session, null), "Permission test", dialogs);
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        vm.NewRoleCommand.Execute(null);
        vm.FormName = "TEAM_WRITER";
        vm.RoleComment = "Catalog test";
        if (!legacy)
            Assert.Single(vm.SystemPrivileges, option => option.Name == "MONITOR_ANY_ATTACHMENT").Enabled = true;
        await vm.SaveRoleCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        vm.Selected = Assert.Single(vm.Principals, principal => principal.Name == "TEAM_WRITER");
        Assert.Equal("Catalog test", vm.Selected.Comment);
        if (!legacy)
            Assert.Contains("MONITOR_ANY_ATTACHMENT", vm.Selected.SystemPrivileges!);
        vm.Target = Assert.Single(vm.Targets, target => target.Name == "PERMISSION_TEST");
        vm.Privilege = "UPDATE";
        vm.Column = "FLAG";
        await vm.GrantCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        vm.SelectedGrant = Assert.Single(vm.Grants, grant => grant is { Object: "PERMISSION_TEST", Field: "FLAG", Code: "U" });
        await vm.RevokeCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        Assert.DoesNotContain(vm.Grants, grant => grant.Object == "PERMISSION_TEST");
        dialogs.ConfirmTypedInputs.Enqueue("TEAM_WRITER");
        await vm.DropCommand.ExecuteAsync(null);
        Assert.Null(vm.Error);
        Assert.DoesNotContain(vm.Principals, principal => principal.Name == "TEAM_WRITER");
    }
}
