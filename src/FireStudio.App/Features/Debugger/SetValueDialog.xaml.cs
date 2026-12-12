using System.Globalization;
using System.Windows;
using FireStudio.App.Resources;

namespace FireStudio.App.Features.Debugger;

public partial class SetValueDialog : Window
{
    public SetValueDialog(string variableName, string typeName, string currentValue, int hitNumber, int line)
    {
        InitializeComponent();
        PromptText.Text = string.Format(CultureInfo.CurrentCulture, Strings.Debug_SetValuePrompt, variableName, hitNumber, line);
        TypeText.Text = typeName;
        var isNull = string.Equals(currentValue, "NULL", StringComparison.OrdinalIgnoreCase);
        NullBox.IsChecked = isNull;
        ValueBox.Text = isNull ? string.Empty : currentValue;
        ValueBox.IsEnabled = !isNull;
        ValueBox.SelectAll();
    }

    public (string Value, bool IsNull)? Result { get; private set; }

    private void OnNullChanged(object sender, RoutedEventArgs e)
    {
        if (ValueBox is not null)
            ValueBox.IsEnabled = NullBox.IsChecked != true;
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        var isNull = NullBox.IsChecked == true;
        Result = (isNull ? string.Empty : ValueBox.Text, isNull);
        DialogResult = true;
    }
}
