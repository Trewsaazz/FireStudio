using System.Windows;

namespace FireStudio.App.Features.Debugger;

public partial class GeneratedSqlDialog : Window
{
    private readonly string _sql;

    public GeneratedSqlDialog(string title, string sql)
    {
        InitializeComponent();
        Title = title;
        _sql = sql;
        SqlBox.Text = sql;
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_sql);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
