using FireStudio.App.Connections;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Features.TableData;
using FireStudio.App.Features.Welcome;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using ICSharpCode.AvalonEdit.Document;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class EditorShellGridPolishTests : IDisposable
{
    private readonly TempSavedConnections _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void LiveKeywordCasing_AppliesUpperAndLowerOutsideStringsAndComments()
    {
        var doc = new TextDocument("select");
        Assert.True(SqlLiveKeywordCasing.TryCaseWordBeforeOffset(doc, 6, KeywordCase.Upper));
        Assert.Equal("SELECT", doc.Text);

        Assert.True(SqlLiveKeywordCasing.TryCaseWordBeforeOffset(doc, 6, KeywordCase.Lower));
        Assert.Equal("select", doc.Text);

        Assert.False(SqlLiveKeywordCasing.TryCaseWordBeforeOffset(doc, 6, KeywordCase.AsTyped));

        var stringDoc = new TextDocument("SELECT 'select");
        Assert.False(SqlLiveKeywordCasing.TryCaseWordBeforeOffset(stringDoc, stringDoc.TextLength, KeywordCase.Upper));

        var commentDoc = new TextDocument("-- select");
        Assert.False(SqlLiveKeywordCasing.TryCaseWordBeforeOffset(commentDoc, commentDoc.TextLength, KeywordCase.Upper));

        var identDoc = new TextDocument("customers");
        Assert.False(SqlLiveKeywordCasing.TryCaseWordBeforeOffset(identDoc, identDoc.TextLength, KeywordCase.Upper));
    }

    [Fact]
    public void SqlFoldingStrategy_CreatesFoldingsForBlocksCommentsAndMultiLineStatements()
    {
        var sql =
            "/* multi\nline comment */\n" +
            "BEGIN\n" +
            "  CASE WHEN 1 = 1 THEN\n" +
            "    x = 1;\n" +
            "  END\n" +
            "END\n" +
            "SELECT a,\n" +
            "  b\n" +
            "FROM t;\n" +
            "SELECT 1;";

        var doc = new TextDocument(sql);
        var foldings = SqlFoldingStrategy.CreateFoldings(doc);

        Assert.Contains(foldings, f => f.Name == "/* … */");
        Assert.Contains(foldings, f => f.Name == "BEGIN … END");
        Assert.Contains(foldings, f => f.Name == "CASE … END");
        Assert.Equal(4, foldings.Count);
    }

    [Fact]
    public async Task SingleInstanceCoordinator_ForwardsArgumentsBetweenInstances()
    {
        var channel = $"FireStudio.Test.{Guid.NewGuid():N}";
        using var primary = new SingleInstanceCoordinator(channel);
        Assert.True(primary.IsPrimaryInstance);

        var tcs = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        primary.StartListening(args => tcs.TrySetResult(args));

        using var secondary = new SingleInstanceCoordinator(channel);
        Assert.False(secondary.IsPrimaryInstance);
        Assert.True(SingleInstanceCoordinator.TryForwardArguments(channel, ["C:\\temp\\query.sql"]));

        var received = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(["C:\\temp\\query.sql"], received);
    }

    [Fact]
    public async Task TableDataViewModel_RecordFormView_NavigatesAndEditsValues()
    {
        var session = new FakeSession();
        session.PrimaryKeys["CUSTOMERS"] = ["ID"];
        session.Query = (_, _) => new QueryResultData
        {
            Columns =
            [
                new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer },
                new ResultColumn { Name = "NAME", TypeName = "VARCHAR(40)", Kind = ResultColumnKind.Text, IsNullable = true },
            ],
            Rows =
            [
                [1L, "Alice"],
                [2L, "Bob"],
            ],
        };

        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var conn = connections.Add(session);
        var vm = new TableDataViewModel(conn, "shop.fdb", "CUSTOMERS", new FakeDialogService());
        await vm.LoadAsync();

        vm.ToggleFormViewCommand.Execute(null);
        Assert.True(vm.IsFormView);
        Assert.Equal(2, vm.FormFields.Count);
        Assert.Equal("Alice", vm.FormFields[1].ValueText);

        vm.FormFields[1].ValueText = "Alicia";
        Assert.True(vm.HasChanges);
        Assert.Equal("Alicia", vm.Rows[0][1]);

        vm.NextRecordCommand.Execute(null);
        Assert.Equal("Bob", vm.FormFields[1].ValueText);

        vm.FormFields[1].SetNullCommand.Execute(null);
        Assert.Null(vm.Rows[1][1]);
        Assert.True(vm.FormFields[1].IsNull);

        vm.PreviousRecordCommand.Execute(null);
        Assert.Equal("Alicia", vm.FormFields[1].ValueText);
    }

    [Fact]
    public void SetupWizard_SyncsLiveKeywordCasingAndCodeFolding()
    {
        var wizard = new SetupWizardViewModel(_temp.Settings);
        Assert.False(wizard.EditorLiveKeywordCasing);
        Assert.True(wizard.EditorCodeFolding);

        wizard.EditorLiveKeywordCasing = true;
        wizard.EditorCodeFolding = false;
        Assert.True(_temp.Settings.Current.EditorLiveKeywordCasing);
        Assert.False(_temp.Settings.Current.EditorCodeFolding);

        wizard.CurrentStep = 2;
        wizard.UseDefaultCommand.Execute(null);
        Assert.False(wizard.EditorLiveKeywordCasing);
        Assert.True(wizard.EditorCodeFolding);
    }
}
