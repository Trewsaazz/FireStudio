using System.IO;
using FireStudio.App.Features.SavedQueries;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SavedQueries;

public sealed class SavedQueryStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"firestudio-sq-store-{Guid.NewGuid():N}");

    private string FilePath => Path.Combine(_directory, "saved-queries.json");

    private SavedQueryStore Open() => new(FilePath, NullLogger<SavedQueryStore>.Instance);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void AddUpdateDuplicateRemove_PersistAcrossReloads()
    {
        var store = Open();
        var now = DateTimeOffset.UtcNow;
        var added = store.Add(new SavedQuery
        {
            Id = Guid.NewGuid(),
            Title = "  Active Transactions  ",
            Description = "  Checks OIT/OAT  ",
            Sql = "select * from mon$transactions where mon$transaction_id = :tx_id",
            Folder = "Diagnostics\\Transactions/",
            Tags = ["mon", "tx", "MON"],
            Parameters = [new SavedQueryParameter("tx_id", "Transaction ID", "integer", "1")],
            IsPinned = true,
            CreatedUtc = now,
            UpdatedUtc = now,
        });

        Assert.Equal("Active Transactions", added.Title);
        Assert.Equal("Checks OIT/OAT", added.Description);
        Assert.Equal("Diagnostics/Transactions", added.Folder);
        Assert.Equal(["mon", "tx"], added.Tags);
        Assert.Single(added.Parameters);

        var reloaded = Open();
        var loaded = Assert.Single(reloaded.Queries);
        Assert.Equal(added.Id, loaded.Id);
        Assert.Equal("Transaction ID", loaded.Parameters[0].Description);
        Assert.True(loaded.IsPinned);

        var updated = reloaded.Update(loaded with { Title = "Updated TX" });
        Assert.NotNull(updated);
        Assert.Equal("Updated TX", Open().Queries[0].Title);

        var copy = reloaded.Duplicate(loaded.Id);
        Assert.NotNull(copy);
        Assert.NotEqual(loaded.Id, copy.Id);
        Assert.False(copy.IsPinned);
        Assert.Equal(2, Open().Queries.Count);

        Assert.True(reloaded.Remove(loaded.Id));
        Assert.Single(Open().Queries);
    }

    [Fact]
    public void RenameAndDeleteFolder_KeepQueriesSafe()
    {
        var store = Open();
        var now = DateTimeOffset.UtcNow;
        store.Add(new SavedQuery { Id = Guid.NewGuid(), Title = "Q1", Sql = "select 1 from rdb$database", Folder = "Ops/Daily", CreatedUtc = now, UpdatedUtc = now });
        store.Add(new SavedQuery { Id = Guid.NewGuid(), Title = "Q2", Sql = "select 2 from rdb$database", Folder = "Ops", CreatedUtc = now, UpdatedUtc = now });

        Assert.Equal(2, store.RenameFolder("Ops", "Admin"));
        Assert.Contains(store.Queries, q => q.Title == "Q1" && q.Folder == "Admin/Daily");
        Assert.Contains(store.Queries, q => q.Title == "Q2" && q.Folder == "Admin");

        Assert.Equal(2, store.DeleteFolder("Admin"));
        Assert.Contains(store.Queries, q => q.Title == "Q1" && q.Folder == "Daily");
        Assert.Contains(store.Queries, q => q.Title == "Q2" && q.Folder == string.Empty);
    }

    [Fact]
    public void SharedLibraryConfigs_RoundTrip_AndDamagedFileIsQuarantined()
    {
        var store = Open();
        var lib = new SharedLibraryConfig(Guid.NewGuid(), "Team DBA", @"C:\team\queries", IsReadOnly: true);
        store.AddSharedLibrary(lib);
        Assert.Single(Open().SharedLibraries);

        store.UpdateSharedLibrary(lib with { IsReadOnly = false });
        Assert.False(Open().SharedLibraries[0].IsReadOnly);

        Assert.True(store.RemoveSharedLibrary(lib.Id));
        Assert.Empty(Open().SharedLibraries);

        Directory.CreateDirectory(_directory);
        File.WriteAllText(FilePath, "{ bad json");
        var recovered = Open();
        Assert.Empty(recovered.Queries);
        Assert.True(File.Exists(FilePath + ".bad"));
    }
}
