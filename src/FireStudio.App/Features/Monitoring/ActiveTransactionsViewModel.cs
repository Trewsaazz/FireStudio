using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.App.Connections;
using FireStudio.App.Resources;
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

public sealed partial class ActiveTransactionsViewModel : MonitorViewModel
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

    public ActiveTransactionsViewModel(ActiveConnection connection, string databaseName)
        : base(connection, ContentIdFor(connection), string.Format(CultureInfo.CurrentCulture, Strings.Monitor_Tab, databaseName))
    {
    }

    public static string ContentIdFor(ActiveConnection connection) => $"database.activeTransactions:{connection.Id}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial IReadOnlyList<MonitoredTransaction> Transactions { get; private set; } = [];

    protected override int RowCount => Transactions.Count;

    protected override async Task CaptureAsync(IDatabaseTransaction snapshot, CancellationToken cancellationToken)
    {
        var result = await snapshot.ExecuteAsync(SnapshotSql, cancellationToken: cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        Transactions = result.Rows.Select(row => new MonitoredTransaction(
            (long)row[0]!, (long)row[1]!, (string)row[2]!, (long)row[3]!, (DateTime)row[4]!,
            TimeSpan.FromSeconds(Math.Max(0, (long)row[5]!)), (long)row[6]!, (long)row[7]! != 0)).ToArray();
    }
}
