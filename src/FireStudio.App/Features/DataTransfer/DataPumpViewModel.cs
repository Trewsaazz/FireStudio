using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Resources;
using FireStudio.App.Shell;

namespace FireStudio.App.Features.DataTransfer;

public sealed record DataPumpConnectionChoice(ActiveConnection Connection, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class DataPumpViewModel : ObservableObject
{
    private readonly IDatabaseSession? _overrideSource;
    private readonly IDatabaseSession? _overrideTarget;
    private readonly IDialogService? _dialogs;
    private CancellationTokenSource? _cts;

    public DataPumpViewModel(IReadOnlyList<ActiveConnection> connections, IDialogService dialogs)
    {
        _dialogs = dialogs;
        Connections = connections
            .Select(c => new DataPumpConnectionChoice(c, DatabaseNames.FromPath(c.Session.Settings.Database)))
            .ToArray();
        TargetConnections = Connections.Where(c => !c.Connection.IsReadOnly).ToArray();
        Source = Connections.FirstOrDefault();
        Target = TargetConnections.Skip(1).FirstOrDefault() ?? TargetConnections.FirstOrDefault();
    }

    internal DataPumpViewModel(
        IDatabaseSession source,
        IDatabaseSession target,
        string sourceSql,
        string targetTable,
        IDialogService? dialogs = null)
    {
        _overrideSource = source;
        _overrideTarget = target;
        _dialogs = dialogs;
        Connections = [];
        TargetConnections = [];
        SourceSql = sourceSql;
        TargetTable = targetTable;
    }

    public IReadOnlyList<DataPumpConnectionChoice> Connections { get; }

    public IReadOnlyList<DataPumpConnectionChoice> TargetConnections { get; }

    public IReadOnlyList<Choice<DataPumpMode>> Modes { get; } =
    [
        new(DataPumpMode.Insert, Strings.DataPump_ModeInsert),
        new(DataPumpMode.UpdateOrInsert, Strings.DataPump_ModeUpdateOrInsert),
    ];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    public partial DataPumpConnectionChoice? Source { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    public partial DataPumpConnectionChoice? Target { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    public partial string SourceSql { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    public partial string TargetTable { get; set; } = string.Empty;

    [ObservableProperty]
    public partial Choice<DataPumpMode> Mode { get; set; } = new(DataPumpMode.Insert, Strings.DataPump_ModeInsert);

    [ObservableProperty]
    public partial string MatchingColumnsText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ClearTargetFirst { get; set; }

    [ObservableProperty]
    public partial int BatchSize { get; set; } = 500;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(CancelCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    private bool CanRun() =>
        !IsBusy
        && (_overrideSource is not null || Source is not null)
        && (_overrideTarget is not null || Target is not null)
        && !string.IsNullOrWhiteSpace(SourceSql)
        && !string.IsNullOrWhiteSpace(TargetTable);

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunAsync()
    {
        var sourceSession = _overrideSource ?? Source?.Connection.Session;
        var targetSession = _overrideTarget ?? Target?.Connection.Session;
        if (sourceSession is null || targetSession is null)
            return;

        var targetTable = TargetTable.Trim();
        var isProduction = Target?.Connection.IsProduction == true;
        if ((isProduction || ClearTargetFirst) && _dialogs is not null)
        {
            var prompt = (isProduction, ClearTargetFirst) switch
            {
                (true, true) => string.Format(CultureInfo.CurrentCulture, Strings.DataPump_ConfirmProductionClearPrompt, targetTable, Target!.Label),
                (true, false) => string.Format(CultureInfo.CurrentCulture, Strings.DataPump_ConfirmProductionPrompt, targetTable, Target!.Label),
                (false, true) => string.Format(CultureInfo.CurrentCulture, Strings.DataPump_ConfirmClearPrompt, targetTable),
                _ => string.Empty,
            };
            if (!_dialogs.ConfirmTyped(Strings.DataPump_Title, prompt, targetTable, Strings.DataPump_Run))
                return;
        }

        IsBusy = true;
        ErrorMessage = null;
        StatusText = Strings.DataPump_Running;
        _cts = new CancellationTokenSource();
        var finished = false;

        try
        {
            var matching = MatchingColumnsText
                .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToArray();

            var options = new DataPumpOptions(
                SourceSql.Trim(),
                TargetTable.Trim(),
                Mode.Value,
                matching,
                ClearTargetFirst,
                BatchSize);

            var progress = new Progress<DataPumpProgress>(p =>
            {
                if (!Volatile.Read(ref finished))
                    StatusText = string.Format(CultureInfo.CurrentCulture, Strings.DataPump_Progress, p.RowsCopied, p.BatchesProcessed);
            });

            var result = await DataPump.RunAsync(sourceSession, targetSession, options, progress, _cts.Token);
            Volatile.Write(ref finished, true);
            StatusText = string.Format(CultureInfo.CurrentCulture, Strings.DataPump_Completed, result.RowsCopied, result.BatchesProcessed);
        }
        catch (OperationCanceledException)
        {
            Volatile.Write(ref finished, true);
            StatusText = Strings.DataPump_Cancelled;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Volatile.Write(ref finished, true);
            ErrorMessage = ex.Message;
            StatusText = string.Empty;
        }
        finally
        {
            Volatile.Write(ref finished, true);
            IsBusy = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    private bool CanCancel() => IsBusy && _cts is not null;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _cts?.Cancel();
}
