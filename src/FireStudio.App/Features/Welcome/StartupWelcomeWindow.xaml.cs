using System.Diagnostics;
using System.IO;
using System.Windows;
using FireStudio.App.Features.Preferences;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Features.Welcome;

public partial class StartupWelcomeWindow : Window
{
    private readonly Action<string> _openUri;

    public const string ContactEmailUri = "mailto:contact@easystems.pro";
    public const string WebsiteUri = "https://easystems.pro";

    public StartupWelcomeWindow(SettingsStore store)
        : this(store, OpenExternalUri)
    {
    }

    internal StartupWelcomeWindow(Action<string> openUri)
        : this(new SettingsStore(Path.Combine(Path.GetTempPath(), $"firestudio-wizard-{Guid.NewGuid():N}.json"), NullLogger<SettingsStore>.Instance), openUri)
    {
    }

    internal StartupWelcomeWindow(SettingsStore store, Action<string>? openUri = null)
    {
        _openUri = openUri ?? OpenExternalUri;
        ViewModel = new SetupWizardViewModel(store);
        ViewModel.Completed += OnWizardCompleted;

        InitializeComponent();
        DataContext = ViewModel;
    }

    public SetupWizardViewModel ViewModel { get; }

    private void OnWizardCompleted(bool accepted)
    {
        try
        {
            DialogResult = accepted;
        }
        catch (InvalidOperationException)
        {
            // Shown non-modally (e.g. from unit tests); Close() below still dismisses it.
        }

        Close();
    }

    private void OnEmailClick(object sender, RoutedEventArgs e) => _openUri(ContactEmailUri);

    private void OnWebsiteClick(object sender, RoutedEventArgs e) => _openUri(WebsiteUri);

    private static void OpenExternalUri(string uri)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = uri,
            UseShellExecute = true,
        });
    }
}
