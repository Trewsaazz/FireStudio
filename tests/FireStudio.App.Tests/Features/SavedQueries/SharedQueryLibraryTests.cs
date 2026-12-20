using System.IO;
using FireStudio.App.Features.SavedQueries;

namespace FireStudio.App.Tests.Features.SavedQueries;

public sealed class SharedQueryLibraryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"firestudio-shared-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void CreateSaveConflictAndDelete_HandleDiskChangesCleanly()
    {
        Directory.CreateDirectory(_root);
        var config = new SharedLibraryConfig(Guid.NewGuid(), "Team", _root);
        var lib = new SharedQueryLibrary(config);

        var created = lib.Create(new SavedQuery
        {
            Id = Guid.NewGuid(),
            Title = "Active Users",
            Sql = "select mon$user from mon$attachments",
            Folder = "Monitoring",
        });
        Assert.False(lib.IsOffline);
        Assert.True(File.Exists(created.FilePath));
        Assert.Equal("Monitoring", created.Query.Folder);

        // External edit triggers conflict resolution.
        File.WriteAllText(created.FilePath!, "-- @title: External Title\n\nselect 2 from rdb$database\n");
        var reloaded = lib.Save(created, created.Query with { Title = "My Edit" }, () => SharedConflictResolution.ReloadExternal, out var wasReloaded);
        Assert.True(wasReloaded);
        Assert.Equal("External Title", reloaded!.Query.Title);

        // SaveAsCopy creates a second file instead of overwriting external edits.
        File.WriteAllText(reloaded.FilePath!, "-- @title: External Title 2\n\nselect 3 from rdb$database\n");
        var copy = lib.Save(reloaded, reloaded.Query with { Title = "My Copy" }, () => SharedConflictResolution.SaveAsCopy, out wasReloaded);
        Assert.False(wasReloaded);
        Assert.NotNull(copy);
        Assert.Equal(2, lib.Entries.Count);

        Assert.True(lib.Delete(copy));
        Assert.Single(lib.Entries);
    }

    [Fact]
    public void MissingFolder_MarksOfflineAndRecoversOnRetry()
    {
        var missing = Path.Combine(_root, "offline-share");
        var lib = new SharedQueryLibrary(new SharedLibraryConfig(Guid.NewGuid(), "Offline", missing));
        lib.Reload();
        Assert.True(lib.IsOffline);
        Assert.Empty(lib.Entries);

        Directory.CreateDirectory(missing);
        File.WriteAllText(Path.Combine(missing, "ping.sql"), "select 1 from rdb$database");
        lib.Reload();
        Assert.False(lib.IsOffline);
        Assert.Single(lib.Entries);
    }

    [Fact]
    public async Task Watcher_DebouncesExternalChangesAndIgnoresSelfWrites()
    {
        Directory.CreateDirectory(_root);
        var lib = new SharedQueryLibrary(new SharedLibraryConfig(Guid.NewGuid(), "Team", _root));
        var events = 0;
        using var signal = new ManualResetEventSlim(false);
        using var watcher = new SharedLibraryWatcher(lib, action => action(), () =>
        {
            Interlocked.Increment(ref events);
            signal.Set();
        }, debounceMs: 50);

        lib.Create(new SavedQuery { Id = Guid.NewGuid(), Title = "Self", Sql = "select 1 from rdb$database" });
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.Equal(0, events);

        File.WriteAllText(Path.Combine(_root, "external.sql"), "select 2 from rdb$database");
        Assert.True(signal.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.True(events >= 1);
    }
}
