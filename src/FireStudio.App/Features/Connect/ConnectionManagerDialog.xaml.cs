using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using FireStudio.App.Resources;
using Microsoft.Win32;

namespace FireStudio.App.Features.Connect;

public partial class ConnectionManagerDialog : Window
{
    private readonly ConnectionManagerViewModel _model;
    private ConnectDialogViewModel? _editor;
    private bool _changing;

    public ConnectionManagerDialog(ConnectionManagerViewModel model)
    {
        _model = model;
        InitializeComponent();
        Width = Math.Min(Width, Math.Max(MinWidth, SystemParameters.WorkArea.Width - 24));
        Height = Math.Min(Height, Math.Max(MinHeight, SystemParameters.WorkArea.Height - 24));
        DataContext = model;
        model.PropertyChanged += OnManagerChanged;
        SetEditor();
    }

    private void OnManagerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConnectionManagerViewModel.Editor))
            SetEditor();
    }

    private void SetEditor()
    {
        if (_editor is not null)
            _editor.PropertyChanged -= OnEditorChanged;
        _editor = _model.Editor;
        _editor.PropertyChanged += OnEditorChanged;
        _changing = true;
        PasswordBox.Password = _editor.Password;
        _changing = false;
    }

    private void OnEditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConnectDialogViewModel.PresentedFingerprint) && _editor?.PresentedFingerprint is not null)
            ProfileTabs.SelectedItem = SecurityTab;
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (!_changing && _editor is not null)
            _editor.Password = PasswordBox.Password;
    }

    private void OnBrowseDatabase(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = Strings.Connect_BrowseTitle, Filter = Strings.Connect_BrowseFilter, CheckFileExists = true };
        if (picker.ShowDialog(this) == true && _editor is not null)
            _editor.Database = picker.FileName;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_model.CanNavigate || !_model.ConfirmDiscard())
            e.Cancel = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _model.PropertyChanged -= OnManagerChanged;
        if (_editor is not null)
            _editor.PropertyChanged -= OnEditorChanged;
        base.OnClosed(e);
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
