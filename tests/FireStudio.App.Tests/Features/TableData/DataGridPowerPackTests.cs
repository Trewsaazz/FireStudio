using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.TableData;
using FireStudio.App.Features.Welcome;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FireStudio.App.Tests.Features.TableData;

public sealed class DataGridPowerPackTests
{
    [Fact]
    public void ValueInspector_FormatsJsonXmlBinaryAndNull()
    {
        var json = ValueInspector.Inspect("PAYLOAD", "{\"a\":1,\"b\":\"hi\"}");
        Assert.Equal("JSON", json.FormatLabel);
        Assert.Contains("\n", json.FormattedText, StringComparison.Ordinal);

        var xml = ValueInspector.Inspect("DOC", "<root><item id=\"1\"/></root>");
        Assert.Equal("XML", xml.FormatLabel);
        Assert.Contains("<item id=\"1\" />", xml.FormattedText, StringComparison.Ordinal);

        var bin = ValueInspector.Inspect("RAW", new byte[] { 0xFF, 0x00, 0xAB });
        Assert.Equal("BLOB (3 B)", bin.FormatLabel);
        Assert.Equal("FF 00 AB", bin.FormattedText);

        var nil = ValueInspector.Inspect("EMPTY", null);
        Assert.Equal("NULL", nil.FormatLabel);
        Assert.Equal("NULL", nil.FormattedText);
    }

    [Fact]
    public async Task TableData_DuplicatePasteTsvAndUndoRedo_WorkTogether()
    {
        var session = new FakeSession
        {
            Query = (_, _) => new QueryResultData
            {
                Columns =
                [
                    new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer },
                    new ResultColumn { Name = "NAME", TypeName = "VARCHAR", Kind = ResultColumnKind.Text },
                ],
                Rows = [[1, "Alpha"]],
            },
        };
        session.PrimaryKeys["ITEMS"] = ["ID"];
        using var vm = new TableDataViewModel(new ActiveConnection(session, null), "db.fdb", "ITEMS", new FakeDialogService());
        await vm.LoadAsync();

        Assert.Single(vm.Rows);
        vm.SelectedRow = vm.Rows[0];

        // Duplicate row
        vm.DuplicateRowCommand.Execute(null);
        Assert.Equal(2, vm.Rows.Count);
        Assert.True(vm.Rows[1].IsNew);
        Assert.Equal("Alpha", vm.Rows[1][1]);
        Assert.True(vm.CanUndoEdit);

        // Paste TSV rows
        var pasted = vm.PasteTsvRows("10\tBeta\n11\tNULL");
        Assert.Equal(2, pasted);
        Assert.Equal(4, vm.Rows.Count);
        Assert.Null(vm.Rows[3][1]);

        // Undo paste -> back to 2 rows; Undo duplicate -> back to 1 row
        vm.UndoEditCommand.Execute(null);
        Assert.Equal(2, vm.Rows.Count);
        vm.UndoEditCommand.Execute(null);
        Assert.Single(vm.Rows);
        Assert.True(vm.CanRedoEdit);

        // Redo duplicate -> 2 rows again
        vm.RedoEditCommand.Execute(null);
        Assert.Equal(2, vm.Rows.Count);
    }

    [Fact]
    public void SetupWizardViewModel_PersistsAndResetsShowValueInspector()
    {
        var path = Path.Combine(Path.GetTempPath(), $"firestudio-b1-wizard-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SettingsStore(path, NullLogger<SettingsStore>.Instance);
            var vm = new SetupWizardViewModel(store) { CurrentStep = 2 };
            vm.ShowValueInspector = true;
            Assert.True(store.Current.ShowValueInspector);

            vm.UseDefaultCommand.Execute(null);
            Assert.False(vm.ShowValueInspector);
            Assert.False(store.Current.ShowValueInspector);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }
}
