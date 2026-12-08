using System.IO;
using FireStudio.App.Features.Scripts;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Scripts;

public class DatabaseLocationTests
{
    [Theory]
    [InlineData("inet://srv/data/a.fdb", "srv", 3050, "data/a.fdb")]
    [InlineData("inet://srv:3051/data/a.fdb", "srv", 3051, "data/a.fdb")]
    [InlineData("inet4://srv/C:/db/a.fdb", "srv", 3050, "C:/db/a.fdb")]
    [InlineData("INET6://srv:3052//var/db/a.fdb", "srv", 3052, "/var/db/a.fdb")]
    [InlineData("inet://[::1]/a.fdb", "::1", 3050, "a.fdb")]
    [InlineData("inet://[fe80::1]:3055/a.fdb", "fe80::1", 3055, "a.fdb")]
    [InlineData("srv:C:\\db\\a.fdb", "srv", 3050, "C:\\db\\a.fdb")]
    [InlineData("srv:/var/db/a.fdb", "srv", 3050, "/var/db/a.fdb")]
    [InlineData("srv/3051:/var/db/a.fdb", "srv", 3051, "/var/db/a.fdb")]
    [InlineData("localhost:employee", "localhost", 3050, "employee")]
    [InlineData("[::1]:a.fdb", "::1", 3050, "a.fdb")]
    [InlineData("[::1]/3056:a.fdb", "::1", 3056, "a.fdb")]
    public void Remote(string spec, string host, int port, string database)
    {
        var location = DatabaseLocation.Parse(spec);

        Assert.False(location.IsLocal);
        Assert.Equal(new DatabaseLocation(host, port, database), location);
    }

    [Theory]
    [InlineData("xnet://C:\\db\\a.fdb", "C:\\db\\a.fdb")]
    [InlineData("C:\\db\\a.fdb", "C:\\db\\a.fdb")]
    [InlineData("d:/db/a.fdb", "d:/db/a.fdb")]
    [InlineData("/var/db/a.fdb", "/var/db/a.fdb")]
    [InlineData("\\db\\a.fdb", "\\db\\a.fdb")]
    [InlineData("./a.fdb", "./a.fdb")]
    [InlineData("..\\a.fdb", "..\\a.fdb")]
    [InlineData("a.fdb", "a.fdb")]
    [InlineData("sub/a.fdb", "sub/a.fdb")]
    [InlineData("employee", "employee")]
    [InlineData("C:a.fdb", "C:a.fdb")] // One letter and a colon is a drive, not a host.
    [InlineData("  a.fdb  ", "a.fdb")]
    public void Local(string spec, string database)
    {
        var location = DatabaseLocation.Parse(spec);

        Assert.True(location.IsLocal);
        Assert.Equal(database, location.Database);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("wnet://srv/db")]
    [InlineData("\\\\srv\\share\\a.fdb")]
    [InlineData("srv/gds_db:/var/db/a.fdb")] // A service name instead of a port.
    [InlineData("inet://srv")]
    [InlineData("inet://srv/")]
    [InlineData("inet:///a.fdb")]
    [InlineData("inet://[::1/a.fdb")]
    [InlineData("inet://srv:abc/a.fdb")]
    [InlineData("inet://srv:99999/a.fdb")]
    [InlineData("xnet://")]
    public void Refused(string spec) => Assert.Throws<FormatException>(() => DatabaseLocation.Parse(spec));

    [Fact]
    public void Refused_SaysWhy()
    {
        Assert.Contains("TCP/IP", Assert.Throws<FormatException>(() => DatabaseLocation.Parse("wnet://srv/db")).Message);
        Assert.Contains("port", Assert.Throws<FormatException>(() => DatabaseLocation.Parse("srv/gds_db:/a.fdb")).Message);
    }

    [Fact]
    public void Resolve_MakesARelativeLocalPathAbsolute()
    {
        var folder = Path.Combine(Path.GetTempPath(), "scripts");

        var resolved = DatabaseLocation.Parse("sub\\a.fdb").Resolve(folder);

        Assert.NotNull(resolved);
        Assert.Equal(Path.GetFullPath(Path.Combine(folder, "sub", "a.fdb")), resolved.Database);
    }

    [Fact]
    public void Resolve_NeedsAFolderForARelativePath()
    {
        Assert.Null(DatabaseLocation.Parse("a.fdb").Resolve(null));
        Assert.Null(DatabaseLocation.Parse("sub/a.fdb").Resolve(""));
    }

    [Fact]
    public void Resolve_LeavesTheRestAlone()
    {
        var folder = Path.Combine(Path.GetTempPath(), "scripts");
        var absolute = Path.Combine(Path.GetTempPath(), "a.fdb");

        Assert.Equal(DatabaseLocation.Parse(absolute), DatabaseLocation.Parse(absolute).Resolve(folder));
        Assert.Equal(DatabaseLocation.Parse("srv:a.fdb"), DatabaseLocation.Parse("srv:a.fdb").Resolve(folder));
        Assert.Equal(DatabaseLocation.Parse("employee"), DatabaseLocation.Parse("employee").Resolve(null)); // an alias
        Assert.Equal(DatabaseLocation.Parse("employee"), DatabaseLocation.Parse("employee").Resolve(folder));
    }

    [Fact]
    public void SameAs_ComparesLocalPathsAsFullPaths()
    {
        var folder = Path.GetTempPath();
        var one = new DatabaseLocation("", 3050, Path.Combine(folder, "a.fdb"));
        var viaDots = new DatabaseLocation("", 3050, Path.Combine(folder, "sub", "..", "a.fdb"));
        var other = new DatabaseLocation("", 3050, Path.Combine(folder, "b.fdb"));

        Assert.True(one.SameAs(viaDots));
        Assert.False(one.SameAs(other));
        if (OperatingSystem.IsWindows())
            Assert.True(one.SameAs(one with { Database = one.Database.ToUpperInvariant() }));
    }

    [Fact]
    public void SameAs_ComparesRemoteHostPortAndPath()
    {
        var one = new DatabaseLocation("SRV", 3050, "/db/a.fdb");

        Assert.True(one.SameAs(one with { Host = "srv" }));
        Assert.False(one.SameAs(one with { Port = 3051 }));
        Assert.False(one.SameAs(one with { Database = "/db/A.fdb" }));
        Assert.False(one.SameAs(new DatabaseLocation("", 3050, "/db/a.fdb")));
    }

    [Fact]
    public void Of_ReadsTheConnectionsSettings()
    {
        Assert.Equal(new DatabaseLocation("srv", 3051, "a.fdb"),
            DatabaseLocation.Of(new ConnectionSettings { Host = "srv", Port = 3051, Database = "a.fdb" }));
        Assert.True(DatabaseLocation.Of(new ConnectionSettings { Database = "a.fdb" }).IsLocal);
    }
}
