using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Monitoring;

// Selectivity is Firebird's stored 1 / (distinct keys); null until it has been computed.
public sealed record IndexStatistic(string Table, string Name, string Columns, bool Unique, bool Inactive,
    double? Selectivity, string Usage)
{
    public long? DistinctKeys => Selectivity is > 0 ? (long)Math.Round(1 / Selectivity.Value) : null;
    public string State => Inactive ? Strings.Idx_Inactive : Strings.Idx_Active;
    public string Kind => Unique ? Strings.Idx_Unique : string.Empty;
}

// The database's indexes with their selectivity, recomputed on request, and which of them the statements
// the user checked (or a trace captured) have been seen to use.
public sealed partial class IndexStatisticsViewModel : DocumentViewModel, IDatabaseDocument
{
    private const string IndexSql = """
        select trim(i.rdb$relation_name), trim(i.rdb$index_name), coalesce(i.rdb$unique_flag, 0),
               coalesce(i.rdb$index_inactive, 0), i.rdb$statistics
        from rdb$indices i
        where coalesce(i.rdb$system_flag, 0) = 0
          and i.rdb$relation_name not starting with 'RDB$' and i.rdb$relation_name not starting with 'MON$'
          and i.rdb$relation_name not starting with 'SEC$'
        order by 1, 2
        """;

    private const string SegmentSql = """
        select trim(rdb$index_name), trim(rdb$field_name)
        from rdb$index_segments order by rdb$index_name, rdb$field_position
        """;

    private IReadOnlyList<IndexStatistic> _loaded = [];

    public IndexStatisticsViewModel(ActiveConnection connection, string databaseName)
        : base(ContentIdFor(connection), string.Format(CultureInfo.CurrentCulture, Strings.Idx_Tab, databaseName))
    {
        Connection = connection;
    }

    public static string ContentIdFor(ActiveConnection connection) => $"database.indexStatistics:{connection.Id}";
    public ActiveConnection Connection { get; }
    public bool HasChanges => false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial IReadOnlyList<IndexStatistic> Indexes { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial bool HasLoaded { get; private set; }

    public bool ShowEmpty => HasLoaded && Indexes.Count == 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RecomputeSelectedCommand))]
    public partial IndexStatistic? SelectedIndex { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand), nameof(RecomputeSelectedCommand), nameof(RecomputeAllCommand), nameof(CheckUsageCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string? Error { get; private set; }

    [ObservableProperty]
    public partial string? Status { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckUsageCommand))]
    public partial string UsageSql { get; set; } = string.Empty;

    private bool CanRun() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task RefreshAsync() => RunAsync(ReloadAsync);

    private bool CanRecomputeSelected() => !IsBusy && SelectedIndex is { Inactive: false };

    [RelayCommand(CanExecute = nameof(CanRecomputeSelected))]
    private Task RecomputeSelectedAsync() => RunAsync(async () =>
    {
        var index = SelectedIndex!;
        await RecomputeAsync([index.Name]);
        await ReloadAsync();
        Status = string.Format(CultureInfo.CurrentCulture, Strings.Idx_Recomputed, 1);
    });

    // Inactive indexes have no entries to count, so they are left out.
    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task RecomputeAllAsync() => RunAsync(async () =>
    {
        var names = _loaded.Where(index => !index.Inactive).Select(index => index.Name).ToArray();
        await RecomputeAsync(names);
        await ReloadAsync();
        Status = string.Format(CultureInfo.CurrentCulture, Strings.Idx_Recomputed, names.Length);
    });

    private bool CanCheckUsage() => !IsBusy && !string.IsNullOrWhiteSpace(UsageSql);

    // Reads the plan Firebird would use for the statement and remembers the indexes in it.
    [RelayCommand(CanExecute = nameof(CanCheckUsage))]
    private Task CheckUsageAsync() => RunAsync(async () =>
    {
        var plan = await Connection.Checker.GetExecutionPlanAsync(UsageSql.Trim(), CancellationToken.None);
        var text = string.IsNullOrWhiteSpace(plan.Compact) ? plan.Detailed : plan.Compact;
        if (string.IsNullOrWhiteSpace(text))
            throw new CoreException(Strings.Idx_NoPlan, CoreErrorKind.Database);
        var found = IndexUsageEvidence.Record(Connection.Id, plan.Compact + Environment.NewLine + plan.Detailed);
        Apply();
        Status = found.Count == 0
            ? Strings.Idx_PlanUsesNoIndex
            : string.Format(CultureInfo.CurrentCulture, Strings.Idx_PlanUses, string.Join(", ", found));
    });

    [RelayCommand]
    private void ClearUsage()
    {
        IndexUsageEvidence.Clear(Connection.Id);
        Apply();
        Status = null;
    }

    private async Task RunAsync(Func<Task> work)
    {
        IsBusy = true;
        Error = null;
        Status = null;
        try
        {
            await work();
        }
        catch (CoreException error)
        {
            Error = error.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    // One transaction for the whole set: all recomputed or none, with Firebird's error (permissions) kept.
    private async Task RecomputeAsync(IEnumerable<string> names)
    {
        using var transaction = await Connection.Session.BeginTransactionAsync();
        foreach (var name in names)
            await transaction.ExecuteAsync("set statistics index " + Ddl.Quote(name));
        await transaction.CommitAsync();
    }

    private async Task ReloadAsync()
    {
        var indexes = await Connection.Session.ExecuteAsync(IndexSql);
        var segments = (await Connection.Session.ExecuteAsync(SegmentSql)).Rows
            .GroupBy(row => (string)row[0]!, row => (string)row[1]!)
            .ToDictionary(group => group.Key, group => string.Join(", ", group));
        HasLoaded = true;
        _loaded = indexes.Rows.Select(row => new IndexStatistic(
            (string)row[0]!, (string)row[1]!, segments.GetValueOrDefault((string)row[1]!, Strings.Idx_Expression),
            Convert.ToInt64(row[2], CultureInfo.InvariantCulture) != 0, Convert.ToInt64(row[3], CultureInfo.InvariantCulture) != 0,
            row[4] is null ? null : Convert.ToDouble(row[4], CultureInfo.InvariantCulture), string.Empty)).ToArray();
        Apply();
    }

    // Shows the loaded indexes with what has been seen of their use, keeping the selection.
    private void Apply()
    {
        var selected = SelectedIndex?.Name;
        Indexes = [.. _loaded.Select(index => index with
        {
            Usage = index.Inactive ? Strings.Idx_UsageInactive
                : IndexUsageEvidence.WasSeen(Connection.Id, index.Name) ? Strings.Idx_UsageSeen : Strings.Idx_UsageNone,
        })];
        SelectedIndex = selected is null ? null : Indexes.FirstOrDefault(index => index.Name == selected);
    }
}
