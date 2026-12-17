using System.IO;
using FireStudio.App.Connections;

namespace FireStudio.App.Tests.Connections;

public sealed class AppDataFolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "firestudio-appdata-" + Guid.NewGuid().ToString("N"));

    public AppDataFolderTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Legacy => Path.Combine(_root, "Brezee");

    private string Current => Path.Combine(_root, "FireStudio");

    [Fact]
    public void PortableMode_RequiresAMarkerBesideTheExecutable()
    {
        Assert.Null(AppDataFolder.FindPortablePath(_root));
        File.WriteAllText(Path.Combine(_root, "FireStudio.portable"), "");

        var data = Assert.IsType<string>(AppDataFolder.FindPortablePath(_root));
        Assert.Equal(Path.Combine(_root, "FireStudioData"), data);
        AppDataFolder.PreparePortableDirectory(data);
        Assert.Empty(Directory.GetFileSystemEntries(data));
    }

    [Fact]
    public void PortableMode_FailsWhenTheDataPathIsAFile()
    {
        var data = Path.Combine(_root, "FireStudioData");
        File.WriteAllText(data, "existing");
        Assert.Throws<IOException>(() => AppDataFolder.PreparePortableDirectory(data));
        Assert.Equal("existing", File.ReadAllText(data));
    }

    [Fact]
    public void MigrateLegacyData_MovesTheOldFolder()
    {
        Directory.CreateDirectory(Legacy);
        File.WriteAllText(Path.Combine(Legacy, "connections.json"), "{}");

        var moved = AppDataFolder.MigrateLegacyData(Legacy, Current);

        Assert.True(moved);
        Assert.False(Directory.Exists(Legacy));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(Current, "connections.json")));
    }

    [Fact]
    public void MigrateLegacyData_LeavesAnExistingNewFolderAlone()
    {
        Directory.CreateDirectory(Legacy);
        File.WriteAllText(Path.Combine(Legacy, "connections.json"), "old");
        Directory.CreateDirectory(Current);
        File.WriteAllText(Path.Combine(Current, "connections.json"), "new");

        var moved = AppDataFolder.MigrateLegacyData(Legacy, Current);

        Assert.False(moved);
        Assert.Equal("new", File.ReadAllText(Path.Combine(Current, "connections.json")));
        Assert.True(Directory.Exists(Legacy));
    }

    [Fact]
    public void MigrateLegacyData_WithoutOldFolder_DoesNothing()
    {
        var moved = AppDataFolder.MigrateLegacyData(Legacy, Current);

        Assert.False(moved);
        Assert.False(Directory.Exists(Current));
    }
}
