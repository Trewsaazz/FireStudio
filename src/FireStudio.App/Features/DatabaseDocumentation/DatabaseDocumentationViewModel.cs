using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.DatabaseDocumentation;

public sealed partial class DatabaseDocumentationViewModel(ActiveConnection connection, string databaseName, IDialogService dialogs)
    : DocumentViewModel(ContentIdFor(connection), string.Format(CultureInfo.CurrentCulture, Strings.DatabaseDocs_TabTitle, databaseName)),
        IDatabaseDocument, IDisposable
{
    private CancellationTokenSource? _load;
    private CancellationTokenSource? _export;
    private Task _pendingLoads = Task.CompletedTask;
    private Task _pendingPreviewCleanup = Task.CompletedTask;
    private Func<string, Task<bool>>? _printPdf;
    private bool _disposed;

    public static string ContentIdFor(ActiveConnection active) => $"database-documentation:{active.Id:D}";
    public ActiveConnection Connection => connection;
    public bool HasChanges => false;
    public override DocumentIcon Icon => DocumentIcon.Properties;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveHtmlCommand), nameof(SavePdfCommand))]
    public partial string? Html { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand), nameof(SaveHtmlCommand), nameof(SavePdfCommand), nameof(CancelCommand))]
    public partial bool IsSaving { get; private set; }

    public bool IsBusy => IsLoading || IsSaving;

    [ObservableProperty]
    public partial string? Status { get; private set; }

    [ObservableProperty]
    public partial string? Error { get; private set; }

    [ObservableProperty]
    public partial string? PreviewError { get; private set; }

    private bool CanRefresh() => !_disposed && !IsSaving;
    private bool CanSaveHtml() => !_disposed && !IsSaving && Html is not null;
    private bool CanSavePdf() => CanSaveHtml() && _printPdf is not null;
    private bool CanCancel() => !_disposed && (IsLoading || IsSaving);

    partial void OnHtmlChanged(string? value)
    {
        _printPdf = null;
        PreviewError = null;
    }

    // A view whose navigation finished after a refresh must not enable Save PDF for an old report.
    internal void SetPreview(string? report, Func<string, Task<bool>>? print, string? error = null)
    {
        if (_disposed || !ReferenceEquals(report, Html))
            return;
        _printPdf = print;
        PreviewError = error;
        SavePdfCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanRefresh), AllowConcurrentExecutions = true)]
    private Task RefreshAsync()
    {
        if (!CanRefresh())
            return Task.CompletedTask;
        _load?.Cancel();
        var cts = new CancellationTokenSource();
        _load = cts;
        Html = null;
        Error = null;
        IsLoading = true;
        Status = Strings.DatabaseDocs_Loading;
        var task = LoadAsync(cts);
        _pendingLoads = Task.WhenAll(_pendingLoads, task);
        return task;
    }

    private async Task LoadAsync(CancellationTokenSource cts)
    {
        using (cts)
        {
            var token = cts.Token;
            var progress = new Progress<string>(message =>
            {
                if (_load == cts && !token.IsCancellationRequested)
                    Status = message;
            });
            try
            {
                var report = await DatabaseDocumentationReport.LoadAsync(connection.Session, databaseName, progress, token);
                token.ThrowIfCancellationRequested();
                Html = report;
                Status = null;
            }
            catch (Exception ex) when (token.IsCancellationRequested && ex is OperationCanceledException or CoreException)
            {
                if (_load == cts && !_disposed)
                    Status = Strings.DatabaseDocs_Cancelled;
            }
            catch (CoreException ex)
            {
                Error = ex.Message;
                Status = null;
            }
            finally
            {
                if (_load == cts)
                {
                    _load = null;
                    IsLoading = false;
                }
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        _load?.Cancel();
        _export?.Cancel();
    }

    [RelayCommand(CanExecute = nameof(CanSaveHtml))]
    private Task SaveHtmlAsync() => CanSaveHtml() ? SaveAsync() : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanSavePdf))]
    private Task SavePdfAsync() => CanSavePdf() ? SaveAsync(_printPdf) : Task.CompletedTask;

    private async Task SaveAsync(Func<string, Task<bool>>? print = null)
    {
        var html = Html!;
        using var cts = new CancellationTokenSource();
        _export = cts;
        var token = cts.Token;
        var extension = print is null ? ".html" : ".pdf";
        string? temporary = null;
        IsSaving = true;
        Error = null;
        try
        {
            var filter = print is null ? Strings.DatabaseDocs_HtmlFilter : Strings.DatabaseDocs_PdfFilter;
            if (dialogs.PickFileToSave(Strings.DatabaseDocs_SaveTitle, "database-documentation" + extension, filter) is not { } path)
                return;
            token.ThrowIfCancellationRequested();
            Status = Strings.DatabaseDocs_Saving;
            var fullPath = Path.GetFullPath(path);
            temporary = Path.Combine(Path.GetDirectoryName(fullPath)!, $".firestudio-{Guid.NewGuid():N}{extension}");
            if (print is null)
                await File.WriteAllTextAsync(temporary, html, token);
            else if (!await print(temporary))
                throw new IOException(Strings.DatabaseDocs_PrintFailed);

            // WebView2's print API finishes writing before it returns. If cancellation came in
            // during that call, discard its output and leave the destination alone.
            token.ThrowIfCancellationRequested();
            File.Move(temporary, fullPath, overwrite: true);
            Status = string.Format(CultureInfo.CurrentCulture, Strings.DatabaseDocs_Saved, Path.GetFileName(fullPath));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!_disposed)
                Status = Strings.DatabaseDocs_Cancelled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or COMException or InvalidOperationException)
        {
            if (!_disposed)
            {
                Status = token.IsCancellationRequested ? Strings.DatabaseDocs_Cancelled : null;
                if (!token.IsCancellationRequested)
                    Error = ex.Message;
            }
        }
        finally
        {
            if (temporary is not null)
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            _export = null;
            IsSaving = false;
        }
    }

    internal Task StopAsync()
    {
        Dispose();
        return Task.WhenAll(_pendingLoads, _pendingPreviewCleanup,
            SaveHtmlCommand.ExecutionTask ?? Task.CompletedTask, SavePdfCommand.ExecutionTask ?? Task.CompletedTask);
    }

    internal void TrackPreviewCleanup(Task cleanup) => _pendingPreviewCleanup = Task.WhenAll(_pendingPreviewCleanup, cleanup);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Cancel();
        Html = null;
        RefreshCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }
}
