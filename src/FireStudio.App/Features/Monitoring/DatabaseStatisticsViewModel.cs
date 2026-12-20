using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.Maintenance;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Monitoring;

public sealed record StatisticCounter(string Group, string Label, long Value);

// Database statistics in one tab. The counters come from the monitoring tables like the other monitors;
// the physical report (page fill, fragmentation, record versions) is gstat through the Services Manager,
// run on demand because it reads every page.
public sealed partial class DatabaseStatisticsViewModel : MonitorViewModel
{
    private const string SnapshotSql = """
        select d.mon$page_size, d.mon$pages, d.mon$oldest_transaction, d.mon$oldest_active, d.mon$oldest_snapshot,
               d.mon$next_transaction, d.mon$page_buffers, d.mon$sweep_interval,
               i.mon$page_reads, i.mon$page_writes, i.mon$page_fetches, i.mon$page_marks,
               r.mon$record_seq_reads, r.mon$record_idx_reads, r.mon$record_inserts, r.mon$record_updates,
               r.mon$record_deletes, r.mon$record_backouts, r.mon$record_purges, r.mon$record_expunges
        from mon$database d
        join mon$io_stats i on i.mon$stat_id = d.mon$stat_id and i.mon$stat_group = 0
        join mon$record_stats r on r.mon$stat_id = d.mon$stat_id and r.mon$stat_group = 0
        """;

    // Collects utility output as it arrives, so every line is in when the run returns.
    private sealed class LineCollector : IProgress<string>
    {
        private readonly List<string> _lines = [];
        public void Report(string value) { lock (_lines) _lines.Add(value); }
        public string[] Lines() { lock (_lines) return [.. _lines]; }
    }

    private CancellationTokenSource? _report;
    private Task? _reportTask;

    public DatabaseStatisticsViewModel(ActiveConnection connection, string databaseName)
        : base(connection, ContentIdFor(connection), string.Format(CultureInfo.CurrentCulture, Strings.Stat_Tab, databaseName))
    {
    }

    public static string ContentIdFor(ActiveConnection connection) => $"database.statistics:{connection.Id}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial IReadOnlyList<StatisticCounter> Counters { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<PhysicalTable> Tables { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<PhysicalIndex> Indexes { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    public partial string ReportText { get; private set; } = string.Empty;

    public bool HasReport => ReportText.Length > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunReportCommand), nameof(CancelReportCommand))]
    public partial bool IsReportRunning { get; private set; }

    [ObservableProperty]
    public partial string? ReportStatus { get; private set; }

    [ObservableProperty]
    public partial string? ReportError { get; private set; }

    protected override int RowCount => Counters.Count;

    protected override async Task CaptureAsync(IDatabaseTransaction snapshot, CancellationToken cancellationToken)
    {
        var result = await snapshot.ExecuteAsync(SnapshotSql, cancellationToken: cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (result.Rows.Count == 0)
        {
            Counters = [];
            return;
        }

        var row = result.Rows[0];
        long Value(int column) => row[column] is null ? 0 : Convert.ToInt64(row[column], CultureInfo.InvariantCulture);
        StatisticCounter Counter(string group, string label, int column) => new(group, label, Value(column));

        Counters =
        [
            Counter(Strings.Stat_GroupPages, Strings.Stat_PageSize, 0),
            Counter(Strings.Stat_GroupPages, Strings.Stat_AllocatedPages, 1),
            Counter(Strings.Stat_GroupPages, Strings.Stat_PageBuffers, 6),
            Counter(Strings.Stat_GroupHorizon, Strings.Stat_OldestTransaction, 2),
            Counter(Strings.Stat_GroupHorizon, Strings.Stat_OldestActive, 3),
            Counter(Strings.Stat_GroupHorizon, Strings.Stat_OldestSnapshot, 4),
            Counter(Strings.Stat_GroupHorizon, Strings.Stat_NextTransaction, 5),
            new(Strings.Stat_GroupHorizon, Strings.Stat_ActiveGap, Value(5) - Value(3)),
            new(Strings.Stat_GroupHorizon, Strings.Stat_SweepGap, Value(4) - Value(2)),
            Counter(Strings.Stat_GroupHorizon, Strings.Stat_SweepInterval, 7),
            Counter(Strings.Stat_GroupIo, Strings.Stat_PageReads, 8),
            Counter(Strings.Stat_GroupIo, Strings.Stat_PageWrites, 9),
            Counter(Strings.Stat_GroupIo, Strings.Stat_PageFetches, 10),
            Counter(Strings.Stat_GroupIo, Strings.Stat_PageMarks, 11),
            Counter(Strings.Stat_GroupRecords, Strings.Stat_SeqReads, 12),
            Counter(Strings.Stat_GroupRecords, Strings.Stat_IdxReads, 13),
            Counter(Strings.Stat_GroupRecords, Strings.Stat_Inserts, 14),
            Counter(Strings.Stat_GroupRecords, Strings.Stat_Updates, 15),
            Counter(Strings.Stat_GroupRecords, Strings.Stat_Deletes, 16),
            Counter(Strings.Stat_GroupRecords, Strings.Stat_Backouts, 17),
            Counter(Strings.Stat_GroupRecords, Strings.Stat_Purges, 18),
            Counter(Strings.Stat_GroupRecords, Strings.Stat_Expunges, 19),
        ];
    }

    private bool CanRunReport() => !IsReportRunning;

    [RelayCommand(CanExecute = nameof(CanRunReport))]
    private Task RunReportAsync() => _reportTask = RunReportCoreAsync();

    private async Task RunReportCoreAsync()
    {
        using var report = new CancellationTokenSource();
        _report = report;
        var output = new LineCollector();
        IsReportRunning = true;
        ReportError = null;
        ReportStatus = Strings.Stat_ReportRunning;
        try
        {
            await new FirebirdMaintenance(Connection.Session.TransportSettings, AppContext.BaseDirectory)
                .StatisticsAsync(output, report.Token);
            var lines = output.Lines();
            (Tables, Indexes) = GstatReport.Parse(lines);
            ReportText = string.Join(Environment.NewLine, lines);
            ReportStatus = string.Format(CultureInfo.CurrentCulture, Strings.Stat_ReportCollected, DateTimeOffset.Now);
        }
        catch (OperationCanceledException)
        {
            ReportStatus = null;
        }
        catch (Exception error) when (error is CoreException or IOException or UnauthorizedAccessException)
        {
            // The utility's last line says why (access denied, unsupported target).
            var reason = output.Lines().LastOrDefault(line => !string.IsNullOrWhiteSpace(line));
            ReportError = reason is null ? error.Message : $"{error.Message} {reason.Trim()}";
            ReportStatus = null;
        }
        finally
        {
            _report = null;
            IsReportRunning = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsReportRunning))]
    private void CancelReport() => _report?.Cancel();

    public override void Dispose()
    {
        _report?.Cancel();
        base.Dispose();
    }

    public override async Task StopAsync()
    {
        _report?.Cancel();
        if (_reportTask is { } running)
            await running;
        await base.StopAsync();
    }
}
