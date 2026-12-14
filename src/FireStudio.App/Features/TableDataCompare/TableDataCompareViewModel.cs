using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.TableData;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.TableDataCompare;

public enum TableCompareFilter
{
    All,
    Changed,
    LeftOnly,
    RightOnly,
}

public sealed record TableCompareConnection(ActiveConnection Active)
{
    public string Name { get; } = DatabaseNames.FromPath(Active.Session.Settings.Database);

    public string Location { get; } = string.IsNullOrEmpty(Active.Session.Settings.Host)
        ? Active.Session.Settings.Database
        : $"{Active.Session.Settings.Host}/{Active.Session.Settings.Port}:{Active.Session.Settings.Database}";
}

public sealed partial class TableCompareInput(Action changed, string? preferredTable) : ObservableObject, IDisposable
{
    private CancellationTokenSource? _load;
    private bool _disposed;

    internal Task Loading { get; private set; } = Task.CompletedTask;

    [ObservableProperty]
    public partial TableCompareConnection? Connection { get; set; }

    [ObservableProperty]
    public partial string? Table { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<string> Tables { get; private set; } = [];

    [ObservableProperty]
    public partial string? Error { get; private set; }

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    partial void OnTableChanged(string? value) => changed();

    internal void Set(TableCompareConnection? connection, string? table)
    {
        if (ReferenceEquals(Connection, connection))
        {
            Table = table;
            return;
        }

        preferredTable = table;
        Connection = connection;
    }

    partial void OnConnectionChanged(TableCompareConnection? value)
    {
        if (_disposed)
            return;
        _load?.Cancel();
        _load = null;
        var preferred = preferredTable ?? Table;
        preferredTable = null;
        Table = null;
        Tables = [];
        Error = null;
        IsLoading = value is not null;
        changed();
        if (value is not null)
            Loading = Task.WhenAll(Loading, LoadAsync(value.Active.Session, preferred));
    }

    private async Task LoadAsync(IDatabaseSession session, string? preferred)
    {
        using var cts = new CancellationTokenSource();
        _load = cts;
        try
        {
            using var attachment = await session.OpenAnotherAsync(cts.Token);
            var tables = await attachment.ListObjectsAsync(DatabaseObjectType.Table, cancellationToken: cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            Tables = tables.Where(TableComparison.SupportsTable).Select(table => table.Name).Order(StringComparer.Ordinal).ToArray();
            if (preferred is not null && Tables.Contains(preferred, StringComparer.Ordinal))
                Table = preferred;
            if (Tables.Count == 0)
                Error = Strings.DataCompare_NoTables;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (CoreException ex)
        {
            if (!cts.IsCancellationRequested)
                Error = ex.Message;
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

    public void Dispose()
    {
        _disposed = true;
        _load?.Cancel();
    }
}

public sealed partial class TableCompareKeyColumn(string name, bool isSelected, Action changed) : ObservableObject
{
    public string Name { get; } = name;

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = isSelected;

    partial void OnIsSelectedChanged(bool value) => changed();
}

public sealed class TableCompareRow
{
    private readonly IReadOnlyList<(int Index, string Name)> _keys;
    internal RowDifference Difference { get; }

    internal TableCompareRow(RowDifference difference, IReadOnlyList<(int Index, string Name)> keys)
    {
        Difference = difference;
        _keys = keys;
    }

    public string KindKey => Difference.Kind.ToString();

    public string Status => Difference.Kind switch
    {
        RowDifferenceKind.LeftOnly => Strings.DataCompare_LeftOnly,
        RowDifferenceKind.RightOnly => Strings.DataCompare_RightOnly,
        _ => Strings.DataCompare_Changed,
    };

    public string Key => string.Join("  ·  ", _keys.Select(key =>
        $"{key.Name} = {ValueFormatter.SingleLine(ValueFormatter.Format((Difference.Left ?? Difference.Right!)[key.Index]))}"));
}

public sealed record TableCompareCell(string Name, string Left, string Right, string Status, bool LeftIsNull, bool RightIsNull);

public sealed partial class TableDataCompareViewModel : DocumentViewModel, IDisposable
{
    private readonly ConnectionManager _manager;
    private ComparisonShape? _shape;
    private CancellationTokenSource? _prepare;
    private CancellationTokenSource? _compare;
    private bool _disposed;
    private bool _swapping;

    public TableDataCompareViewModel(ConnectionManager manager, int number, ActiveConnection? source = null, string? table = null)
        : base($"data-compare:{number}", string.Format(CultureInfo.CurrentCulture, Strings.DataCompare_Title, number))
    {
        _manager = manager;
        foreach (var active in manager.Connections)
            Connections.Add(new(active));
        var left = Connections.FirstOrDefault(item => item.Active == source) ?? Connections.FirstOrDefault();
        var right = Connections.FirstOrDefault(item => item != left);
        Left = new(SelectionChanged, table);
        Right = new(SelectionChanged, right is not null ? table : null);
        Left.Connection = left;
        Right.Connection = right ?? left;
        _manager.Added += OnAdded;
        _manager.Removed += OnRemoved;
    }

    public override DocumentIcon Icon => DocumentIcon.Compare;
    public ObservableCollection<TableCompareConnection> Connections { get; } = [];
    public TableCompareInput Left { get; }
    public TableCompareInput Right { get; }
    internal Task Preparing { get; private set; } = Task.CompletedTask;

    [ObservableProperty]
    public partial IReadOnlyList<TableCompareKeyColumn> KeyColumns { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOmissions), nameof(OmissionsLabel))]
    public partial IReadOnlyList<string> Omissions { get; private set; } = [];

    public bool HasOmissions => Omissions.Count != 0;
    public string OmissionsLabel => string.Format(CultureInfo.CurrentCulture, Strings.DataCompare_Omissions, Omissions.Count);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CompareCommand))]
    public partial bool HasKey { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeInputs))]
    [NotifyCanExecuteChangedFor(nameof(CompareCommand), nameof(CancelCommand), nameof(SwapCommand))]
    public partial bool IsComparing { get; private set; }

    public bool CanChangeInputs => !IsComparing;

    public string MatchKeyLabel
    {
        get
        {
            var selected = KeyColumns.Where(column => column.IsSelected).Select(column => column.Name).ToArray();
            return selected.Length == 0
                ? Strings.DataCompare_KeyColumns
                : string.Format(CultureInfo.CurrentCulture, Strings.DataCompare_MatchKeyLabel, string.Join(", ", selected));
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyGuidance))]
    public partial string? Status { get; private set; }

    [ObservableProperty]
    public partial string? Error { get; private set; }

    [ObservableProperty]
    public partial string? Summary { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChangedChipLabel))]
    public partial int ChangedCount { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LeftOnlyChipLabel))]
    public partial int LeftOnlyCount { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RightOnlyChipLabel))]
    public partial int RightOnlyCount { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IdenticalChipLabel))]
    public partial int EqualCount { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowResultArea), nameof(ShowEmptyState))]
    public partial bool HasResults { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilterChanged), nameof(IsFilterLeftOnly), nameof(IsFilterRightOnly))]
    public partial TableCompareFilter ActiveFilter { get; private set; } = TableCompareFilter.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowResultArea), nameof(ShowEmptyState))]
    public partial IReadOnlyList<TableCompareRow> Rows { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<TableCompareRow> FilteredRows { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial TableCompareRow? SelectedRow { get; set; }

    public bool HasSelection => SelectedRow is not null;
    public bool ShowResultArea => HasResults && Rows.Count > 0;
    public bool ShowEmptyState => !ShowResultArea;
    public string EmptyGuidance => !string.IsNullOrEmpty(Status) ? Status : Strings.DataCompare_EmptyGuidance;
    public bool IsFilterChanged => ActiveFilter == TableCompareFilter.Changed;
    public bool IsFilterLeftOnly => ActiveFilter == TableCompareFilter.LeftOnly;
    public bool IsFilterRightOnly => ActiveFilter == TableCompareFilter.RightOnly;
    public string ChangedChipLabel => string.Format(CultureInfo.CurrentCulture, Strings.DataCompare_ChipChanged, ChangedCount);
    public string LeftOnlyChipLabel => string.Format(CultureInfo.CurrentCulture, Strings.DataCompare_ChipLeftOnly, LeftOnlyCount);
    public string RightOnlyChipLabel => string.Format(CultureInfo.CurrentCulture, Strings.DataCompare_ChipRightOnly, RightOnlyCount);
    public string IdenticalChipLabel => string.Format(CultureInfo.CurrentCulture, Strings.DataCompare_ChipIdentical, EqualCount);

    [ObservableProperty]
    public partial IReadOnlyList<TableCompareCell> Cells { get; private set; } = [];

    partial void OnSelectedRowChanged(TableCompareRow? value)
    {
        if (value is null || _shape is not { } shape)
        {
            Cells = [];
            return;
        }
        var row = value.Difference;
        Cells = shape.Columns.Select((column, i) =>
        {
            var left = row.Left?[i];
            var right = row.Right?[i];
            var changed = row.Kind == RowDifferenceKind.Changed && !TableComparison.ValuesEqual(left, right, column);
            return new TableCompareCell(column.Name, DisplayCell(row.Left, left), DisplayCell(row.Right, right),
                changed ? Strings.DataCompare_Changed : string.Empty, row.Left is not null && left is null, row.Right is not null && right is null);
        }).ToArray();
    }

    private static string DisplayCell(object?[]? row, object? value) => row is null ? "—" : value switch
    {
        null => Strings.DataCompare_Null,
        byte[] bytes => "0x" + Convert.ToHexString(bytes),
        _ => ValueFormatter.Format(value),
    };

    private void SelectionChanged()
    {
        if (_disposed || _swapping)
            return;
        _prepare?.Cancel();
        _prepare = null;
        _compare?.Cancel();
        _shape = null;
        KeyColumns = [];
        OnPropertyChanged(nameof(MatchKeyLabel));
        Omissions = [];
        HasKey = false;
        Error = null;
        ClearResults();
        Status = Strings.DataCompare_SelectTables;
        SwapCommand.NotifyCanExecuteChanged();
        if (Left.Connection is { } left && Right.Connection is { } right && Left.Table is { } a && Right.Table is { } b)
            Preparing = Task.WhenAll(Preparing, PrepareAsync(left.Active.Session, right.Active.Session, a, b));
    }

    private async Task PrepareAsync(IDatabaseSession left, IDatabaseSession right, string a, string b)
    {
        using var cts = new CancellationTokenSource();
        _prepare = cts;
        Status = Strings.DataCompare_LoadingColumns;
        try
        {
            using var leftAttachment = await left.OpenAnotherAsync(cts.Token);
            using var rightAttachment = ReferenceEquals(left, right) ? null : await right.OpenAnotherAsync(cts.Token);
            var leftTable = await TableComparison.DescribeAsync(leftAttachment, a, cts.Token);
            var rightTable = await TableComparison.DescribeAsync(rightAttachment ?? leftAttachment, b, cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            var shape = TableComparison.MatchColumns(leftTable, rightTable);
            _shape = shape;
            Omissions = shape.Omissions;
            KeyColumns = shape.Columns.Select(column => new TableCompareKeyColumn(column.Name,
                shape.DefaultKey.Contains(column.Name, StringComparer.Ordinal), KeyChanged)).ToArray();
            KeyChanged();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (CoreException ex)
        {
            if (!cts.IsCancellationRequested)
            {
                Status = null;
                Error = ex.Message;
            }
        }
        finally
        {
            if (_prepare == cts)
                _prepare = null;
        }
    }

    private void KeyChanged()
    {
        if (_disposed)
            return;
        _compare?.Cancel();
        ClearResults();
        Error = null;
        HasKey = KeyColumns.Any(column => column.IsSelected);
        OnPropertyChanged(nameof(MatchKeyLabel));
        Status = HasKey ? null : KeyColumns.Count == 0 ? Strings.DataCompare_NoColumns : Strings.DataCompare_ChooseKey;
    }

    private void ClearResults()
    {
        HasResults = false;
        ChangedCount = 0;
        LeftOnlyCount = 0;
        RightOnlyCount = 0;
        EqualCount = 0;
        ActiveFilter = TableCompareFilter.All;
        SelectedRow = null;
        FilteredRows = [];
        Rows = [];
        Summary = null;
    }

    private bool CanSwap() => !_disposed && !IsComparing && (Left.Connection is not null || Right.Connection is not null);

    [RelayCommand(CanExecute = nameof(CanSwap))]
    private void Swap()
    {
        if (!CanSwap())
            return;
        var leftConnection = Left.Connection;
        var leftTable = Left.Table;
        var rightConnection = Right.Connection;
        var rightTable = Right.Table;

        _swapping = true;
        try
        {
            Left.Set(rightConnection, rightTable);
            Right.Set(leftConnection, leftTable);
        }
        finally
        {
            _swapping = false;
        }
        SelectionChanged();
    }

    [RelayCommand]
    private void ToggleFilter(TableCompareFilter filter)
    {
        ActiveFilter = ActiveFilter == filter ? TableCompareFilter.All : filter;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var filtered = ActiveFilter switch
        {
            TableCompareFilter.Changed => Rows.Where(row => row.Difference.Kind == RowDifferenceKind.Changed).ToArray(),
            TableCompareFilter.LeftOnly => Rows.Where(row => row.Difference.Kind == RowDifferenceKind.LeftOnly).ToArray(),
            TableCompareFilter.RightOnly => Rows.Where(row => row.Difference.Kind == RowDifferenceKind.RightOnly).ToArray(),
            _ => Rows,
        };
        FilteredRows = filtered;
        if (SelectedRow is null || !filtered.Contains(SelectedRow))
            SelectedRow = filtered.FirstOrDefault();
    }

    private bool CanCompare() => !_disposed && !IsComparing && HasKey;
    private bool CanCancel() => IsComparing;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _compare?.Cancel();

    [RelayCommand(CanExecute = nameof(CanCompare))]
    private async Task CompareAsync()
    {
        if (!CanCompare() || _shape is not { } shape || Left.Connection is not { } left || Right.Connection is not { } right
            || Left.Table is not { } a || Right.Table is not { } b)
            return;
        var keys = KeyColumns.Where(column => column.IsSelected).Select(column => column.Name).ToArray();
        using var cts = new CancellationTokenSource();
        _compare = cts;
        IsComparing = true;
        ClearResults();
        Error = null;
        Status = Strings.DataCompare_Comparing;
        try
        {
            var result = await TableComparison.CompareAsync(left.Active.Session, right.Active.Session, a, b, shape, keys, cts.Token);
            var indexes = shape.Columns.Select((column, index) => (Index: index, column.Name)).Where(column => keys.Contains(column.Name)).ToArray();
            var rows = await Task.Run(() => result.Differences.Select(row => new TableCompareRow(row, indexes)).ToArray(), cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            Rows = rows;
            ChangedCount = result.Changed;
            LeftOnlyCount = result.LeftOnly;
            RightOnlyCount = result.RightOnly;
            EqualCount = result.Equal;
            HasResults = true;
            ActiveFilter = TableCompareFilter.All;
            FilteredRows = rows;
            SelectedRow = rows.FirstOrDefault();
            Summary = string.Format(CultureInfo.CurrentCulture, Strings.DataCompare_Summary, result.LeftOnly, result.RightOnly, result.Changed, result.Equal);
            Status = rows.Length != 0 ? null : shape.Omissions.Count == 0 ? Strings.DataCompare_NoDifferences : Strings.DataCompare_NoComparedDifferences;
        }
        catch (Exception ex) when (cts.IsCancellationRequested && ex is OperationCanceledException or CoreException or TableComparisonException)
        {
            if (Status == Strings.DataCompare_Comparing && !_disposed)
                Status = Strings.DataCompare_Cancelled;
        }
        catch (Exception ex) when (ex is CoreException or TableComparisonException)
        {
            Status = null;
            Error = ex.Message;
        }
        finally
        {
            _compare = null;
            IsComparing = false;
        }
    }

    private void OnAdded(object? sender, ActiveConnection active)
    {
        var item = new TableCompareConnection(active);
        Connections.Add(item);
        Left.Connection ??= item;
        Right.Connection ??= item;
    }

    private void OnRemoved(object? sender, ActiveConnection active)
    {
        var item = Connections.First(candidate => candidate.Active == active);
        if (Left.Connection == item)
            Left.Connection = null;
        if (Right.Connection == item)
            Right.Connection = null;
        Connections.Remove(item);
    }

    internal Task StopAsync()
    {
        Dispose();
        return Task.WhenAll(Left.Loading, Right.Loading, Preparing, CompareCommand.ExecutionTask ?? Task.CompletedTask);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _manager.Added -= OnAdded;
        _manager.Removed -= OnRemoved;
        _prepare?.Cancel();
        _compare?.Cancel();
        Left.Dispose();
        Right.Dispose();
        CompareCommand.NotifyCanExecuteChanged();
    }
}
