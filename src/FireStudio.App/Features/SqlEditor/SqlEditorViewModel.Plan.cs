using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Resources;

namespace FireStudio.App.Features.SqlEditor;

public sealed partial class SqlEditorViewModel
{
    private ExecutionPlanViewModel? _executionPlan;

    private bool CanExplainPlan() => !_isDisposed && !IsFileRun && CanRun() && _executionPlan is null;

    [RelayCommand(CanExecute = nameof(CanExplainPlan))]
    private async Task ExplainPlanAsync()
    {
        if (!CanExplainPlan() || Connection is not { } connection)
            return;

        var text = Text;
        IReadOnlyList<SqlStatement> statements;
        if (SelectionLength > 0)
        {
            statements = SelectionStart >= 0 && SelectionLength <= text.Length - SelectionStart
                ? SqlScript.SplitForPlan(text, SelectionStart, SelectionLength)
                : [];
        }
        else
        {
            var all = SqlScript.SplitForPlan(text, 0, text.Length);
            statements = SqlScript.StatementAt(all, Math.Clamp(CaretOffset, 0, text.Length)) is { } statement ? [statement] : [];
        }

        var error = statements.Count switch
        {
            0 => Strings.SqlPlan_Empty,
            > 1 => Strings.SqlPlan_Multiple,
            _ when SqlChecker.IsClientStatement(statements[0].Text) => Strings.SqlPlan_ClientCommand,
            _ => null,
        };

        var plan = new ExecutionPlanViewModel(error);
        _executionPlan = plan;
        var load = error is null ? plan.LoadAsync(connection.Checker, statements[0].Text) : Task.CompletedTask;
        try
        {
            _dialogs.ShowExecutionPlan(plan);
        }
        finally
        {
            plan.Cancel();
            _executionPlan = null;
            await load;
        }
    }
}
