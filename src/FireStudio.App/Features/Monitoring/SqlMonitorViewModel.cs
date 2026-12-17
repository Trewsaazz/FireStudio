using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.App.Connections;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Monitoring;

// One statement prepared on another attachment. Started and Elapsed are null while it is idle.
public sealed record MonitoredStatement(long Id, long AttachmentId, long? TransactionId, string User, long State,
    DateTime? Started, TimeSpan? Elapsed, string SqlText)
{
    public string StateLabel => State switch
    {
        0 => Strings.Monitor_Idle,
        1 => Strings.Monitor_Active,
        2 => Strings.Monitor_Stalled,
        _ => Strings.Monitor_Unknown,
    };

    // The statement on a single line, for the grid; the full text shows under it.
    public string SqlPreview => string.Join(' ', SqlText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

// Live statements: what other attachments are running or holding open as a cursor right now.
public sealed partial class SqlMonitorViewModel : MonitorViewModel
{
    // The text is a BLOB, so it is cut to the first 8,000 characters; statements without text
    // (internal ones) come back empty. Idle statements are prepared but not running.
    private const string SnapshotSql = """
        select s.mon$statement_id, s.mon$attachment_id, s.mon$transaction_id, trim(trailing from a.mon$user),
               s.mon$state, cast(s.mon$timestamp as timestamp),
               datediff(second from s.mon$timestamp to current_timestamp),
               cast(substring(s.mon$sql_text from 1 for 8000) as varchar(8000))
        from mon$statements s
        join mon$attachments a on a.mon$attachment_id = s.mon$attachment_id
        where s.mon$attachment_id <> current_connection
        order by s.mon$state desc, s.mon$timestamp, s.mon$statement_id
        """;

    private IReadOnlyList<MonitoredStatement> _all = [];

    public SqlMonitorViewModel(ActiveConnection connection, string databaseName)
        : base(connection, ContentIdFor(connection), string.Format(CultureInfo.CurrentCulture, Strings.SqlMonitor_Tab, databaseName))
    {
        LiveTrace = new TraceViewModel(connection, databaseName);
    }

    public static string ContentIdFor(ActiveConnection connection) => $"database.sqlMonitor:{connection.Id}";

    public TraceViewModel LiveTrace { get; }

    public override Task StopAsync() => Task.WhenAll(base.StopAsync(), LiveTrace.StopAsync());

    public override void Dispose()
    {
        LiveTrace.Dispose();
        base.Dispose();
    }

    // The statements shown: running and stalled ones, plus idle ones when ShowIdle is on.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial IReadOnlyList<MonitoredStatement> Statements { get; private set; } = [];

    [ObservableProperty]
    public partial MonitoredStatement? SelectedStatement { get; set; }

    [ObservableProperty]
    public partial bool ShowIdle { get; set; }

    protected override int RowCount => Statements.Count;

    partial void OnShowIdleChanged(bool value) => Apply();

    protected override async Task CaptureAsync(IDatabaseTransaction snapshot, CancellationToken cancellationToken)
    {
        var result = await snapshot.ExecuteAsync(SnapshotSql, cancellationToken: cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        _all = result.Rows.Select(row => new MonitoredStatement(
            Convert.ToInt64(row[0], CultureInfo.InvariantCulture),
            Convert.ToInt64(row[1], CultureInfo.InvariantCulture),
            row[2] is null ? null : Convert.ToInt64(row[2], CultureInfo.InvariantCulture),
            row[3] as string ?? string.Empty,
            Convert.ToInt64(row[4], CultureInfo.InvariantCulture),
            row[5] as DateTime?,
            row[6] is null ? null : TimeSpan.FromSeconds(Math.Max(0, Convert.ToInt64(row[6], CultureInfo.InvariantCulture))),
            row[7] as string ?? string.Empty)).ToArray();
        Apply();
    }

    // Filters the last read and keeps the selected statement selected when it is still there.
    private void Apply()
    {
        var selected = SelectedStatement;
        Statements = ShowIdle ? _all : _all.Where(statement => statement.State != 0).ToArray();
        SelectedStatement = selected is null ? null : Statements.FirstOrDefault(statement => statement.Id == selected.Id);
    }
}
