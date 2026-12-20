using System.IO;
using System.IO.Compression;
using FireStudio.App.Features.SavedQueries;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SavedQueries;

public sealed class QueryBundleSerializerTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"firestudio-bundle-{Guid.NewGuid():N}");

    public QueryBundleSerializerTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExportAndImport_RoundTripAndApplyDuplicatePolicies(bool useZip)
    {
        var store = new SavedQueryStore(Path.Combine(_directory, "saved-queries.json"), NullLogger<SavedQueryStore>.Instance);
        var now = DateTimeOffset.UtcNow;
        var q1 = store.Add(new SavedQuery
        {
            Id = Guid.NewGuid(),
            Title = "Table List",
            Description = "Lists user tables",
            Sql = "select rdb$relation_name from rdb$relations",
            Folder = "Schema",
            Tags = ["schema"],
            CreatedUtc = now,
            UpdatedUtc = now,
        });
        var q2 = new SavedQuery
        {
            Id = Guid.NewGuid(),
            Title = "New Query",
            Sql = "select 1 from rdb$database",
            Folder = "Misc",
            CreatedUtc = now,
            UpdatedUtc = now,
        };

        var bundlePath = Path.Combine(_directory, useZip ? "bundle.zip" : "bundle.json");
        if (useZip)
            QueryBundleSerializer.ExportZip(bundlePath, [q1, q2]);
        else
            QueryBundleSerializer.ExportJson(bundlePath, [q1, q2]);

        var imported = useZip
            ? QueryBundleSerializer.ImportZip(bundlePath)
            : QueryBundleSerializer.ImportJson(bundlePath);

        Assert.Equal(2, imported.Count);

        var skipResult = QueryBundleSerializer.ApplyImport(store, imported, BundleDuplicatePolicy.Skip);
        Assert.Equal(1, skipResult.Added);
        Assert.Equal(1, skipResult.Skipped);

        var overwriteResult = QueryBundleSerializer.ApplyImport(store, imported, BundleDuplicatePolicy.Overwrite);
        Assert.Equal(2, overwriteResult.Updated);

        var keepBothResult = QueryBundleSerializer.ApplyImport(store, imported, BundleDuplicatePolicy.KeepBoth);
        Assert.Equal(2, keepBothResult.Added);
        Assert.Equal(4, store.Queries.Count);
    }

    [Fact]
    public void ImportZip_RejectsZipSlipTraversal()
    {
        var zipPath = Path.Combine(_directory, "evil.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("../evil.sql");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("select 1 from rdb$database");
        }

        Assert.Throws<InvalidOperationException>(() => QueryBundleSerializer.ImportZip(zipPath));
    }
}
