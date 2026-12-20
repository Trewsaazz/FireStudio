using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.App.Features.TableData;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SqlEditor;

// One SELECT result set shown in the SQL editor's Results pane, with its own loaded rows,
// filter, sort order, and optional open-cursor state.
public sealed partial class ScriptResultTab : ObservableObject
{
    private readonly List<object?[]> _loaded = [];
    private readonly Dictionary<object?[], int> _loadOrder = new(ReferenceEqualityComparer.Instance);
    private ObservableCollection<object?[]> _visible = [];
    private ResultComparer? _sort;

    public ScriptResultTab(int queryNumber, string header, string? toolTip, QueryResultData? result = null)
    {
        QueryNumber = queryNumber;
        Header = header;
        ToolTip = toolTip;
        if (result is not null)
            LoadInitial(result);
    }

    public int QueryNumber { get; }

    [ObservableProperty]
    public partial bool IsPinned { get; set; }

    public QueryExecutionStatsData? ExecutionStats { get; set; }

    public TimeSpan? Elapsed { get; set; }

    [ObservableProperty]
    public partial string Header { get; set; }

    public string? ToolTip { get; }

    public IReadOnlyList<ResultColumn> Columns { get; private set; } = [];

    public IReadOnlyList<object?[]> Rows => _visible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterStatus))]
    public partial bool HasMoreRows { get; set; }

    public string FilterText
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            OnPropertyChanged();
            Rebuild();
        }
    } = string.Empty;

    public string? FilterStatus => FilterText.Length == 0
        ? null
        : string.Format(CultureInfo.CurrentCulture, HasMoreRows ? Strings.SqlEditor_FilterCountLoaded : Strings.SqlEditor_FilterCount,
            Rows.Count, _loaded.Count);

    public int? SortColumn => _sort?.Column;

    public ListSortDirection? SortDirection => _sort?.Direction;

    public int LoadedCount => _loaded.Count;

    public void LoadInitial(QueryResultData? result)
    {
        _loaded.Clear();
        _loadOrder.Clear();
        _sort = null;
        Columns = result?.Columns ?? [];
        foreach (var row in result?.Rows ?? [])
            AddLoaded(row);
        Rebuild();
    }

    private void AddLoaded(object?[] row)
    {
        _loadOrder[row] = _loaded.Count;
        _loaded.Add(row);
    }

    public void Append(IReadOnlyList<object?[]> rows)
    {
        foreach (var row in rows)
        {
            AddLoaded(row);
            if (!Matches(row))
                continue;
            if (_sort is null)
                _visible.Add(row);
            else
                _visible.Insert(InsertionPoint(row, _sort), row);
        }
        OnPropertyChanged(nameof(FilterStatus));
    }

    public void SortBy(int column)
    {
        if (column < 0 || column >= Columns.Count)
            return;

        _sort = _sort?.Column != column ? new ResultComparer(column, Columns[column].Kind, ListSortDirection.Ascending, Order)
            : _sort.Direction == ListSortDirection.Ascending ? new ResultComparer(column, Columns[column].Kind, ListSortDirection.Descending, Order)
            : null;
        Rebuild();
    }

    public string CopyText(ResultCopyFormat format, IEnumerable<object?[]> rows, IReadOnlyList<int> columns)
    {
        var picked = columns.Select(i => Columns[i]).ToList();
        var values = rows.Select(row => columns.Select(i => row[i]).ToArray());
        return format switch
        {
            ResultCopyFormat.Csv => ResultExport.ToCsv(picked, values),
            ResultCopyFormat.Inserts => ResultExport.ToInserts(picked, values),
            _ => ResultExport.ToTsv(picked, values),
        };
    }

    private int Order(object?[] row) => _loadOrder[row];

    private int InsertionPoint(object?[] row, ResultComparer sort)
    {
        int low = 0, high = _visible.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (sort.Compare(_visible[middle], row) <= 0)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }

    private bool Matches(object?[] row)
    {
        var filter = FilterText;
        if (filter.Length == 0)
            return true;
        foreach (var value in row)
        {
            if (value is not null && ValueFormatter.Format(value).Contains(filter, StringComparison.CurrentCultureIgnoreCase))
                return true;
        }
        return false;
    }

    private void Rebuild()
    {
        var rows = _loaded.Where(Matches).ToList();
        if (_sort is not null)
            rows.Sort(_sort.Compare);
        _visible = new ObservableCollection<object?[]>(rows);
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(SortColumn));
        OnPropertyChanged(nameof(SortDirection));
        OnPropertyChanged(nameof(FilterStatus));
    }
}
