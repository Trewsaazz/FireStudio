using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using FireStudio.App.Resources;
using Microsoft.Web.WebView2.Core;

namespace FireStudio.App.Features.DatabaseDocumentation;

public partial class DatabaseDocumentationView : UserControl
{
    private DatabaseDocumentationViewModel? _model;
    private DatabaseDocumentationPreview? _preview;
    private CancellationTokenSource? _previewStop;
    private Task _previewLoad = Task.CompletedTask;

    public DatabaseDocumentationView()
    {
        InitializeComponent();
        Loaded += (_, _) => Attach(DataContext as DatabaseDocumentationViewModel);
        Unloaded += (_, _) => Attach(null);
        DataContextChanged += (_, _) => Attach(IsLoaded ? DataContext as DatabaseDocumentationViewModel : null);
    }

    private void Attach(DatabaseDocumentationViewModel? model)
    {
        if (_model == model)
            return;
        if (_model is { } previous)
        {
            previous.PropertyChanged -= OnReportChanged;
            previous.SetPreview(previous.Html, null);
        }
        ReleasePreview();
        _model = model;
        if (model is not null)
        {
            model.PropertyChanged += OnReportChanged;
            ShowReport();
        }
    }

    private void OnReportChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(DatabaseDocumentationViewModel.Html))
            ShowReport();
    }

    private void ShowReport()
    {
        ReleasePreview();
        if (_model is not { Html: { } report } model)
            return;
        var preview = new DatabaseDocumentationPreview();
        var cts = new CancellationTokenSource();
        _preview = preview;
        _previewStop = cts;
        AutomationProperties.SetName(preview.Browser, Strings.DatabaseDocs_Preview);
        PreviewLoading.Visibility = Visibility.Visible;
        PreviewHost.Visibility = Visibility.Hidden;
        PreviewHost.Child = preview.Browser;
        preview.Failed += (_, args) => ShowPreviewFailure(model, preview, report, args.ProcessFailedKind.ToString());
        _previewLoad = LoadPreviewAsync(model, preview, report, cts.Token);
    }

    private async Task LoadPreviewAsync(DatabaseDocumentationViewModel model, DatabaseDocumentationPreview preview, string report, CancellationToken token)
    {
        try
        {
            await preview.LoadAsync(report, token);
            token.ThrowIfCancellationRequested();
            PreviewHost.Visibility = Visibility.Visible;
            model.SetPreview(report, preview.PrintAsync);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (WebView2RuntimeNotFoundException)
        {
            if (!token.IsCancellationRequested)
                model.SetPreview(report, null, Strings.DatabaseDocs_RuntimeMissing);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or COMException or TimeoutException)
        {
            if (!token.IsCancellationRequested)
                ShowPreviewFailure(model, preview, report, ex.Message);
        }
        finally
        {
            if (_preview == preview)
                PreviewLoading.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowPreviewFailure(DatabaseDocumentationViewModel model, DatabaseDocumentationPreview preview, string report, string message)
    {
        if (_preview == preview)
        {
            PreviewHost.Visibility = Visibility.Hidden;
            model.SetPreview(report, null, string.Format(CultureInfo.CurrentCulture, Strings.DatabaseDocs_PreviewFailed, message));
        }
    }

    private void ReleasePreview()
    {
        if (_preview is not { } preview || _previewStop is not { } stop)
            return;
        _preview = null;
        _previewStop = null;
        stop.Cancel();
        PreviewHost.Child = null;
        PreviewLoading.Visibility = Visibility.Collapsed;
        var cleanup = ReleaseAsync(preview, stop, _previewLoad);
        _model?.TrackPreviewCleanup(cleanup);
    }

    private static async Task ReleaseAsync(DatabaseDocumentationPreview preview, CancellationTokenSource stop, Task load)
    {
        try { await load; }
        finally
        {
            stop.Dispose();
            await preview.CloseAsync();
        }
    }
}
