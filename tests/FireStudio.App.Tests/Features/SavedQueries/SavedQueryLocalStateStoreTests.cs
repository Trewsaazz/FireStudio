using System.IO;
using FireStudio.App.Features.SavedQueries;
using FireStudio.App.Features.SqlEditor;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SavedQueries;

public sealed class SavedQueryLocalStateStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"firestudio-sq-local-{Guid.NewGuid():N}");

    private string FilePath => Path.Combine(_directory, "saved-queries-local.json");

    private SavedQueryLocalStateStore Open() => new(FilePath, NullLogger<SavedQueryLocalStateStore>.Instance);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void RecordRunAndPinOverride_PersistAcrossReloads()
    {
        var store = Open();
        var key = "shared:lib1:diag.sql";
        var now = DateTimeOffset.UtcNow;
        var paramValues = new Dictionary<string, SqlParameterValue>
        {
            ["min_rows"] = new("100", false),
        };

        store.RecordRun(key, now, paramValues);
        store.RecordRun(key, now.AddMinutes(5));
        store.SetPinnedOverride(key, true);

        var reloaded = Open().Get(key);
        Assert.Equal(2, reloaded.RunCount);
        Assert.Equal(now.AddMinutes(5), reloaded.LastRunUtc);
        Assert.True(reloaded.PinnedOverride);
        Assert.NotNull(reloaded.LastParameters);
        Assert.Equal("100", reloaded.LastParameters["min_rows"].Value);
    }

    [Fact]
    public void RecordRevision_DeduplicatesIdenticalSqlAndCapsAtMaximum()
    {
        var store = Open();
        var key = "local:1";
        var t0 = DateTimeOffset.UtcNow;

        store.RecordRevision(key, "Q", "select 1 from rdb$database", t0);
        store.RecordRevision(key, "Q", "select 1 from rdb$database", t0.AddSeconds(5));
        Assert.Single(store.Get(key).Revisions!);

        for (var i = 0; i < SavedQueryLocalStateStore.MaxRevisionsPerQuery + 5; i++)
            store.RecordRevision(key, "Q", $"select {i + 2} from rdb$database", t0.AddMinutes(i + 1));

        var revisions = Open().Get(key).Revisions!;
        Assert.Equal(SavedQueryLocalStateStore.MaxRevisionsPerQuery, revisions.Count);
        Assert.Contains("select 26", revisions[0].Sql);
    }

    [Fact]
    public void DamagedFile_IsQuarantined()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(FilePath, "{ broken");
        var store = Open();
        Assert.Equal(0, store.Get("local:1").RunCount);
        Assert.True(File.Exists(FilePath + ".bad"));
    }
}
