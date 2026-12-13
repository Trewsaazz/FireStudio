using System.IO;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace FireStudio.App.Features.DatabaseDocumentation;

// Used on the WPF dispatcher. One control and one private directory own the loaded report.
internal sealed class DatabaseDocumentationPreview
{
    private readonly TaskCompletionSource _browserExited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private DirectoryInfo? _directory;
    private CoreWebView2Environment? _environment;
    private string? _htmlPath;
    private Task<bool>? _printing;

    public WebView2 Browser { get; } = new();

    public event EventHandler<CoreWebView2ProcessFailedEventArgs>? Failed;

    public async Task LoadAsync(string report, CancellationToken token)
    {
        // Check before creating the temporary directory or writing any report data.
        CoreWebView2Environment.GetAvailableBrowserVersionString();
        _directory = Directory.CreateTempSubdirectory("firestudio-documentation-");
        _htmlPath = Path.Combine(_directory.FullName, "report.html");
        await File.WriteAllTextAsync(_htmlPath, report, token);
        _environment = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(_directory.FullName, "browser")).WaitAsync(token);
        _environment.BrowserProcessExited += OnBrowserExited;
        await Browser.EnsureCoreWebView2Async(_environment).WaitAsync(token);
        token.ThrowIfCancellationRequested();

        var core = Browser.CoreWebView2;
        core.Settings.IsScriptEnabled = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.NewWindowRequested += (_, args) => args.Handled = true;
        core.NavigationStarting += (_, args) => args.Cancel = !IsReport(args.Uri);
        core.ProcessFailed += (_, args) => Failed?.Invoke(this, args);

        var ready = new TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Completed(object? sender, CoreWebView2NavigationCompletedEventArgs args) => ready.TrySetResult(args);

        core.NavigationCompleted += Completed;
        try
        {
            core.Navigate(new Uri(_htmlPath).AbsoluteUri);
            var completion = await ready.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
            if (!completion.IsSuccess || !IsReport(core.Source))
                throw new IOException(completion.WebErrorStatus.ToString());
        }
        finally
        {
            core.NavigationCompleted -= Completed;
        }
    }

    public Task<bool> PrintAsync(string output)
    {
        var settings = _environment!.CreatePrintSettings();
        settings.ShouldPrintHeaderAndFooter = false;
        settings.ShouldPrintBackgrounds = true;
        // The report's print stylesheet owns the page margin.
        return _printing = Browser.CoreWebView2.PrintToPdfAsync(output, settings);
    }

    private bool IsReport(string url) => Uri.TryCreate(url, UriKind.Absolute, out var address) && address.IsFile
        && string.Equals(address.LocalPath, _htmlPath, StringComparison.OrdinalIgnoreCase);

    private void OnBrowserExited(object? sender, CoreWebView2BrowserProcessExitedEventArgs args) => _browserExited.TrySetResult();

    public async Task CloseAsync()
    {
        // When a tab is hidden mid-print, let WebView2 finish before releasing the control.
        // The caller awaiting PrintAsync handles any failure.
        if (_printing is { } printing)
            await ((Task)printing).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        var hasBrowser = Browser.CoreWebView2 is not null;
        Browser.Dispose();
        if (_htmlPath is not null)
        {
            try { File.Delete(_htmlPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        if (hasBrowser)
        {
            // WebView2 closes its profile's file handles after the control is released.
            try { await _browserExited.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) { }
        }
        if (_environment is not null)
            _environment.BrowserProcessExited -= OnBrowserExited;
        if (_directory is not null)
        {
            try { _directory.Delete(recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
