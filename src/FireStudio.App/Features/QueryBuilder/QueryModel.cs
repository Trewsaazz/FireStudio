using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.App.Features.SqlEditor;
using FireStudio.Bridge;

namespace FireStudio.App.Features.QueryBuilder;

[JsonConverter(typeof(JsonStringEnumConverter<QueryJoinKind>))]
public enum QueryJoinKind
{
    Inner,
    Left,
    Right,
    Full,
}

[JsonConverter(typeof(JsonStringEnumConverter<QueryAggregate>))]
public enum QueryAggregate
{
    None,
    Count,
    Sum,
    Avg,
    Min,
    Max,
}

[JsonConverter(typeof(JsonStringEnumConverter<QuerySort>))]
public enum QuerySort
{
    None,
    Ascending,
    Descending,
}

// A column of a table on the canvas. Ticking it puts it in the query's output columns; unticking
// takes it out.
public sealed partial class QueryTableColumn(QueryTable table, int index, string name, string dataType, bool isPrimaryKey, bool isForeignKey)
    : ObservableObject
{
    public QueryTable Table { get; } = table;

    // Its position in the table's column list.
    public int Index { get; } = index;

    // As stored.
    public string Name { get; } = name;

    public string DataType { get; } = dataType;

    public bool IsPrimaryKey { get; } = isPrimaryKey;

    public bool IsForeignKey { get; } = isForeignKey;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    // How the query refers to it: "C.NAME", "C.\"Mixed Case\"".
    public string Reference => Table.Alias + "." + SqlCompletion.NameText(Name);
}

// A table or view placed on the canvas, under an alias of its own.
public sealed partial class QueryTable : ObservableObject
{
    internal QueryTable(string name, string alias, bool isView, IEnumerable<QueryColumnState> columns, double x, double y)
    {
        Name = name;
        Alias = alias;
        IsView = isView;
        Columns = [.. columns.Select((c, i) => new QueryTableColumn(this, i, c.Name, c.DataType, c.IsPrimaryKey, c.IsForeignKey))];
        X = x;
        Y = y;
    }

    // As stored.
    public string Name { get; }

    // A plain upper-case alias, unique in the query.
    public string Alias { get; }

    public bool IsView { get; }

    public IReadOnlyList<QueryTableColumn> Columns { get; }

    // The card's top-left corner on the canvas.
    [ObservableProperty]
    public partial double X { get; set; }

    [ObservableProperty]
    public partial double Y { get; set; }

    // How FROM names it: "CUSTOMERS C".
    public string Reference => SqlCompletion.NameText(Name) + " " + Alias;

    public QueryTableColumn? Column(string name) => Columns.FirstOrDefault(c => c.Name == name);
}

// Two columns of two tables that the query joins on. Every join between the same two tables has the
// same orientation and kind: they become one JOIN ... ON a AND b. Left means the left column's table
// keeps its unmatched rows; Right the right one's.
public sealed partial class QueryJoin(QueryTableColumn left, QueryTableColumn right, QueryJoinKind kind) : ObservableObject
{
    public QueryTableColumn Left { get; } = left;

    public QueryTableColumn Right { get; } = right;

    [ObservableProperty]
    public partial QueryJoinKind Kind { get; set; } = kind;

    public bool Joins(QueryTable a, QueryTable b) =>
        (Left.Table == a && Right.Table == b) || (Left.Table == b && Right.Table == a);

    public bool Touches(QueryTable table) => Left.Table == table || Right.Table == table;
}

// A row of the output grid: a column the query selects, filters, groups or sorts on.
public sealed partial class QueryOutputColumn(QueryTableColumn column) : ObservableObject
{
    public QueryTableColumn Column { get; } = column;

    // "C.NAME", for the grid.
    public string Source => Column.Table.Alias + "." + Column.Name;

    // The AS name; empty for none.
    [ObservableProperty]
    public partial string OutputName { get; set; } = "";

    // Whether it is in the SELECT list; a hidden row can still filter or sort.
    [ObservableProperty]
    public partial bool Shown { get; set; } = true;

    [ObservableProperty]
    public partial QueryAggregate Aggregate { get; set; }

    [ObservableProperty]
    public partial QuerySort Sort { get; set; }

    // A condition on it, as typed: "> 10", "like 'A%'", "is null"; a bare value means "= value".
    [ObservableProperty]
    public partial string Criteria { get; set; } = "";
}

// What the query builder draws and the SQL it writes is made from: the tables on the canvas, the
// joins between them and the output grid's rows. Changed is raised after any change to them.
public sealed partial class QueryModel : ObservableObject
{
    private bool _syncing;

