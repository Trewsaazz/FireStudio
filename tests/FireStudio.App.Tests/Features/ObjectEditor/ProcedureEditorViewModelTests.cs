using FireStudio.App.Connections;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.ObjectEditor;

public sealed class ProcedureEditorViewModelTests
{
    [Fact]
    public async Task NewProcedure_BuildsCreateStatementAndComment()
    {
        var editor = new ProcedureEditorViewModel(new ActiveConnection(new FakeSession(), null), "employee.fdb", name: null);
        await editor.LoadAsync();

        Assert.False(editor.HasChanges);
        editor.NewName = "add_bonus";
        editor.AddInputCommand.Execute(null);
        editor.Inputs[0].Name = "emp_no";
        editor.Inputs[0].DataType = "integer";
        editor.Inputs[0].NotNull = true;
        editor.Inputs[0].DefaultValue = "1";
        editor.AddOutputCommand.Execute(null);
        editor.Outputs[0].Name = "new_salary";
        editor.Outputs[0].DataType = "numeric(10,2)";
        editor.SqlSecurity = "DEFINER";
        editor.Body = "begin\n  new_salary = :emp_no * 100;\n  suspend;\nend";
        editor.Description = "Computes bonus";

        Assert.True(editor.HasChanges);
        Assert.Contains("create procedure \"ADD_BONUS\"", editor.Script);
        Assert.Contains("\"EMP_NO\" integer not null default 1", editor.Script);
        Assert.Contains("\"NEW_SALARY\" numeric(10,2)", editor.Script);
        Assert.Contains("sql security definer", editor.Script);
        Assert.Contains("comment on procedure \"ADD_BONUS\" is 'Computes bonus'", editor.Script);
    }

    [Fact]
    public async Task LoadedProcedure_NormalizesCrlfAndDetectsBodyAndParameterChanges()
    {
        var session = new FakeSession();
        session.Definitions["CUSTOMER_TOTAL"] = new ProcedureDefinition
        {
            Name = "CUSTOMER_TOTAL",
            Description = "Totals",
            Inputs = [new ProcedureParameter { Name = "CUSTOMER_ID", DataType = "INTEGER", NotNull = false, DefaultValue = string.Empty }],
            Outputs = [new ProcedureParameter { Name = "TOTAL", DataType = "NUMERIC(18,2)", NotNull = false, DefaultValue = string.Empty }],
            Source = "begin\n    suspend;\nend",
            EngineName = string.Empty,
            Entrypoint = string.Empty,
            SqlSecurity = string.Empty,
        };
        var editor = new ProcedureEditorViewModel(new ActiveConnection(session, null), "employee.fdb", "CUSTOMER_TOTAL");
        await editor.LoadAsync();

        Assert.False(editor.HasChanges);
        editor.Body = "begin\r\n    suspend;\r\nend";
        Assert.False(editor.HasChanges);

        editor.Body = "begin\r\n    total = 0;\r\n    suspend;\r\nend";
        Assert.True(editor.HasChanges);
        Assert.Contains("create or alter procedure \"CUSTOMER_TOTAL\"", editor.Script);
        Assert.DoesNotContain("comment on procedure", editor.Script);
    }

    [Fact]
    public async Task ExternalProcedure_KeepsBodyReadOnlyAndAllowsComment()
    {
        var session = new FakeSession();
        session.Definitions["EXT_PROC"] = new ProcedureDefinition
        {
            Name = "EXT_PROC",
            Description = string.Empty,
            Inputs = [],
            Outputs = [],
            Source = string.Empty,
            EngineName = "UDR",
            Entrypoint = "my_udr!proc",
            SqlSecurity = string.Empty,
        };
        var editor = new ProcedureEditorViewModel(new ActiveConnection(session, null), "employee.fdb", "EXT_PROC");
        await editor.LoadAsync();

        Assert.True(editor.IsExternal);
        Assert.False(editor.CanEditBody);
        Assert.False(editor.HasChanges);

        editor.Description = "External";
        Assert.True(editor.HasChanges);
        Assert.Equal("comment on procedure \"EXT_PROC\" is 'External';", editor.Script);
    }

    [Fact]
    public async Task ApplyFailure_MapsLineAndColumnInsideBody_AndRaisesErrorPositionFound()
    {
        var session = new FakeSession
        {
            TransactionFailure = new CoreException("Dynamic SQL Error\n-SQL error code = -104\n-Token unknown - line 4, column 3\n-oops", CoreErrorKind.Database),
        };
        var editor = new ProcedureEditorViewModel(new ActiveConnection(session, null), "employee.fdb", name: null);
        await editor.LoadAsync();
        editor.NewName = "broken";
        editor.Body = "begin\r\n  oops;\r\nend";

        int? reported = null;
        editor.ErrorPositionFound += (_, offset) => reported = offset;

        await editor.ApplyCommand.ExecuteAsync(null);

        Assert.NotNull(editor.ErrorMessage);
        Assert.NotNull(reported);
        // Line 1: create procedure "BROKEN"
        // Line 2: as
        // Line 3: begin
        // Line 4:   oops;  -> col 3 is 'o' in oops
        Assert.Equal(editor.Body.IndexOf("oops", StringComparison.Ordinal), reported);
    }
}
