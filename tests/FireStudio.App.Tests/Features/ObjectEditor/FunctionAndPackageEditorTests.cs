using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Xunit;

namespace FireStudio.App.Tests.Features.ObjectEditor;

public sealed class FunctionAndPackageEditorTests
{
    [Fact]
    public void ObjectEditors_SupportsFunctionAndPackage()
    {
        Assert.True(ObjectEditors.Supports(DatabaseObjectType.Function));
        Assert.True(ObjectEditors.Supports(DatabaseObjectType.Package));
        Assert.Equal("drop function \"FN_ADD\"", ObjectEditors.DropStatement(DatabaseObjectType.Function, "FN_ADD"));
        Assert.Equal("drop package \"PKG_UTIL\"", ObjectEditors.DropStatement(DatabaseObjectType.Package, "PKG_UTIL"));
    }

    [Fact]
    public void FunctionEditorViewModel_GeneratesCreateFunctionDdl()
    {
        var active = new ActiveConnection(new FakeSession(), null);
        var vm = new FunctionEditorViewModel(active, "db.fdb", null)
        {
            NewName = "FN_DOUBLE",
            ReturnType = "bigint",
            ReturnNotNull = true,
            Deterministic = true,
            SqlSecurity = "DEFINER",
            Body = "begin\n    return val * 2;\nend",
        };
        vm.AddInputCommand.Execute(null);
        vm.Inputs[0].Name = "val";
        vm.Inputs[0].DataType = "bigint";

        Assert.Contains("create function", vm.Script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("returns bigint not null deterministic", vm.Script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sql security definer", vm.Script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("return val * 2;", vm.Script, StringComparison.Ordinal);
    }

    [Fact]
    public void PackageEditorViewModel_GeneratesCreatePackageAndBodyDdl()
    {
        var active = new ActiveConnection(new FakeSession(), null);
        var vm = new PackageEditorViewModel(active, "db.fdb", null)
        {
            NewName = "PKG_MATH",
            HeaderSource = "begin\n    function add_one(x integer) returns integer;\nend",
            BodySource = "begin\n    function add_one(x integer) returns integer as begin return x + 1; end\nend",
            IncludeBody = true,
        };

        Assert.Contains("create package", vm.Script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("create package body", vm.Script, StringComparison.OrdinalIgnoreCase);
    }
}

[Collection(nameof(CoreRuntimeTests))]
public sealed class FunctionAndPackageDatabaseTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("firestudio-fn-pkg-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public FunctionAndPackageDatabaseTests() => CoreRuntime.Initialize((_, _, _) => { });

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        _root.Delete(recursive: true);
    }

    [Fact]
    public async Task FunctionAndPackageEditors_CreateReloadAndExecute_OnEmbeddedFirebird5()
    {
        var path = Path.Combine(_root.FullName, "fnpkg.fdb");
        var connector = new FirebirdConnector();
        using var session = await connector.CreateDatabaseAsync(new ConnectionSettings { Database = path, User = "SYSDBA" }, 8192, "UTF8", Token);
        var active = new ActiveConnection(session, null);

        {
            var fn = new FunctionEditorViewModel(active, "fnpkg.fdb", null);
            fn.NewName = "FN_TRIPLE";
            fn.AddInputCommand.Execute(null);
            fn.Inputs[0].Name = "X";
            fn.Inputs[0].DataType = "integer";
            fn.ReturnType = "integer";
            fn.Deterministic = true;
            fn.Body = "begin\n    return x * 3;\nend";

            await fn.ApplyCommand.ExecuteAsync(null);
            Assert.Null(fn.ErrorMessage);
        }

        {
            var fnReloaded = new FunctionEditorViewModel(active, "fnpkg.fdb", "FN_TRIPLE");
            await fnReloaded.LoadAsync();
            Assert.Null(fnReloaded.ErrorMessage);
            Assert.True(fnReloaded.Deterministic);
            var input = Assert.Single(fnReloaded.Inputs);
            Assert.Equal("X", input.StoredName);
        }

        var fnResult = await session.ExecuteAsync("select fn_triple(7) from rdb$database", cancellationToken: Token);
        Assert.Equal(21, Convert.ToInt32(fnResult.Rows[0][0]));

        {
            var pkg = new PackageEditorViewModel(active, "fnpkg.fdb", null);
            pkg.NewName = "PKG_CALC";
            pkg.HeaderSource = "begin\n    function inc(n integer) returns integer;\nend";
            pkg.BodySource = "begin\n    function inc(n integer) returns integer as\n    begin\n        return n + 1;\n    end\nend";
            pkg.IncludeBody = true;

            await pkg.ApplyCommand.ExecuteAsync(null);
            Assert.Null(pkg.ErrorMessage);
        }

        {
            var pkgReloaded = new PackageEditorViewModel(active, "fnpkg.fdb", "PKG_CALC");
            await pkgReloaded.LoadAsync();
            Assert.Null(pkgReloaded.ErrorMessage);
            Assert.True(pkgReloaded.IncludeBody);
            Assert.Contains("function inc", pkgReloaded.HeaderSource, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("return n + 1", pkgReloaded.BodySource, StringComparison.OrdinalIgnoreCase);
        }

        var pkgResult = await session.ExecuteAsync("select pkg_calc.inc(41) from rdb$database", cancellationToken: Token);
        Assert.Equal(42, Convert.ToInt32(pkgResult.Rows[0][0]));
    }
}