    public QueryModel()
    {
        Tables.CollectionChanged += (_, _) => OnChanged();
        Joins.CollectionChanged += (_, _) => OnChanged();
        Columns.CollectionChanged += OnColumnsChanged;
    }

    public ObservableCollection<QueryTable> Tables { get; } = [];

    public ObservableCollection<QueryJoin> Joins { get; } = [];

    public ObservableCollection<QueryOutputColumn> Columns { get; } = [];

    [ObservableProperty]
    public partial bool Distinct { get; set; }

    // FIRST n; 0 for every row.
    [ObservableProperty]
    public partial int First { get; set; }

    public event EventHandler? Changed;

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);

    partial void OnDistinctChanged(bool value) => OnChanged();

    partial void OnFirstChanged(int value) => OnChanged();

    // Places a table or view at (x, y) and joins it to the tables already there along the foreign
    // keys between them: one key per pair of tables, the first by name.
    public QueryTable AddTable(OutlineRelation relation, double x, double y, IReadOnlyList<OutlineForeignKey>? foreignKeys = null)
    {
        var keys = foreignKeys ?? [];
        var primaryKey = relation.PrimaryKey ?? [];
        var foreignKeyColumns = keys.Where(k => k.Table == relation.Name).SelectMany(k => k.Columns).ToHashSet();
        var table = new QueryTable(relation.Name, NewAlias(relation.Name), relation.IsView,
            (relation.Columns ?? []).Select(c => new QueryColumnState(c.Name, c.DataType, primaryKey.Contains(c.Name), foreignKeyColumns.Contains(c.Name))),
            x, y);
        Add(table);

        foreach (var key in keys)
        {
            if (key.Table == relation.Name)
                JoinByKey(key, table, Tables.FirstOrDefault(t => t != table && t.Name == key.ReferencedTable && !AreJoined(table, t)));
            if (key.ReferencedTable == relation.Name && key.Table != relation.Name)
                JoinByKey(key, Tables.FirstOrDefault(t => t != table && t.Name == key.Table && !AreJoined(table, t)), table);
        }
        return table;
    }

    private void JoinByKey(OutlineForeignKey key, QueryTable? from, QueryTable? to)
    {
        if (from is null || to is null)
            return;
        for (var i = 0; i < key.Columns.Count && i < key.ReferencedColumns.Count; i++)
            if (from.Column(key.Columns[i]) is { } left && to.Column(key.ReferencedColumns[i]) is { } right)
                Join(left, right);
    }

    public bool AreJoined(QueryTable a, QueryTable b) => Joins.Any(j => j.Joins(a, b));

    // Joins two columns of different tables; null if they are of the same table or already joined.
    // A join between two tables already joined takes the existing joins' orientation and kind.
    public QueryJoin? Join(QueryTableColumn a, QueryTableColumn b)
    {
        if (a.Table == b.Table)
            return null;
        var pair = Joins.FirstOrDefault(j => j.Joins(a.Table, b.Table));
        if (pair is not null && pair.Left.Table != a.Table)
            (a, b) = (b, a);
        if (Joins.Any(j => j.Left == a && j.Right == b))
            return null;

        var join = new QueryJoin(a, b, pair?.Kind ?? QueryJoinKind.Inner);
        join.PropertyChanged += OnItemChanged;
        Joins.Add(join);
        return join;
    }

    // Sets the kind of every join between the join's two tables.
    public void SetKind(QueryJoin join, QueryJoinKind kind)
    {
        foreach (var j in Joins.Where(j => j.Joins(join.Left.Table, join.Right.Table)).ToList())
            j.Kind = kind;
    }

    public void RemoveJoin(QueryJoin join)
    {
        join.PropertyChanged -= OnItemChanged;
        Joins.Remove(join);
    }

    // Takes a table off the canvas with its joins and output rows.
    public void RemoveTable(QueryTable table)
    {
        foreach (var join in Joins.Where(j => j.Touches(table)).ToList())
            RemoveJoin(join);
        foreach (var row in Columns.Where(c => c.Column.Table == table).ToList())
            Columns.Remove(row);
        table.PropertyChanged -= OnItemChanged;
        foreach (var column in table.Columns)
            column.PropertyChanged -= OnTableColumnChanged;
        Tables.Remove(table);
    }

    public void Clear()
    {
        foreach (var table in Tables.ToList())
            RemoveTable(table);
        Distinct = false;
        First = 0;
    }

    private void Add(QueryTable table)
    {
        table.PropertyChanged += OnItemChanged;
        foreach (var column in table.Columns)
            column.PropertyChanged += OnTableColumnChanged;
        Tables.Add(table);
    }

    // Ticking a column adds its output row; unticking removes its rows.
    private void OnTableColumnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_syncing || sender is not QueryTableColumn column || e.PropertyName != nameof(QueryTableColumn.IsSelected))
            return;
        if (column.IsSelected)
            Columns.Add(new QueryOutputColumn(column));
        else
            foreach (var row in Columns.Where(c => c.Column == column).ToList())
                Columns.Remove(row);
    }

    // Keeps the columns' ticks in step with the grid, whichever side changed it.
    private void OnColumnsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var row in e.OldItems?.Cast<QueryOutputColumn>() ?? [])
            row.PropertyChanged -= OnItemChanged;
        foreach (var row in e.NewItems?.Cast<QueryOutputColumn>() ?? [])
            row.PropertyChanged += OnItemChanged;

        _syncing = true;
        try
        {
            foreach (var column in Tables.SelectMany(t => t.Columns))
                column.IsSelected = Columns.Any(c => c.Column == column);
        }
        finally
        {
            _syncing = false;
        }
        OnChanged();
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e) => OnChanged();

    // The name's initials: CUSTOMERS → C, CUSTOMER_TOTALS → CT, "Mixed Case" → MC; then a number
    // when another table has it already or it reads like a keyword (ACCOUNT_STATUS → AS2).
    private string NewAlias(string name)
    {
        var initials = string.Concat(name.Split(['_', ' ', '$'], StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.FirstOrDefault(char.IsAsciiLetter))
            .Where(c => c != '\0')).ToUpperInvariant();
        if (initials.Length == 0)
            initials = "T";
        var alias = initials;
        for (var n = 2; Tables.Any(t => t.Alias == alias) || SqlLexer.IsReservedLooking(alias); n++)
            alias = initials + n;
        return alias;
    }

    public QueryModelState ToState() => new()
    {
        Tables = [.. Tables.Select(t => new QueryTableState(t.Name, t.Alias, t.IsView, t.X, t.Y,
            [.. t.Columns.Select(c => new QueryColumnState(c.Name, c.DataType, c.IsPrimaryKey, c.IsForeignKey))]))],
        Joins = [.. Joins.Select(j => new QueryJoinState(j.Left.Table.Alias, j.Left.Name, j.Right.Table.Alias, j.Right.Name, j.Kind))],
        Columns = [.. Columns.Select(c => new QueryOutputState(c.Column.Table.Alias, c.Column.Name, c.OutputName, c.Shown, c.Aggregate, c.Sort, c.Criteria))],
        Distinct = Distinct,
        First = First,
    };

    // Rebuilds a model from a saved state; anything that refers to a table or column the state does
    // not have is left out.
    public static QueryModel FromState(QueryModelState state)
    {
        var model = new QueryModel();
        foreach (var t in state.Tables ?? [])
        {
            if (string.IsNullOrEmpty(t.Name) || string.IsNullOrEmpty(t.Alias) || model.Tables.Any(e => e.Alias == t.Alias))
                continue;
            model.Add(new QueryTable(t.Name, t.Alias, t.IsView, t.Columns ?? [], t.X, t.Y));
        }

        QueryTableColumn? Find(string alias, string column) =>
            model.Tables.FirstOrDefault(t => t.Alias == alias)?.Column(column);

        foreach (var j in state.Joins ?? [])
            if (Find(j.LeftAlias, j.LeftColumn) is { } left && Find(j.RightAlias, j.RightColumn) is { } right)
                model.Join(left, right)?.Kind = j.Kind;
        foreach (var c in state.Columns ?? [])
            if (Find(c.Alias, c.Column) is { } column)
                model.Columns.Add(new QueryOutputColumn(column)
                {
                    OutputName = c.OutputName ?? "",
                    Shown = c.Shown,
                    Aggregate = c.Aggregate,
                    Sort = c.Sort,
                    Criteria = c.Criteria ?? "",
                });
        model.Distinct = state.Distinct;
        model.First = Math.Max(0, state.First);
        return model;
    }
}

// A QueryModel as session.json keeps it.
public sealed record QueryModelState
{
    public List<QueryTableState> Tables { get; init; } = [];

    public List<QueryJoinState> Joins { get; init; } = [];

    public List<QueryOutputState> Columns { get; init; } = [];

    public bool Distinct { get; init; }

    public int First { get; init; }
}

public sealed record QueryTableState(string Name, string Alias, bool IsView, double X, double Y, List<QueryColumnState> Columns);

public sealed record QueryColumnState(string Name, string DataType, bool IsPrimaryKey, bool IsForeignKey);

public sealed record QueryJoinState(string LeftAlias, string LeftColumn, string RightAlias, string RightColumn, QueryJoinKind Kind);

public sealed record QueryOutputState(
    string Alias, string Column, string OutputName, bool Shown, QueryAggregate Aggregate, QuerySort Sort, string Criteria);
