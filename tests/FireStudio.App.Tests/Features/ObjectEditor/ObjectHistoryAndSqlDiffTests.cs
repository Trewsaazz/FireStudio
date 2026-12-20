using System.IO;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Features.Welcome;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FireStudio.App.Tests.Features.ObjectEditor;

public sealed class ObjectHistoryAndSqlDiffTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"fs-objhist-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup errors.
        }
    }

    [Fact]
    public void HistoryStore_RecordsDeduplicatesCapsAndPersists()
    {
        var path = Path.Combine(_tempDir, "object-history.json");
        var store = new ObjectVersionHistoryStore(path, maxVersionsPerObject: 2);

        Assert.NotNull(store.Record("db1", DatabaseObjectType.Procedure, "P_CALC", "CREATE PROCEDURE P_CALC AS BEGIN END"));
        Assert.Null(store.Record("db1", DatabaseObjectType.Procedure, "P_CALC", "CREATE PROCEDURE P_CALC AS BEGIN END"));
        Assert.NotNull(store.Record("db1", DatabaseObjectType.Procedure, "P_CALC", "CREATE PROCEDURE P_CALC AS BEGIN SUSPEND; END"));
        Assert.NotNull(store.Record("db1", DatabaseObjectType.Procedure, "P_CALC", "CREATE PROCEDURE P_CALC AS BEGIN EXIT; END"));

        var reloaded = new ObjectVersionHistoryStore(path, maxVersionsPerObject: 2);
        var list = reloaded.List("db1", DatabaseObjectType.Procedure, "P_CALC");
        Assert.Equal(2, list.Count);
        Assert.Contains("EXIT", list[0].DdlScript, StringComparison.Ordinal);

        reloaded.Clear("db1", DatabaseObjectType.Procedure, "P_CALC");
        Assert.Empty(reloaded.List("db1", DatabaseObjectType.Procedure, "P_CALC"));
    }

    [Fact]
    public void TextLineDiff_ComputesAddedRemovedAndUnchangedLines()
    {
        var left = "SELECT 1\nFROM RDB$DATABASE\nWHERE 1 = 1";
        var right = "SELECT 1\nSELECT 2\nFROM RDB$DATABASE";

        var lines = TextLineDiff.Compare(left, right);
        var (added, removed, unchanged) = TextLineDiff.Summarize(lines);

        Assert.Equal(1, added);
        Assert.Equal(1, removed);
        Assert.Equal(2, unchanged);
    }

    [Fact]
    public void SqlTextCompareViewModel_SwapsAndFiltersDifferences()
    {
        string? copied = null;
        var items = new[]
        {
            new SqlTabCompareItem("1", "SQL 1", "SELECT 1\nFROM A"),
            new SqlTabCompareItem("2", "SQL 2", "SELECT 1\nFROM B"),
        };

        var vm = new SqlTextCompareViewModel(items, text => copied = text);
        Assert.Equal(3, vm.DiffLines.Count);

        vm.ShowOnlyDifferences = true;
        Assert.Equal(2, vm.DiffLines.Count);
        Assert.All(vm.DiffLines, l => Assert.NotEqual(TextDiffKind.Unchanged, l.Kind));

        vm.SwapCommand.Execute(null);
        Assert.Equal("SQL 2", vm.LeftItem?.Title);
        Assert.Equal("SQL 1", vm.RightItem?.Title);

        vm.CopyUnifiedDiffCommand.Execute(null);
        Assert.NotNull(copied);
        Assert.Contains("--- SQL 2", copied, StringComparison.Ordinal);
        Assert.Contains("+++ SQL 1", copied, StringComparison.Ordinal);
    }

    [Fact]
    public void SetupWizard_AutoSnapshotObjectHistory_PersistsAndResetsOnStep2Default()
    {
        var settingsPath = Path.Combine(_tempDir, "settings.json");
        var store = new SettingsStore(settingsPath, NullLogger<SettingsStore>.Instance);
        var wizard = new SetupWizardViewModel(store);

        Assert.True(wizard.AutoSnapshotObjectHistory);

        wizard.AutoSnapshotObjectHistory = false;
        Assert.False(store.Current.AutoSnapshotObjectHistory);

        wizard.CurrentStep = 2;
        wizard.UseDefaultCommand.Execute(null);
        Assert.True(wizard.AutoSnapshotObjectHistory);
        Assert.True(store.Current.AutoSnapshotObjectHistory);
    }
}
