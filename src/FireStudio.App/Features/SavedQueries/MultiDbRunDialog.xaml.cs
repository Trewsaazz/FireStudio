using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.App.Connections;

namespace FireStudio.App.Features.SavedQueries;

public sealed partial class MultiDbConnectionOption : ObservableObject
{
    private readonly Action _onChanged;

    public MultiDbConnectionOption(ActiveConnection connection, bool isSelected, Action onChanged)
    {
        Connection = connection;
        _onChanged = onChanged;
        IsSelected = isSelected;
    }

    public ActiveConnection Connection { get; }

    public string Name => string.IsNullOrWhiteSpace(Connection.Session.Settings.Database)
        ? Connection.Id.ToString("N")[..8]
        : System.IO.Path.GetFileName(Connection.Session.Settings.Database);

    public string Detail => Connection.Session.Settings.Database;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool value) => _onChanged();
}

public partial class MultiDbRunDialog : Window
{
    private readonly List<MultiDbConnectionOption> _options = [];

    public MultiDbRunDialog(string queryTitle, IReadOnlyList<ActiveConnection> connected)
    {
        InitializeComponent();
        QueryTitleText.Text = queryTitle;
        _options.AddRange(connected.Select(c => new MultiDbConnectionOption(c, isSelected: true, UpdateRunEnabled)));
        ConnectionsList.ItemsSource = _options;
        UpdateRunEnabled();
    }

    public IReadOnlyList<ActiveConnection> SelectedConnections { get; private set; } = [];

    private void UpdateRunEnabled() =>
        RunButton.IsEnabled = _options.Any(o => o.IsSelected);

    private void OnSelectAllClick(object sender, RoutedEventArgs e)
    {
        foreach (var option in _options)
            option.IsSelected = true;
    }

    private void OnSelectNoneClick(object sender, RoutedEventArgs e)
    {
        foreach (var option in _options)
            option.IsSelected = false;
    }

    private void OnRunClick(object sender, RoutedEventArgs e)
    {
        SelectedConnections = _options.Where(o => o.IsSelected).Select(o => o.Connection).ToList();
        if (SelectedConnections.Count > 0)
            DialogResult = true;
    }
}
