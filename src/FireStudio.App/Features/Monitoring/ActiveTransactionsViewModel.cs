using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Monitoring;

public sealed record MonitoredTransaction(long Id, long AttachmentId, string User, long State, DateTime Started,
    TimeSpan Age, long Isolation, bool ReadOnly)
{
    public string StateLabel => State switch
    {
        0 => Strings.Monitor_Idle,
        1 => Strings.Monitor_Active,
        _ => Strings.Monitor_Unknown,
    };

    public string IsolationLabel => Isolation switch
    {
        0 => Strings.Monitor_SnapshotTableStability,
        1 => Strings.Monitor_Snapshot,
        2 => Strings.Monitor_ReadCommittedRecordVersion,
        3 => Strings.Monitor_ReadCommittedNoRecordVersion,
        4 => Strings.Monitor_ReadCommittedReadConsistency,
        _ => Strings.Monitor_Unknown,
    };

    public string AccessLabel => ReadOnly ? Strings.Monitor_ReadOnly : Strings.Monitor_ReadWrite;
}

public sealed partial class ActiveTransactionsViewModel : DocumentViewModel, IDatabaseDocument, IDisposable
{
    // Keep the native timestamp type for arithmetic (including time zones on Firebird 4+).
    // The bridge reads the separate display column as a timestamp in the session's time zone.
    private const string SnapshotSql = """
        select t.mon$transaction_id, t.mon$attachment_id, trim(trailing from a.mon$user), t.mon$state,
               cast(t.mon$timestamp as timestamp), datediff(second from t.mon$timestamp to current_timestamp),
               t.mon$isolation_mode, t.mon$read_only
        from mon$transactions t
        join mon$attachments a on a.mon$attachment_id = t.mon$attachment_id
        where t.mon$attachment_id <> current_connection
        order by t.mon$timestamp, t.mon$transaction_id
        """;

    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _pollTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private IDatabaseSession? _attachment;
    private bool _selected;
    private bool _disposed;

    public ActiveTransactionsViewModel(ActiveConnection connection, string databaseName)
        : base(ContentIdFor(connection), string.Format(CultureInfo.CurrentCulture, Strings.Monitor_Tab, databaseName))
    {
        Connection = connection;
        _pollTimer.Tick += Poll;
    }

    public static string ContentIdFor(ActiveConnection connection) => $"database.activeTransactions:{connection.Id}";
    public ActiveConnection Connection { get; }
    public bool HasChanges => false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial IReadOnlyList<MonitoredTransaction> Transactions { get; private set; } = [];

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

    public bool ShowEmpty => LastRefresh.HasValue && Transactions.Count == 0 && !IsBusy;

    public string SnapshotStatus => LastRefresh is { } time
        ? string.Format(CultureInfo.CurrentCulture, Strings.Monitor_LastRefresh, time)
        : string.Empty;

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
            QueryResultData result;
            using (var snapshot = await _attachment.BeginReadOnlySnapshotAsync(token))
                result = await snapshot.ExecuteAsync(SnapshotSql, cancellationToken: token);
            token.ThrowIfCancellationRequested();

            Transactions = result.Rows.Select(row => new MonitoredTransaction(
                (long)row[0]!, (long)row[1]!, (string)row[2]!, (long)row[3]!, (DateTime)row[4]!,
                TimeSpan.FromSeconds(Math.Max(0, (long)row[5]!)), (long)row[6]!, (long)row[7]! != 0)).ToArray();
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

    internal async Task StopAsync()
    {
        Dispose();
        if (RefreshCommand.ExecutionTask is { } refresh)
            await refresh;
    }

    public void Dispose()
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
