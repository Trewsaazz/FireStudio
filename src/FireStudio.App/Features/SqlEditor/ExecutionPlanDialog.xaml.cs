using System.Runtime.InteropServices;
using System.Windows;

namespace FireStudio.App.Features.SqlEditor;

public partial class ExecutionPlanDialog : Window
{
    private readonly ExecutionPlanViewModel _plan;

    public ExecutionPlanDialog(ExecutionPlanViewModel plan)
    {
        InitializeComponent();
        _plan = plan;
        DataContext = plan;
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (_plan.PlanText is not { Length: > 0 } text)
            return;

        try
        {
            Clipboard.SetText(text);
        }
        catch (ExternalException)
        {
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
