using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Monitoring;

public sealed record MonitoredTransaction(long Id, long AttachmentId, string User, long State, DateTime Started,
    TimeSpan Age, long Isolation, bool ReadOnly, bool IsOldestActive = false)
{
    public string OatLabel => IsOldestActive ? Strings.Monitor_OatBadge : string.Empty;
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
               t.mon$isolation_mode, t.mon$read_only,
               d.mon$oldest_transaction, d.mon$oldest_active, d.mon$oldest_snapshot, d.mon$next_transaction
        from mon$transactions t
        join mon$attachments a on a.mon$attachment_id = t.mon$attachment_id
        cross join mon$database d
        where t.mon$attachment_id <> current_connection
        order by t.mon$timestamp, t.mon$transaction_id
        """;

    private readonly IDialogService? _dialogs;

    public ActiveTransactionsViewModel(ActiveConnection connection, string databaseName, IDialogService? dialogs = null)
        : base(connection, ContentIdFor(connection), string.Format(CultureInfo.CurrentCulture, Strings.Monitor_Tab, databaseName))
    {
        _dialogs = dialogs;
    }

    public static string ContentIdFor(ActiveConnection connection) => $"database.activeTransactions:{connection.Id}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial IReadOnlyList<MonitoredTransaction> Transactions { get; private set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TerminateAttachmentCommand))]
    public partial MonitoredTransaction? SelectedTransaction { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HorizonSummary))]
    public partial long? OldestTransactionId { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HorizonSummary))]
    public partial long? OldestActiveTransactionId { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HorizonSummary))]
    public partial long? OldestSnapshotId { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HorizonSummary))]
    public partial long? NextTransactionId { get; private set; }

    public string HorizonSummary => OldestActiveTransactionId is { } oat && OldestTransactionId is { } oit && NextTransactionId is { } next
        ? string.Format(CultureInfo.CurrentCulture, Strings.Monitor_HorizonSummary, oat, oit, Math.Max(0, next - oat))
        : string.Empty;

    protected override int RowCount => Transactions.Count;

    private bool CanTerminateAttachment() => SelectedTransaction is not null && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanTerminateAttachment))]
    private async Task TerminateAttachmentAsync()
    {
        if (SelectedTransaction is not { } tx)
            return;

        if (_dialogs is not null && !_dialogs.Confirm(
                Strings.Monitor_TerminateAttachmentTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.Monitor_TerminateAttachmentConfirm, tx.AttachmentId, tx.User)))
            return;

        var ok = await ExecuteControlStatementAsync(
            "delete from mon$attachments where mon$attachment_id = ?",
            [tx.AttachmentId.ToString(CultureInfo.InvariantCulture)]);
        if (ok)
            await RefreshNowAsync();
    }

    protected override async Task CaptureAsync(IDatabaseTransaction snapshot, CancellationToken cancellationToken)
    {
        var result = await snapshot.ExecuteAsync(SnapshotSql, cancellationToken: cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        if (result.Rows.Count > 0 && result.Rows[0].Length >= 12)
        {
            var h = result.Rows[0];
            OldestTransactionId = h[8] is null ? null : Convert.ToInt64(h[8], CultureInfo.InvariantCulture);
            OldestActiveTransactionId = h[9] is null ? null : Convert.ToInt64(h[9], CultureInfo.InvariantCulture);
            OldestSnapshotId = h[10] is null ? null : Convert.ToInt64(h[10], CultureInfo.InvariantCulture);
            NextTransactionId = h[11] is null ? null : Convert.ToInt64(h[11], CultureInfo.InvariantCulture);
        }
        else
        {
            OldestTransactionId = null;
            OldestActiveTransactionId = null;
            OldestSnapshotId = null;
            NextTransactionId = null;
        }

        var oat = OldestActiveTransactionId;
        var selectedId = SelectedTransaction?.Id;
        Transactions = result.Rows.Select(row =>
        {
            var id = (long)row[0]!;
            return new MonitoredTransaction(
                id, (long)row[1]!, (string)row[2]!, (long)row[3]!, (DateTime)row[4]!,
                TimeSpan.FromSeconds(Math.Max(0, (long)row[5]!)), (long)row[6]!, (long)row[7]! != 0,
                oat.HasValue && id == oat.Value);
        }).ToArray();
        SelectedTransaction = selectedId is null ? null : Transactions.FirstOrDefault(t => t.Id == selectedId);
    }
}
