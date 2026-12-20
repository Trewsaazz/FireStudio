using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Monitoring;

// A read-only document that samples Firebird's monitoring tables on its own attachment: one read at a
// time, each in a fresh read-only snapshot, optionally polled while the tab is selected.
public abstract partial class MonitorViewModel : DocumentViewModel, IDatabaseDocument, IStoppableDocument
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _pollTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private IDatabaseSession? _attachment;
    private bool _selected;
    private bool _disposed;

    protected MonitorViewModel(ActiveConnection connection, string contentId, string title)
        : base(contentId, title)
    {
        Connection = connection;
        _pollTimer.Tick += Poll;
    }

    public ActiveConnection Connection { get; }
    public bool HasChanges => false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SnapshotStatus), nameof(ShowEmpty))]
    public partial DateTimeOffset? LastRefresh { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string? Error { get; private set; }

    [ObservableProperty]
    public partial bool AutoRefresh { get; set; }

    // How many rows the last successful read produced (what the empty message depends on).
    protected abstract int RowCount { get; }

    public bool ShowEmpty => LastRefresh.HasValue && RowCount == 0 && !IsBusy;

    public string SnapshotStatus => LastRefresh is { } time
        ? string.Format(CultureInfo.CurrentCulture, Strings.Monitor_LastRefresh, time)
        : string.Empty;

    // Reads the monitoring tables through the snapshot and stores the rows. Throws CoreException on failure.
    protected abstract Task CaptureAsync(IDatabaseTransaction snapshot, CancellationToken cancellationToken);

    internal TimeSpan PollInterval
    {
        get => _pollTimer.Interval;
        set => _pollTimer.Interval = value;
    }

    internal void SetSelected(bool selected)
    {
        _selected = selected;
        UpdatePolling();
    }

    partial void OnAutoRefreshChanged(bool value) => UpdatePolling();

    private void UpdatePolling() => _pollTimer.IsEnabled = _selected && AutoRefresh && !_disposed;

    private async void Poll(object? sender, EventArgs args)
    {
        if (RefreshCommand.CanExecute(null))
            await RefreshCommand.ExecuteAsync(null);
    }

    private bool CanRefresh() => !IsBusy && !_disposed;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        if (!CanRefresh())
            return;

        IsBusy = true;
        var token = _lifetime.Token;
        try
        {
            _attachment ??= await Connection.Session.OpenAnotherAsync(token);
            token.ThrowIfCancellationRequested();
            using (var snapshot = await _attachment.BeginReadOnlySnapshotAsync(token))
                await CaptureAsync(snapshot, token);
            token.ThrowIfCancellationRequested();

            LastRefresh = DateTimeOffset.Now;
            Error = null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (CoreException error)
        {
            if (!_disposed)
            {
                Error = error.Message;
                // Starting a snapshot on a dead attachment can surface as a database error.
                CloseAttachment();
            }
        }
        finally
        {
            IsBusy = false;
            if (_disposed)
                ReleaseResources();
        }
    }

    protected Task RefreshNowAsync() => RefreshCommand.ExecuteAsync(null);

    protected async Task<bool> ExecuteControlStatementAsync(
        string sql,
        IReadOnlyList<object?> parameters,
        CancellationToken cancellationToken = default)
    {
        if (_disposed)
            return false;

        try
        {
            _attachment ??= await Connection.Session.OpenAnotherAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            await _attachment.ExecuteAsync(sql, parameters: parameters, cancellationToken: cancellationToken);
            Error = null;
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (CoreException error)
        {
            if (!_disposed)
            {
                Error = error.Message;
                CloseAttachment();
            }
            return false;
        }
    }

    public virtual async Task StopAsync()
    {
        Dispose();
        if (RefreshCommand.ExecutionTask is { } refresh)
            await refresh;
    }

    public virtual void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _pollTimer.Stop();
        _pollTimer.Tick -= Poll;
        _lifetime.Cancel();
        RefreshCommand.NotifyCanExecuteChanged();
        if (!IsBusy)
            ReleaseResources();
    }

    private void CloseAttachment()
    {
        var attachment = _attachment;
        _attachment = null;
        attachment?.Dispose();
    }

    private void ReleaseResources()
    {
        CloseAttachment();
        _lifetime.Dispose();
    }
}
