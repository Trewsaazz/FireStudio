using System.Globalization;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;

namespace FireStudio.App.Features.SqlEditor;

public partial class SqlParameterPromptRow : ObservableObject
{
    public SqlParameterPromptRow(SqlParameterInput input)
    {
        Name = input.Name;
        DisplayName = ":" + input.Name;
        Value = input.InitialValue;
        IsNull = input.InitialIsNull;
        HintText = (string.IsNullOrWhiteSpace(input.TypeHint), string.IsNullOrWhiteSpace(input.Description)) switch
        {
            (false, false) => $"{input.TypeHint.Trim()} — {input.Description.Trim()}",
            (false, true) => input.TypeHint.Trim(),
            (true, false) => input.Description.Trim(),
            _ => string.Empty,
        };
    }

    public string Name { get; }

    public string DisplayName { get; }

    public string HintText { get; }

    [ObservableProperty]
    public partial string Value { get; set; }

    [ObservableProperty]
    public partial bool IsNull { get; set; }
}

public sealed class InverseNullBoolConverter : IValueConverter
{
    public static readonly InverseNullBoolConverter Instance = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is bool b ? !b : true;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is bool b ? !b : false;
}

public partial class ParameterPromptDialog : Window
{
    private readonly List<SqlParameterPromptRow> _rows;

    public ParameterPromptDialog(IReadOnlyList<SqlParameterInput> parameters)
    {
        InitializeComponent();
        _rows = parameters.Select(p => new SqlParameterPromptRow(p)).ToList();
        RowsList.ItemsSource = _rows;
    }

    public IReadOnlyDictionary<string, SqlParameterValue> Result { get; private set; } =
        new Dictionary<string, SqlParameterValue>(StringComparer.OrdinalIgnoreCase);

    private void OnRunClick(object sender, RoutedEventArgs e)
    {
        var values = new Dictionary<string, SqlParameterValue>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in _rows)
            values[row.Name] = new SqlParameterValue(row.Value, row.IsNull);

        Result = values;
        DialogResult = true;
    }
}
