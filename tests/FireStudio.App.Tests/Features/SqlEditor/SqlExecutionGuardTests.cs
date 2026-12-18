using FireStudio.App.Connections;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class SqlExecutionGuardTests
{
    [Fact]
    public void CheckSafety_DetectsUnguardedDmlAndProductionDrop()
    {
        var deleteAll = SqlScript.Split("delete from CUSTOMERS");
        var updateWithWhere = SqlScript.Split("update CUSTOMERS set NAME = 'A' where ID = 1");
        var updateSubqueryWhere = SqlScript.Split("update CUSTOMERS set NAME = (select NAME from OTHER where ID = 1)");
        var dropTable = SqlScript.Split("drop table CUSTOMERS");
        var dropDatabase = SqlScript.Split("drop database;");

        Assert.Equal(SqlSafetyWarningKind.UnguardedDml,
            SqlExecutionGuard.CheckSafety(deleteAll, isProduction: false, warnUnsafeDml: true).Kind);
        Assert.Equal(SqlSafetyWarningKind.None,
            SqlExecutionGuard.CheckSafety(deleteAll, isProduction: false, warnUnsafeDml: false).Kind);
        Assert.Equal(SqlSafetyWarningKind.ProductionUnguardedDml,
            SqlExecutionGuard.CheckSafety(deleteAll, isProduction: true, warnUnsafeDml: false).Kind);

        Assert.Equal(SqlSafetyWarningKind.None,
            SqlExecutionGuard.CheckSafety(updateWithWhere, isProduction: true, warnUnsafeDml: true).Kind);
        Assert.Equal(SqlSafetyWarningKind.UnguardedDml,
            SqlExecutionGuard.CheckSafety(updateSubqueryWhere, isProduction: false, warnUnsafeDml: true).Kind);

        Assert.Equal(SqlSafetyWarningKind.None,
            SqlExecutionGuard.CheckSafety(dropTable, isProduction: false, warnUnsafeDml: true).Kind);
        Assert.Equal(SqlSafetyWarningKind.ProductionDrop,
            SqlExecutionGuard.CheckSafety(dropTable, isProduction: true, warnUnsafeDml: true).Kind);
        Assert.Equal(SqlSafetyWarningKind.None,
            SqlExecutionGuard.CheckSafety(dropDatabase, isProduction: true, warnUnsafeDml: true).Kind);
    }

    [Fact]
    public void ExtractAndApplyParameters_ReplacesNamedParams_AndSkipsPsqlDefinitions()
    {
        var dml = SqlScript.Split("select * from CUSTOMERS where ID = :id and NAME = :name or ID = :ID");
        var names = SqlExecutionGuard.ExtractNamedParameters(dml);
        Assert.Equal(["id", "name"], names);

        var applied = SqlExecutionGuard.ApplyParameters(dml[0].Text, new Dictionary<string, SqlParameterValue>(StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = new("42", false),
            ["name"] = new("O'Brien", false),
        });
        Assert.Equal("select * from CUSTOMERS where ID = 42 and NAME = 'O''Brien' or ID = 42", applied);

        var proc = SqlScript.Split("create procedure P as begin select 1 from RDB$DATABASE into :x; end");
        Assert.Empty(SqlExecutionGuard.ExtractNamedParameters(proc));
    }

    [Fact]
    public async Task RunAsync_PromptsAndRemembersParameters_AndHonorsSafetyConfirmation()
    {
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var session = new FakeSession();
        var editorSession = new FakeSession();
        session.Another = editorSession;
        var active = connections.Add(session);
        var dialogs = new FakeDialogService();

        using var editor = new SqlEditorViewModel(connections, active, "sales.fdb", 1, dialogs);

        // 1. Unsafe DELETE without WHERE cancelled by user (ChooseAnswers empty -> null).
        editor.Text = "delete from CUSTOMERS";
        await editor.RunCommand.ExecuteAsync(null);
        Assert.Single(dialogs.Chosen);
        Assert.Empty(editorSession.ExecutedSql);

        // 2. Named parameter prompt -> remembers last values on second run.
        var capturedInputs = new List<IReadOnlyList<SqlParameterInput>>();
        dialogs.PromptSqlParametersHandler = inputs =>
        {
            capturedInputs.Add(inputs);
            return new Dictionary<string, SqlParameterValue>(StringComparer.OrdinalIgnoreCase)
            {
                ["id"] = new("7", false),
            };
        };

        editor.Text = "select * from CUSTOMERS where ID = :id";
        await editor.RunCommand.ExecuteAsync(null);
        Assert.Single(editorSession.ExecutedSql);
        Assert.Contains("ID = 7", editorSession.ExecutedSql[0]);

        await editor.RunCommand.ExecuteAsync(null);
        Assert.Equal("7", capturedInputs[1][0].InitialValue);
    }
}
