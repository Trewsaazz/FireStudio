using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Connections;

public sealed class SavedConnectionsTests : IDisposable
{
    private readonly TempSavedConnections _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Add_PersistsImmediatelyAndRaisesEvent()
    {
        var connection = TestData.Saved();
        SavedConnection? added = null;
        _temp.Saved.Added += (_, c) => added = c;

        _temp.Saved.Add(connection);

        Assert.Same(connection, added);
        Assert.Equal(connection, Assert.Single(_temp.Store.Load()));
    }

    [Fact]
    public void Remove_PersistsImmediatelyAndRaisesEvent()
    {
        var keep = TestData.Saved("Keep");
        var drop = TestData.Saved("Drop");
        _temp.Saved.Add(keep);
        _temp.Saved.Add(drop);
        SavedConnection? removed = null;
        _temp.Saved.Removed += (_, c) => removed = c;

        _temp.Saved.Remove(drop);

        Assert.Same(drop, removed);
        Assert.Equal("Keep", Assert.Single(_temp.Store.Load()).Name);
    }

    [Fact]
    public void SavedConnections_SurviveARestart()
    {
        _temp.Saved.Add(TestData.Saved("Employee"));

        var reloaded = new SavedConnections(_temp.Store, NullLogger<SavedConnections>.Instance);

        Assert.Equal("Employee", Assert.Single(reloaded.Items).Name);
    }

    [Fact]
    public void Find_ReturnsConnectionById()
    {
        var connection = TestData.Saved();
        _temp.Saved.Add(connection);

        Assert.Same(connection, _temp.Saved.Find(connection.Id));
        Assert.Null(_temp.Saved.Find(Guid.NewGuid()));
    }

    [Fact]
    public void ToSettings_UsesThePasswordGivenAndNoHostForLocalFiles()
    {
        var local = TestData.Saved(database: @"C:\Data\stock.fdb", host: "");

        var settings = local.ToSettings("secret");

        Assert.Equal(string.Empty, settings.Host);
        Assert.Equal(@"C:\Data\stock.fdb", settings.Database);
        Assert.Equal("secret", settings.Password);
    }

    private sealed class TestListFile(string path)
        : JsonListFile<string>(path, "items", NullLogger.Instance, retryDelayMs: 1);

    [Fact]
    public void LockedFile_LoadsEmptyAsReadOnly_AndDoesNotOverwriteOnSave()
    {
        var path = Path.Combine(Path.GetTempPath(), $"firestudio-locked-{Guid.NewGuid():N}.json");
        const string original = """{ "version": 1, "items": ["keep"] }""";
        File.WriteAllText(path, original);
        try
        {
            var store = new TestListFile(path);
            using (var locker = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Empty(store.Load());
                Assert.True(store.IsReadOnly);
                Assert.True(store.TrySave(["overwrite"]));
            }

            Assert.Equal(original, File.ReadAllText(path));
            Assert.False(File.Exists(path + ".bad"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Add_WhenStoreFileIsUnwritableDirectory_DoesNotThrow()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"firestudio-unwritable-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var store = new ConnectionStore(directory, NullLogger<ConnectionStore>.Instance);
            var saved = new SavedConnections(store, NullLogger<SavedConnections>.Instance);

            saved.Add(TestData.Saved("Blocked"));

            Assert.Single(saved.Items);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
