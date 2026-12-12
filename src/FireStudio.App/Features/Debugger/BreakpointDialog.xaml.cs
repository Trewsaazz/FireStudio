using System.Globalization;
using System.Windows;
using FireStudio.App.Resources;

namespace FireStudio.App.Features.Debugger;

public partial class BreakpointDialog : Window
{
    private readonly Breakpoint _original;

    public BreakpointDialog(Breakpoint current, int line)
    {
        _original = current;
        InitializeComponent();
        LineText.Text = string.Format(CultureInfo.CurrentCulture, Strings.Debug_BreakpointAtLine, line);
        EnabledBox.IsChecked = current.Enabled;
        ConditionBox.Text = current.Condition ?? string.Empty;
        HitCountBox.Text = current.HitCount is > 0 ? current.HitCount.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;
        LogMessageBox.Text = current.LogMessage ?? string.Empty;
    }

    public Breakpoint? Result { get; private set; }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        int? hitCount = null;
        var hitText = HitCountBox.Text.Trim();
        if (hitText.Length > 0)
        {
            if (!int.TryParse(hitText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
            {
                HitCountBox.Focus();
                return;
            }
            hitCount = parsed;
        }

        var condition = string.IsNullOrWhiteSpace(ConditionBox.Text) ? null : ConditionBox.Text.Trim();
        var logMessage = string.IsNullOrWhiteSpace(LogMessageBox.Text) ? null : LogMessageBox.Text.Trim();
        Result = _original with
        {
            Enabled = EnabledBox.IsChecked == true,
            Condition = condition,
            HitCount = hitCount,
            LogMessage = logMessage,
        };
        DialogResult = true;
    }
}
