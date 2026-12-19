using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.QueryBuilder;

// A table or view the builder's list offers.
public sealed record QueryTableChoice(string Name, bool IsView, bool IsSystem);

// An entry of the output grid's Aggregate and Sort lists.
public sealed record QueryChoice<T>(T Value, string Label);

// What the builder asks the shell for: a new SQL tab on its database with the query, run at once or not.
public sealed record QuerySqlRequest(string Sql, SqlEditorTarget Target, bool Run);

// A query builder tab on one database: tables and views dragged onto a canvas, joined column to
// column (along foreign keys when they are added), with the output columns, criteria and sort in a
// grid under it. The SELECT they make is shown live; Run and Open in SQL Editor hand it to a new SQL
// tab, which runs it with its own grid, Stop and history. Like a SQL tab it keeps its query while
// its database is disconnected and attaches again when that database connects.
public sealed partial class QueryBuilderViewModel : DocumentViewModel, IDisposable
{
    private readonly ConnectionManager _connections;
    private SchemaOutline? _outline;
    private int _loads;
    private bool _isDisposed;

    public QueryBuilderViewModel(ConnectionManager connections, ActiveConnection connection, string databaseName, int number)
        : this(connections, SqlEditorTarget.Of(connection, databaseName), number, new QueryModel())
    {
    }

