using System.ComponentModel;
using System.Diagnostics;
using System.Windows;

namespace FireStudio.App.Features.Welcome;

// Shown once on first startup with a personal note from the developer in English and Spanish.
public partial class StartupWelcomeWindow : Window
{
    internal const string ContactEmailUri = "mailto:contact@easystems.pro";
    internal const string WebsiteUri = "https://easystems.pro";

    private readonly Action<string> _openUri;

    public StartupWelcomeWindow()
        : this(OpenExternalUri)
    {
    }

    internal StartupWelcomeWindow(Action<string> openUri)
    {
        _openUri = openUri;
        InitializeComponent();
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => ContinueButton.Focus();

    private void OnEmailClick(object sender, RoutedEventArgs e) => _openUri(ContactEmailUri);

    private void OnWebsiteClick(object sender, RoutedEventArgs e) => _openUri(WebsiteUri);

    private void OnContinueClick(object sender, RoutedEventArgs e)
    {
        if (IsVisible)
        {
            try
            {
                DialogResult = true;
                return;
            }
            catch (InvalidOperationException)
            {
                // Shown modelessly (e.g. in tests).
            }
        }
        Close();
    }

    private static void OpenExternalUri(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            // No default mail client or browser registered on this machine.
        }
    }
}
