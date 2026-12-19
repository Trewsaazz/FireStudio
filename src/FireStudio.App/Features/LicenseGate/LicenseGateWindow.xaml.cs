using System.ComponentModel;
using System.Windows;

namespace FireStudio.App.Features.LicenseGate;

// Shown with ShowDialog: true when a trial or license is active, false (or closed) when the user leaves.
public partial class LicenseGateWindow : Window
{
    private readonly LicenseGateViewModel _viewModel;
    private readonly bool _checkOnLoad;
    private bool _unlocked;

    public LicenseGateWindow(LicenseGateViewModel viewModel, bool checkOnLoad = true)
    {
        _viewModel = viewModel;
        _checkOnLoad = checkOnLoad;
        InitializeComponent();
        DataContext = viewModel;
        viewModel.Unlocked += (_, _) => Dispatcher.InvokeAsync(Unlock);
    }

    // Every time the window opens it asks the server once: a first launch starts its trial, a renewed
    // license is picked up, and it closes by itself when that unlocks the app.
    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_checkOnLoad)
            await _viewModel.CheckAgainAsync();
    }

    private void Unlock()
    {
        if (_unlocked)
            return;
        _unlocked = true;
        DialogResult = true;
    }

    private void OnExitClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnClosing(object? sender, CancelEventArgs e) => _viewModel.Dispose();
}
