using System.IO;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Connections;

// Runs through the real C++/CLI bridge and native core, with fbclient.dll from the Firebird kit.
// Shares the CoreRuntimeTests collection because the core's log sink and client are process-wide.
[Collection(nameof(CoreRuntimeTests))]
public sealed class DatabaseConnectionTests : IDisposable
{
    public DatabaseConnectionTests()
    {
        CoreRuntime.Initialize((_, _, _) => { });
    }

    public void Dispose() => CoreRuntime.Shutdown();

    [Fact]
    public void Open_UnreachableServer_ThrowsConnectionError()
    {
        // Nothing listens on port 1, so the attempt fails fast with a network error.
        var settings = new ConnectionSettings { Host = "127.0.0.1", Port = 1, Database = "employee", User = "SYSDBA" };

        var error = Assert.Throws<CoreException>(() => DatabaseConnection.Open(settings));

        Assert.Equal(CoreErrorKind.Connection, error.Kind);
        Assert.Contains("127.0.0.1", error.Message);
    }

    [Fact]
    public void Open_WithoutSettings_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => DatabaseConnection.Open(null!));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(70000)]
    public void Open_InvalidPort_Throws(int port)
    {
        var settings = new ConnectionSettings { Host = "localhost", Port = port, Database = "employee" };

        Assert.Throws<ArgumentOutOfRangeException>(() => DatabaseConnection.Open(settings));
    }

    [Fact]
    public void ConnectionSettings_DefaultToStandardPortAndUtf8()
    {
        var settings = new ConnectionSettings();

        Assert.Equal(3050, settings.Port);
        Assert.Equal("UTF8", settings.Charset);
    }

    private static string TempPath() => Path.Combine(Path.GetTempPath(), $"firestudio-bridge-drop-{Guid.NewGuid():N}.fdb");

    private static ConnectionSettings At(string path) => new() { Database = path, User = "SYSDBA" };

    [Fact]
    public void Drop_RemovesTheDatabaseFile()
    {
        var path = TempPath();
        try
        {
            using var connection = DatabaseConnection.Create(At(path));
            Assert.True(File.Exists(path));

            connection.Drop();

            Assert.False(connection.IsOpen);
            Assert.False(File.Exists(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Drop_WhileAnotherConnectionIsOpen_ThrowsAndLeavesTheDatabase()
    {
        var path = TempPath();
        try
        {
            using var connection = DatabaseConnection.Create(At(path));
            using var other = DatabaseConnection.Open(At(path));

            var error = Assert.Throws<CoreException>(connection.Drop);

            // isc_obj_in_use, measured in the core's script_engine_tests.
            Assert.Contains(335544453L, error.GdsCodes);
            Assert.Equal(CoreErrorKind.Database, error.Kind);
            Assert.True(connection.IsOpen);
            Assert.True(File.Exists(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Drop_AfterDispose_Throws()
    {
        var path = TempPath();
        try
        {
            var connection = DatabaseConnection.Create(At(path));
            connection.Dispose();

            Assert.Throws<ObjectDisposedException>(connection.Drop);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private const string BusyBlockSql = """
        execute block as
          declare variable i integer = 0;
        begin
          while (i < 50000) do
            i = i + 1;
        end
        """;

    [Fact]
    public async Task Dispose_WhileMultipleQueriesRun_DoesNotCrash()
    {
        var path = TempPath();
        try
        {
            using (var setup = DatabaseConnection.Create(At(path)))
                Assert.True(setup.IsOpen);

            for (var iteration = 0; iteration < 50; iteration++)
            {
                using var connection = DatabaseConnection.Open(At(path));
                var tasks = Enumerable.Range(0, 3).Select(_ => Task.Run(() =>
                {
                    try
                    {
                        connection.Execute(BusyBlockSql, [], 0);
                    }
                    catch (CoreException)
                    {
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }, TestContext.Current.CancellationToken)).ToArray();

                Thread.Sleep(2);
                connection.Dispose();
                Assert.False(connection.IsOpen);
                await Task.WhenAll(tasks);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Dispose_WhileTransactionExecutes_DoesNotCrash()
    {
        var path = TempPath();
        try
        {
            using (var setup = DatabaseConnection.Create(At(path)))
                Assert.True(setup.IsOpen);

            for (var iteration = 0; iteration < 50; iteration++)
            {
                using var connection = DatabaseConnection.Open(At(path));
                using var transaction = connection.BeginTransaction();
                var work = Task.Run(() =>
                {
                    try
                    {
                        transaction.Execute(BusyBlockSql, [], 0);
                    }
                    catch (CoreException)
                    {
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }, TestContext.Current.CancellationToken);

                Thread.Sleep(2);
                connection.Dispose();
                Assert.False(connection.IsOpen);
                await work;
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ExactNumbers_BeyondDecimalPrecision_StayExactText()
    {
        var path = TempPath();
        try
        {
            using var connection = DatabaseConnection.Create(At(path));
            var result = connection.Execute("""
                select
                    cast('0.123456789012345678901234567890' as numeric(38,30)),
                    cast('1.234567890123456789012345678901234' as decfloat(34)),
                    cast('12345678901234567890123456789012' as int128),
                    cast('123.45' as numeric(18,2))
                from rdb$database
                """, [], 0, TestContext.Current.CancellationToken);

            var row = Assert.Single(result.Rows);
            Assert.Equal("0.123456789012345678901234567890", Assert.IsType<string>(row[0]));
            Assert.Equal("1.234567890123456789012345678901234", Assert.IsType<string>(row[1]));
            Assert.Equal("12345678901234567890123456789012", Assert.IsType<string>(row[2]));
            Assert.Equal(123.45m, Assert.IsType<decimal>(row[3]));
        }
        finally
        {
            File.Delete(path);
        }
    }
}