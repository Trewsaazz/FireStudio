using FireStudio.App.Connections;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.ObjectEditor;

public class GeneratorEditorViewModelTests
{
    private readonly FakeSession _session = new();
    private readonly ActiveConnection _connection;

    public GeneratorEditorViewModelTests()
    {
        _connection = new ActiveConnection(_session, null);
        _session.Definitions["ORDER_NUMBERS"] = new GeneratorDefinition
        {
            Name = "ORDER_NUMBERS",
            Description = "Order numbers",
            CurrentValue = 100,
            InitialValue = 1,
            Increment = 5,
        };
    }

    private async Task<GeneratorEditorViewModel> Existing()
    {
        var editor = new GeneratorEditorViewModel(_connection, "employee.fdb", "ORDER_NUMBERS");
        await editor.LoadAsync();
        return editor;
    }

    [Fact]
    public async Task New_HasNothingToRunUntilItHasAName()
    {
        var editor = new GeneratorEditorViewModel(_connection, "employee.fdb", name: null);
        await editor.LoadAsync();

        Assert.True(editor.IsNew);
        Assert.False(editor.HasChanges);
        Assert.False(editor.ApplyCommand.CanExecute(null));
        Assert.Equal("New generator", editor.HeaderName);
        Assert.Equal("New generator (employee.fdb)", editor.Title);
    }

    [Fact]
    public async Task New_CreatesTheSequenceWithItsDescription()
    {
        var editor = new GeneratorEditorViewModel(_connection, "employee.fdb", name: null);
        await editor.LoadAsync();
        editor.NewName = "invoice_numbers";
        editor.CurrentValue = 0;
        editor.Increment = 1;
        editor.Description = "Invoices";

        Assert.Equal(
            "create sequence \"INVOICE_NUMBERS\" start with 1 increment by 1;" + Environment.NewLine + Environment.NewLine
            + "comment on sequence \"INVOICE_NUMBERS\" is 'Invoices';",
            editor.Script);
        Assert.True(editor.ApplyCommand.CanExecute(null));
    }

    [Fact]
    public async Task New_OnOds12_UsesCurrentValueAsStartWith()
    {
        _session.Details = new DatabaseDetails
        {
            ServerVersion = "WI-V3.0.12.33787 Firebird 3.0",
            OdsMajor = 12,
            OdsMinor = 0,
            PageSize = 8192,
            SqlDialect = 3,
        };
        var editor = new GeneratorEditorViewModel(_connection, "legacy.fdb", name: null);
        await editor.LoadAsync();
        editor.NewName = "invoice_numbers";
        editor.CurrentValue = 0;
        editor.Increment = 1;

        Assert.Equal("create sequence \"INVOICE_NUMBERS\" start with 0 increment by 1;", editor.Script);
    }

    [Fact]
    public async Task Existing_LoadsItsDefinitionWithNothingToRun()
    {
        var editor = await Existing();

        Assert.Equal(100, editor.CurrentValue);
        Assert.Equal(5, editor.Increment);
        Assert.Equal("Order numbers", editor.Description);
        Assert.False(editor.HasChanges);
        Assert.Equal("ORDER_NUMBERS", editor.HeaderName);
        Assert.Equal("Generator · employee.fdb", editor.Caption);
    }

    [Fact]
    public async Task Existing_RunsOnlyWhatChanged()
    {
        var editor = await Existing();

        editor.CurrentValue = 250;
        editor.Description = string.Empty;

        Assert.Equal(
            "set generator \"ORDER_NUMBERS\" to 250;" + Environment.NewLine + Environment.NewLine
            + "comment on sequence \"ORDER_NUMBERS\" is null;",
            editor.Script);
    }

    [Fact]
    public async Task Apply_RunsEveryStatementInOneTransaction_ThenReloads()
    {
        var editor = await Existing();
        var applied = 0;
        editor.Applied += (_, _) => applied++;
        editor.Increment = 10;
        var describes = _session.DescribeCalls;

        await editor.ApplyCommand.ExecuteAsync(null);

        var transaction = Assert.IsType<FakeTransaction>(_session.LastTransaction);
        Assert.Equal(["alter sequence \"ORDER_NUMBERS\" increment by 10"], transaction.ExecutedSql);
        Assert.True(transaction.Committed);
        Assert.Equal(1, applied);
        Assert.Equal(describes + 1, _session.DescribeCalls);
        Assert.NotNull(editor.StatusText);
    }

    [Fact]
    public async Task Apply_WhenFirebirdRejectsIt_ShowsWhyAndRollsBack()
    {
        var editor = await Existing();
        editor.Increment = 0;
        _session.TransactionFailure = new CoreException("INCREMENT BY 0 is an illegal option", CoreErrorKind.Database);

        await editor.ApplyCommand.ExecuteAsync(null);

        Assert.Equal("INCREMENT BY 0 is an illegal option", editor.ErrorMessage);
        Assert.False(_session.LastTransaction!.Committed);
        Assert.True(editor.HasChanges);
    }

    [Fact]
    public async Task Revert_PutsTheFormBack()
    {
        var editor = await Existing();
        editor.CurrentValue = 1;

        await editor.RevertCommand.ExecuteAsync(null);

        Assert.Equal(100, editor.CurrentValue);
        Assert.False(editor.HasChanges);
    }

    [Fact]
    public async Task Load_MissingObject_ShowsTheError()
    {
        var editor = new GeneratorEditorViewModel(_connection, "employee.fdb", "GONE");

        await editor.LoadAsync();

        Assert.Contains("GONE", editor.ErrorMessage);
    }
}