    // A builder for a database that may not be connected: it attaches when it is.
    public QueryBuilderViewModel(ConnectionManager connections, SqlEditorTarget target, int number, QueryModel model)
        : base(ContentIdFor(number), string.Empty)
    {
        _connections = connections;
        Target = target;
        Number = number;
        Model = model;
        model.Changed += OnModelChanged;
        connections.Added += OnConnectionAdded;
        connections.Removed += OnConnectionRemoved;
        Title = string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_Title, Name, target.DatabaseName);
        UpdateSql();
        Connection = connections.Connections.FirstOrDefault(target.Matches);
    }

    public override DocumentIcon Icon => DocumentIcon.QueryBuilder;

    public static string ContentIdFor(int number) => $"query:{number}";

    public static IReadOnlyList<QueryChoice<QueryAggregate>> AggregateChoices { get; } =
    [
        new(QueryAggregate.None, Strings.QueryBuilder_AggregateNone),
        new(QueryAggregate.Count, "COUNT"),
        new(QueryAggregate.Sum, "SUM"),
        new(QueryAggregate.Avg, "AVG"),
        new(QueryAggregate.Min, "MIN"),
        new(QueryAggregate.Max, "MAX"),
    ];

    public static IReadOnlyList<QueryChoice<QuerySort>> SortChoices { get; } =
    [
        new(QuerySort.None, Strings.QueryBuilder_SortNone),
        new(QuerySort.Ascending, Strings.QueryBuilder_SortAscending),
        new(QuerySort.Descending, Strings.QueryBuilder_SortDescending),
    ];

    // How the join menu (with its access key) or the line's tooltip (without) describes each kind
    // for this join's tables.
    public static string Describe(QueryJoin join, QueryJoinKind kind, bool accessKey = true)
    {
        var format = kind switch
        {
            QueryJoinKind.Left => Strings.QueryBuilder_JoinLeft,
            QueryJoinKind.Right => Strings.QueryBuilder_JoinRight,
            QueryJoinKind.Full => Strings.QueryBuilder_JoinFull,
            _ => Strings.QueryBuilder_JoinInner,
        };
        var table = kind == QueryJoinKind.Right ? join.Right.Table.Name : join.Left.Table.Name;
        if (!accessKey)
            return string.Format(CultureInfo.CurrentCulture, format.Replace("_", "", StringComparison.Ordinal), table);
        // A menu shows a doubled underscore as one.
        return string.Format(CultureInfo.CurrentCulture, format, table.Replace("_", "__", StringComparison.Ordinal));
    }

    public int Number { get; }

    // "Query 1".
    public string Name => string.Format(CultureInfo.CurrentCulture, Strings.QueryBuilder_Name, Number);

    public SqlEditorTarget Target { get; }

    public string DatabaseName => Target.DatabaseName;

    public QueryModel Model { get; }

    // The open database tables are read from; null while it is disconnected.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected), nameof(StatusText))]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    public partial ActiveConnection? Connection { get; private set; }

    public bool IsConnected => Connection is not null;

    partial void OnConnectionChanged(ActiveConnection? oldValue, ActiveConnection? newValue)
    {
        if (oldValue is not null)
            oldValue.SchemaChanged -= OnSchemaChanged;
        if (newValue is not null)
            newValue.SchemaChanged += OnSchemaChanged;
        _ = LoadTablesAsync();
    }

    private void OnSchemaChanged(object? sender, DatabaseObjectType? type) => _ = LoadTablesAsync();

    private void OnConnectionAdded(object? sender, ActiveConnection connection)
    {
        if (Connection is null && Target.Matches(connection))
            Connection = connection;
    }

    private void OnConnectionRemoved(object? sender, ActiveConnection connection)
    {
        if (Connection == connection)
            Connection = null;
    }

    // How the SQL is laid out (Preferences).
    [ObservableProperty]
    public partial KeywordCase KeywordCase { get; set; } = KeywordCase.Upper;

    partial void OnKeywordCaseChanged(KeywordCase value) => UpdateSql();

    // The SELECT the canvas and grid make; empty with no tables.
    [ObservableProperty]
    public partial string Sql { get; private set; } = string.Empty;

    public bool IsEmpty => Model.Tables.Count == 0;

    // Why the tables could not be read; null when they could.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial string? ErrorMessage { get; private set; }

    // The line under the canvas: not connected, a load error, or how to join.
    public string StatusText =>
        !IsConnected ? string.Format(CultureInfo.CurrentCulture, Strings.QueryBuilder_NotConnected, DatabaseName)
        : ErrorMessage ?? Strings.QueryBuilder_JoinHint;

    // Raised when what the session keeps changes: tables, positions, joins, grid rows.
    public event EventHandler? StateChanged;

    // Raised by Run and Open in SQL Editor.
    public event EventHandler<QuerySqlRequest>? SqlRequested;

    private void OnModelChanged(object? sender, EventArgs e)
    {
        UpdateSql();
        OnPropertyChanged(nameof(IsEmpty));
        RunCommand.NotifyCanExecuteChanged();
        OpenInSqlEditorCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateSql() => Sql = QuerySql.Build(Model, KeywordCase);

    // ---- The table list ----

    // The tables and views of the database matching Search, user ones first, then system ones.
    public ObservableCollection<QueryTableChoice> TableChoices { get; } = [];

    [ObservableProperty]
    public partial string Search { get; set; } = string.Empty;

    partial void OnSearchChanged(string value) => FilterChoices();

    private void FilterChoices()
    {
        TableChoices.Clear();
        foreach (var relation in (_outline?.Relations ?? []).OrderBy(r => r.IsSystem))
            if (Search.Length == 0 || relation.Name.Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase))
                TableChoices.Add(new QueryTableChoice(relation.Name, relation.IsView, relation.IsSystem));
    }

    // Reads the database's tables (from its schema cache) for the list and for adding tables.
    public async Task LoadTablesAsync()
    {
        var request = ++_loads;
        var connection = Connection;
        SchemaOutline? outline = null;
        string? error = null;
        if (connection is not null)
        {
            try
            {
                outline = await connection.Schema.GetAsync();
            }
            catch (Exception ex) when (ex is CoreException or ObjectDisposedException)
            {
                error = string.Format(CultureInfo.CurrentCulture, Strings.QueryBuilder_LoadFailed, ex.Message);
            }
        }
        if (request != _loads || _isDisposed)
            return;
        _outline = outline;
        ErrorMessage = error;
        FilterChoices();
    }

    // ---- Editing the query ----

    // Where a table added without a position goes: right of the rightmost card.
    private (double X, double Y) NextPosition() =>
        Model.Tables.Count == 0
            ? (QueryCanvas.Margin, QueryCanvas.Margin)
            : (Model.Tables.Max(t => t.X) + QueryCanvas.CardWidth + QueryCanvas.Gap, QueryCanvas.Margin);

    // Puts a table or view on the canvas, at (x, y) or next to the others, joined along its
    // foreign keys. Null when the database is not connected or has no such relation.
    public async Task<QueryTable?> AddTableAsync(string name, double? x = null, double? y = null)
    {
        if (_outline is null)
            await LoadTablesAsync();
        if (_outline?.Relations.FirstOrDefault(r => r.Name == name) is not { } relation)
            return null;
        var (nextX, nextY) = NextPosition();
        return Model.AddTable(relation, Math.Max(0, x ?? nextX), Math.Max(0, y ?? nextY), _outline.ForeignKeys);
    }

    [RelayCommand]
    private Task AddTable(QueryTableChoice? choice) => choice is null ? Task.CompletedTask : AddTableAsync(choice.Name);

    [RelayCommand]
    private void RemoveTable(QueryTable? table)
    {
        if (table is not null)
            Model.RemoveTable(table);
    }

    [RelayCommand]
    private void RemoveJoin(QueryJoin? join)
    {
        if (join is not null)
            Model.RemoveJoin(join);
    }

    [RelayCommand]
    private void InnerJoin(QueryJoin? join) => SetKind(join, QueryJoinKind.Inner);

    [RelayCommand]
    private void LeftJoin(QueryJoin? join) => SetKind(join, QueryJoinKind.Left);

    [RelayCommand]
    private void RightJoin(QueryJoin? join) => SetKind(join, QueryJoinKind.Right);

    [RelayCommand]
    private void FullJoin(QueryJoin? join) => SetKind(join, QueryJoinKind.Full);

    private void SetKind(QueryJoin? join, QueryJoinKind kind)
    {
        if (join is not null)
            Model.SetKind(join, kind);
    }

    private bool HasTables() => !IsEmpty;

    [RelayCommand(CanExecute = nameof(HasTables))]
    private void Clear() => Model.Clear();

    // ---- Handing the query on ----

    private bool CanRun() => IsConnected && !IsEmpty;

    // Opens the query in a new SQL tab and runs it there.
    [RelayCommand(CanExecute = nameof(CanRun))]
    private void Run() => SqlRequested?.Invoke(this, new QuerySqlRequest(Sql, Target, Run: true));

    [RelayCommand(CanExecute = nameof(HasTables))]
    private void OpenInSqlEditor() => SqlRequested?.Invoke(this, new QuerySqlRequest(Sql, Target, Run: false));

    // ---- Session ----

    public QueryBuilderState SaveState(bool isActive) => new()
    {
        Number = Number,
        Target = Target,
        Query = Model.ToState(),
        IsActive = isActive,
        IsPinned = IsPinned,
    };

    // The tab as it was saved, attached to its database if that is connected.
    public static QueryBuilderViewModel Restore(ConnectionManager connections, QueryBuilderState state) =>
        new(connections, state.Target, state.Number, QueryModel.FromState(state.Query ?? new QueryModelState())) { IsPinned = state.IsPinned };

    public void Dispose()
    {
        if (_isDisposed)
            return;
        _isDisposed = true;
        _connections.Added -= OnConnectionAdded;
        _connections.Removed -= OnConnectionRemoved;
        if (Connection is not null)
            Connection.SchemaChanged -= OnSchemaChanged;
        Model.Changed -= OnModelChanged;
    }
}
