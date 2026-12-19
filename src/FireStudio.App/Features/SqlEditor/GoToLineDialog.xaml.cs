using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using FireStudio.App.Resources;

namespace FireStudio.App.Features.SqlEditor;

public partial class GoToLineDialog : Window
{
    private readonly int _lineCount;
    public int Line { get; private set; }

    public GoToLineDialog(int currentLine, int lineCount)
    {
        _lineCount = lineCount;
        InitializeComponent();
        Prompt.Content = string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_LineRange, lineCount);
        LineBox.Text = currentLine.ToString(CultureInfo.CurrentCulture);
        Loaded += (_, _) => { LineBox.Focus(); LineBox.SelectAll(); };
    }

    private bool TryGetLine(out int line) => int.TryParse(LineBox.Text, NumberStyles.Integer,
        CultureInfo.CurrentCulture, out line) && line >= 1 && line <= _lineCount;

    private void OnLineTextChanged(object sender, TextChangedEventArgs e)
    {
        if (GoButton is not null)
            GoButton.IsEnabled = TryGetLine(out _);
    }

    private void OnGo(object sender, RoutedEventArgs e)
    {
        if (!TryGetLine(out var line))
            return;
        Line = line;
        DialogResult = true;
    }
}
