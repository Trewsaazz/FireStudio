using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Features.TableData;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SavedQueries;

public enum MultiDbTargetStatus
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Cancelled,
}

public sealed partial class MultiDbTargetResultViewModel : ObservableObject
{
    private readonly IDialogService _dialogs;
    private readonly Action<MultiDbTargetResultViewModel> _cancelRequested;
    private IReadOnlyList<ResultColumn> _columns = [];
    private IReadOnlyList<object?[]> _rawRows = [];

    public MultiDbTargetResultViewModel(
        ActiveConnection connection,
        IDialogService dialogs,
        Action<MultiDbTargetResultViewModel> cancelRequested)
    {
        Connection = connection;
        _dialogs = dialogs;
        _cancelRequested = cancelRequested;
    }

    public ActiveConnection Connection { get; }

    public string ConnectionName =>
        string.IsNullOrWhiteSpace(Connection.Session.Settings.Database)
            ? Connection.Id.ToString("N")[..8]
            : Path.GetFileName(Connection.Session.Settings.Database);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(CanCancel), nameof(CanExport))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand), nameof(ExportCsvCommand))]
    public partial MultiDbTargetStatus Status { get; set; } = MultiDbTargetStatus.Queued;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial int RowCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial long ElapsedMs { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public ObservableCollection<ResultColumn> Columns { get; } = [];

    public ObservableCollection<string[]> DisplayRows { get; } = [];

    public bool CanCancel => Status is MultiDbTargetStatus.Queued or MultiDbTargetStatus.Running;

    public bool CanExport => Status == MultiDbTargetStatus.Succeeded && _columns.Count > 0;

    public string StatusText => Status switch
    {
        MultiDbTargetStatus.Queued => Strings.SavedQueries_MultiDbQueued,
        MultiDbTargetStatus.Running => Strings.SavedQueries_MultiDbRunning,
        MultiDbTargetStatus.Succeeded => string.Format(CultureInfo.CurrentCulture, Strings.SavedQueries_MultiDbSucceeded, RowCount, ElapsedMs),
        MultiDbTargetStatus.Failed => Strings.SavedQueries_MultiDbFailed,
        MultiDbTargetStatus.Cancelled => Strings.SavedQueries_MultiDbCancelled,
        _ => string.Empty,
    };

    public void SetResult(QueryResultData result, long elapsedMs)
    {
        _columns = result.Columns;
        _rawRows = result.Rows;
        Columns.Clear();
        foreach (var col in result.Columns)
            Columns.Add(col);

        DisplayRows.Clear();
        foreach (var row in result.Rows)
            DisplayRows.Add(row.Select(ValueFormatter.Format).ToArray());

        RowCount = result.Rows.Count;
        ElapsedMs = elapsedMs;
        ErrorMessage = null;
        Status = MultiDbTargetStatus.Succeeded;
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _cancelRequested(this);

    [RelayCommand(CanExecute = nameof(CanExport))]
    private void ExportCsv()
    {
        if (!CanExport)
            return;

        var suggested = SharedQueryFileCodec.SanitizeFileName(ConnectionName).Replace(".sql", ".csv", StringComparison.OrdinalIgnoreCase);
        var path = _dialogs.PickFileToSave(Strings.Csv_Export, suggested, Strings.Csv_FileFilter);
        if (string.IsNullOrWhiteSpace(path))
            return;

        var csv = ResultExport.ToCsv(_columns, _rawRows);
        File.WriteAllText(path, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }
}

public sealed partial class MultiDbQueryResultViewModel : DocumentViewModel, IStoppableDocument, IDisposable
{
    private const int MaxConcurrency = 4;

    private readonly string _sql;
    private readonly ConnectionManager _connections;
    private readonly IDialogService _dialogs;
    private readonly Dictionary<ActiveConnection, CancellationTokenSource> _targetCts = [];
    private readonly CancellationTokenSource _documentCts = new();
    private Task _runTask = Task.CompletedTask;
    private volatile bool _disposed;

    public MultiDbQueryResultViewModel(
        string queryTitle,
        string sql,
        IReadOnlyList<ActiveConnection> targets,
        ConnectionManager connections,
        IDialogService dialogs,
        string contentId)
        : base(contentId, string.Format(CultureInfo.CurrentCulture, Strings.SavedQueries_MultiDbTabTitle, queryTitle))
    {
        if (SavedQueryClassifier.Classify(sql) != SavedQuerySafetyKind.ReadOnly)
            throw new InvalidOperationException("Multi-database run only supports read-only queries.");

        _sql = sql;
        _connections = connections;
        _dialogs = dialogs;

        foreach (var target in targets)
        {
            var vm = new MultiDbTargetResultViewModel(target, dialogs, CancelTarget);
            Targets.Add(vm);
        }

        SelectedTarget = Targets.FirstOrDefault();
        _connections.Removed += OnConnectionRemoved;
    }

    public override DocumentIcon Icon => DocumentIcon.Sql;

    public ObservableCollection<MultiDbTargetResultViewModel> Targets { get; } = [];

    [ObservableProperty]
    public partial MultiDbTargetResultViewModel? SelectedTarget { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelAllCommand))]
    public partial bool IsRunning { get; private set; }

    public Task StartAsync()
    {
        if (_disposed)
            return Task.CompletedTask;

        _runTask = RunAllAsync();
        return _runTask;
    }

    private async Task RunAllAsync()
    {
        IsRunning = true;
        using var gate = new SemaphoreSlim(MaxConcurrency, MaxConcurrency);
        var tasks = Targets.Select(target => RunTargetAsync(target, gate)).ToList();
        try
        {
            await Task.WhenAll(tasks);
        }
        finally
        {
            IsRunning = false;
        }
    }

    private async Task RunTargetAsync(MultiDbTargetResultViewModel target, SemaphoreSlim gate)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(_documentCts.Token);
        lock (_targetCts)
            _targetCts[target.Connection] = linked;

        IDatabaseSession? attachment = null;
        var enteredGate = false;
        var sw = Stopwatch.StartNew();
        try
        {
            await gate.WaitAsync(linked.Token);
            enteredGate = true;
            linked.Token.ThrowIfCancellationRequested();

            target.Status = MultiDbTargetStatus.Running;
            attachment = await target.Connection.Session.OpenAnotherAsync(linked.Token);
            linked.Token.ThrowIfCancellationRequested();

            using var tx = await attachment.BeginReadOnlySnapshotAsync(linked.Token);
            var statements = SqlScript.Split(_sql);
            QueryResultData? result = null;
            foreach (var stmt in statements)
            {
                if (!string.IsNullOrWhiteSpace(stmt.Text))
                    result = await tx.ExecuteAsync(stmt.Text, parameters: null, maxRows: 1000, linked.Token);
            }
            linked.Token.ThrowIfCancellationRequested();

            if (!_disposed && result is not null)
                target.SetResult(result, sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested || _disposed)
        {
            if (!_disposed)
                target.Status = MultiDbTargetStatus.Cancelled;
        }
        catch (CoreException ex)
        {
            if (!_disposed)
            {
                target.ErrorMessage = ex.Message;
                target.ElapsedMs = sw.ElapsedMilliseconds;
                target.Status = MultiDbTargetStatus.Failed;
            }
        }
        finally
        {
            if (enteredGate)
                gate.Release();

            if (attachment is not null)
            {
                try { attachment.Dispose(); }
                catch { /* best-effort cleanup */ }
            }

            lock (_targetCts)
                _targetCts.Remove(target.Connection);
            linked.Dispose();
        }
    }

    private void CancelTarget(MultiDbTargetResultViewModel target)
    {
        lock (_targetCts)
        {
            if (_targetCts.TryGetValue(target.Connection, out var cts))
                cts.Cancel();
        }
        if (target.Status == MultiDbTargetStatus.Queued)
            target.Status = MultiDbTargetStatus.Cancelled;
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void CancelAll() => _documentCts.Cancel();

    private void OnConnectionRemoved(object? sender, ActiveConnection connection)
    {
        lock (_targetCts)
        {
            if (_targetCts.TryGetValue(connection, out var cts))
                cts.Cancel();
        }
    }

    public async Task StopAsync()
    {
        _disposed = true;
        _documentCts.Cancel();
        try { await _runTask; }
        catch (OperationCanceledException) { }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _connections.Removed -= OnConnectionRemoved;
        _documentCts.Cancel();
        _documentCts.Dispose();
    }
}
