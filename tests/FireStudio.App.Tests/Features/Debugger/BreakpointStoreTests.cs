using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Tests.Support;

namespace FireStudio.App.Tests.Features.Debugger;

public sealed class BreakpointStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"firestudio-breakpoints-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    private string File_ => Path.Combine(_folder, "breakpoints.json");

    private static ActiveConnection Saved(Guid id) => new(new FakeSession(), id);

    [Fact]
    public void Lines_AreKeptSortedWithoutDuplicates_AndANoneEmptiesTheRoutine()
    {
        var store = new BreakpointStore(null);
        var connection = Saved(Guid.NewGuid());

        store.Set(connection, "PROCEDURE:A", [9, 3, 3, 0, -2, 5]);
        Assert.Equal([3, 5, 9], store.Get(connection, "PROCEDURE:A"));

        store.Set(connection, "PROCEDURE:A", []);
        Assert.Empty(store.Get(connection, "PROCEDURE:A"));
    }

    [Fact]
    public void SavedConnections_KeepTheirBreakpointsInTheFile_PerRoutineAndPerConnection()
    {
        var first = Saved(Guid.NewGuid());
        var second = Saved(Guid.NewGuid());
        var store = new BreakpointStore(File_);
        store.Set(first, BreakpointStore.KeyOf("PROCEDURE", "ADD_ORDER"), [4, 12]);
        store.Set(first, BreakpointStore.KeyOf("TRIGGER", "ADD_ORDER"), [2]);
        store.Set(second, BreakpointStore.KeyOf("PROCEDURE", "ADD_ORDER"), [7]);

        var reloaded = new BreakpointStore(File_);
        Assert.Equal([4, 12], reloaded.Get(first, "PROCEDURE:ADD_ORDER"));
        Assert.Equal([2], reloaded.Get(first, "TRIGGER:ADD_ORDER"));
        Assert.Equal([7], reloaded.Get(second, "PROCEDURE:ADD_ORDER"));
        Assert.Empty(reloaded.Get(Saved(Guid.NewGuid()), "PROCEDURE:ADD_ORDER"));
    }

    [Fact]
    public void AConnectionThatWasNeverSaved_KeepsItsBreakpointsInMemoryOnly()
    {
        var unsaved = new ActiveConnection(new FakeSession(), savedConnectionId: null);
        var store = new BreakpointStore(File_);
        store.Set(unsaved, "PROCEDURE:A", [3]);

        Assert.Equal([3], store.Get(unsaved, "PROCEDURE:A"));
        Assert.False(File.Exists(File_));
    }

    [Fact]
    public void ADamagedFile_IsMovedAsideAndTheStoreStartsEmpty()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(File_, "{ not json");

        var store = new BreakpointStore(File_);

        Assert.Empty(store.Get(Saved(Guid.NewGuid()), "PROCEDURE:A"));
        Assert.True(File.Exists(File_ + ".bad"));
        Assert.False(File.Exists(File_));
    }

    [Fact]
    public void LegacyPlainLineArrays_UpgradeOnLoad_AndMetadataRoundTrips()
    {
        var id = Guid.NewGuid();
        var connection = Saved(id);
        Directory.CreateDirectory(_folder);
        File.WriteAllText(File_, $$"""
            {
              "{{id:N}}": {
                "PROCEDURE:OLD": [2, 5]
              }
            }
            """);

        var upgraded = new BreakpointStore(File_);
        Assert.Equal([2, 5], upgraded.Get(connection, "PROCEDURE:OLD"));
        Assert.All(upgraded.GetBreakpoints(connection, "PROCEDURE:OLD"), b => Assert.True(b.IsPlain));

        var rich = new Breakpoint(7, Enabled: false, Condition: "x > 3", HitCount: 2, LogMessage: "x={x}");
        upgraded.SetBreakpoints(connection, BreakpointStore.KeyOf("FUNCTION", "F", "PKG"), [rich]);
        var reloaded = new BreakpointStore(File_);
        Assert.Equal([rich], reloaded.GetBreakpoints(connection, "PACKAGE:PKG.FUNCTION:F"));
    }
}
