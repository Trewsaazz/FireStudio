using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.TableData;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SqlEditor;

// A SQL editor tab on one database. Run (Ctrl+Enter) runs the selection, or the statement at the
// caret, each statement in its own transaction, committed when it succeeds; the result shows under
// the editor. Statements run on the database's editor connection (ActiveConnection.Editor), and
// Stop (Ctrl+Break) cancels the one running: those already finished stay committed. The tab keeps
// its text when its database disconnects, and can run again once that database is connected again
// (from the same saved connection, or the same server, file and user).
//
// A result with more than MaxRows rows keeps its query open (its cursor and a read-committed
// transaction on the editor connection) so Load more and Load all continue exactly where it
// stopped; the query closes when every row is read, on the next Run, or when the tab closes or the
// database disconnects. Sorting and filtering work on the rows loaded so far.
public sealed partial class SqlEditorViewModel : DocumentViewModel, IDisposable
{
    public const int MaxRows = 1000;

    // Load all reads this many rows at a time, so rows show as they come and Stop keeps them.
    public const int LoadAllBatch = 10_000;

    private readonly ConnectionManager _connections;
    private readonly IDialogService _dialogs;
    private readonly ConnectionSettings _target;
    private readonly Guid? _savedConnectionId;
    private string _savedText = string.Empty;
    private CancellationTokenSource? _stop;
    private bool _writeBom;
    private bool _isDisposed;

    // The open query behind the shown result while it has more rows; null otherwise.
    private IQueryCursor? _cursor;

    // Every row of the shown result loaded so far, in the order read, and each row's place in it
    // (the sort keeps that order for ties, and turning the sort off restores it).
    private readonly List<object?[]> _loaded = [];
    private readonly Dictionary<object?[], int> _loadOrder = new(ReferenceEqualityComparer.Instance);
    private ObservableCollection<object?[]> _visible = [];
    private ResultComparer? _sort;

    public SqlEditorViewModel(ConnectionManager connections, ActiveConnection connection, string databaseName, int number, IDialogService dialogs)
        : base(ContentIdFor(number), string.Empty)
    {
        _connections = connections;
        _dialogs = dialogs;
        _target = connection.Session.Settings;
        _savedConnectionId = connection.SavedConnectionId;
        Connection = connection;
        DatabaseName = databaseName;
        Number = number;
        connections.Added += OnConnectionAdded;
        connections.Removed += OnConnectionRemoved;
        UpdateTitle();
    }

    public static string ContentIdFor(int number) => $"sql:{number}";

    public int Number { get; }

    public string DatabaseName { get; }

    // The open session statements run on; null while its database is disconnected.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected), nameof(StatusText))]
    [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(LoadMoreCommand), nameof(LoadAllCommand))]
    public partial ActiveConnection? Connection { get; private set; }

    public bool IsConnected => Connection is not null;

    // The editor's text; the view keeps it in step both ways.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges))]
    public partial string Text { get; set; } = string.Empty;

    // The view's editor document (text and undo history), kept here so it outlives the view when
    // the docking manager builds the view again. Opaque to the view model.
    public object? EditorState { get; set; }

    // Where the caret and selection are, as the view reports them.
    public int CaretOffset { get; set; }

    public int SelectionStart { get; set; }

    public int SelectionLength { get; set; }

    // The file this tab was opened from or saved to; null for a new one.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name))]
    public partial string? FilePath { get; private set; }

    // "SQL 1", or the file's name.
    public string Name => FilePath is null
        ? string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_Name, Number)
        : Path.GetFileName(FilePath);

    // Whether the text differs from the file (or, for a new tab, is not empty).
    public bool HasChanges => Text != _savedText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(StopCommand), nameof(LoadMoreCommand), nameof(LoadAllCommand))]
    public partial bool IsRunning { get; private set; }

    // The columns and rows of the last statement that returned rows; empty for none.
    [ObservableProperty]
    public partial IReadOnlyList<ResultColumn> ResultColumns { get; private set; } = [];

    // The rows shown: those loaded so far that pass the filter, in the chosen order. Grows (as an
    // ObservableCollection) when more rows are loaded; replaced when the sort or filter changes.
    [ObservableProperty]
    public partial IReadOnlyList<object?[]> ResultRows { get; private set; } = [];

    // Whether the shown result has rows not loaded yet.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterStatus))]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreCommand), nameof(LoadAllCommand))]
    public partial bool HasMoreRows { get; private set; }

    // Shows only rows with a value containing this text (ignoring case); empty shows all.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterStatus))]
    public partial string FilterText { get; set; } = string.Empty;

    // "37 of 1,000 rows" while a filter is set ("loaded rows" while more remain); null otherwise.
    public string? FilterStatus => FilterText.Length == 0
        ? null
        : string.Format(CultureInfo.CurrentCulture, HasMoreRows ? Strings.SqlEditor_FilterCountLoaded : Strings.SqlEditor_FilterCount,
            ResultRows.Count, _loaded.Count);

    // The column the rows are sorted by and how; null when they are in the order read.
    public int? SortColumn => _sort?.Column;

    public ListSortDirection? SortDirection => _sort?.Direction;

    // What the last run did ("12 rows · 8 ms", "3 rows affected · 2 ms").
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial string? Summary { get; private set; }

    // Firebird's message when the last run failed, or why a file could not be saved.
    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    // The line under the results: running, not connected, the summary or a hint.
    public string StatusText =>
        IsRunning ? Strings.SqlEditor_Running
        : !IsConnected ? string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_NotConnected, DatabaseName)
        : Summary ?? Strings.SqlEditor_Hint;

    // Asks the view to put the caret at this offset (where Firebird says a statement went wrong).
    public event EventHandler<int>? ErrorPositionFound;

    partial void OnTextChanged(string value) => UpdateTitle();

    partial void OnFilePathChanged(string? value) => UpdateTitle();

    private void UpdateTitle() =>
        Title = string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_Title, Name + (HasChanges ? "*" : string.Empty), DatabaseName);

    // ---- Running ----

    private bool CanRun() => IsConnected && !IsRunning;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunAsync()
    {
        if (Connection is not { } connection)
            return;

        var text = Text;
        IReadOnlyList<SqlStatement> statements;
        if (SelectionLength > 0 && SelectionStart + SelectionLength <= text.Length)
        {
            statements = SqlScript.Split(text.Substring(SelectionStart, SelectionLength), SelectionStart);
        }
        else
        {
            var all = SqlScript.Split(text);
            statements = SqlScript.StatementAt(all, Math.Clamp(CaretOffset, 0, text.Length)) is { } statement ? [statement] : [];
        }

        ErrorMessage = null;
        if (statements.Count == 0)
        {
            Summary = Strings.SqlEditor_NothingToRun;
            return;
        }

        CloseQuery();
        _stop = new CancellationTokenSource();
        IsRunning = true;
        var clock = Stopwatch.StartNew();
        QueryResultData? last = null;
        QueryResultData? shown = null; // The last result with rows.
        IQueryCursor? open = null;     // Its query, while it can still be read further.
        var openKeepsLocks = false;
        var done = 0;
        var cancelled = false;
        try
        {
            foreach (var statement in statements)
            {
                // An open query keeps the tables it reads in use, so a later DROP or ALTER in the
                // script would fail: only the last statement's result can stay open.
                open?.Dispose();
                open = null;

                IQueryCursor cursor;
                try
                {
                    cursor = await connection.Editor.OpenQueryAsync(statement.Text, MaxRows, _stop.Token);
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    break;
                }
                catch (CoreException ex)
                {
                    ErrorMessage = statements.Count == 1
                        ? ex.Message
                        : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_StatementFailed, done + 1, statements.Count, ex.Message);
                    if (SqlScript.ErrorPosition(ex.Message) is var (line, column))
                        ErrorPositionFound?.Invoke(this, statement.Start + SqlScript.OffsetOf(statement.Text, line, column));
                    break;
                }

                done++;
                last = cursor.First;
                if (last.Columns.Count > 0)
                {
                    shown = last;
                    open = cursor;
                    openKeepsLocks = TakesRowLocks(statement.Text);
                }
                else
                {
                    cursor.Dispose();
                }
            }
        }
        finally
        {
            IsRunning = false;
            _stop.Dispose();
            _stop = null;
        }

        clock.Stop();
        if (shown is not null)
        {
            ShowResult(shown);
            // A SELECT ... WITH LOCK would keep its row locks for as long as the result is open.
            if (open is null || open.IsFinished || openKeepsLocks || _isDisposed || Connection is null)
                open?.Dispose();
            else
                _cursor = open;
            HasMoreRows = _cursor is not null;
        }
        else if (done > 0)
        {
            ShowResult(null);
        }

        var what = cancelled
            ? statements.Count == 1
                ? Strings.SqlEditor_Cancelled
                : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_CancelledAfter, done, statements.Count)
            : done == 0 ? Strings.SqlEditor_Failed : Describe(done, statements.Count == 1 ? last! : null);
        Summary = string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_SummaryWithTime, what, FormatElapsed(clock.Elapsed));
    }

    // Whether a statement has WITH LOCK (outside comments and strings).
    private static bool TakesRowLocks(string sql)
    {
        var words = SqlLexer.Tokenize(sql)
            .Where(token => token.Kind is SqlTokenKind.Keyword or SqlTokenKind.Identifier)
            .Select(token => SqlLexer.Word(sql, token))
            .ToList();
        for (var i = 1; i < words.Count; i++)
        {
            if (words[i] == "LOCK" && words[i - 1] == "WITH")
                return true;
        }
        return false;
    }

    // Cancels the running statement, or the loading of more rows; a run ends there, and later
    // statements do not run.
    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Stop() => _stop?.Cancel();

    // ---- Loading more rows ----

    private bool CanLoadMore() => HasMoreRows && IsConnected && !IsRunning;

    // Loads the next MaxRows rows of the shown result.
    [RelayCommand(CanExecute = nameof(CanLoadMore))]
    private Task LoadMoreAsync() => FetchAsync(all: false);

    // Loads every remaining row of the shown result, LoadAllBatch at a time, until Stop.
    [RelayCommand(CanExecute = nameof(CanLoadMore))]
    private Task LoadAllAsync() => FetchAsync(all: true);

    private async Task FetchAsync(bool all)
    {
        if (_cursor is not { } cursor)
            return;

        ErrorMessage = null;
        _stop = new CancellationTokenSource();
        IsRunning = true;
        var clock = Stopwatch.StartNew();
        var stopped = false;
        try
        {
            // Stop ends a read early with the rows read so far, and the query stays open.
            do
            {
                Append(await cursor.FetchAsync(all ? LoadAllBatch : MaxRows, _stop.Token));
                stopped = _stop.IsCancellationRequested;
            }
            while (all && !stopped && !cursor.IsFinished);
        }
        catch (OperationCanceledException)
        {
            stopped = true;
        }
        catch (CoreException ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsRunning = false;
            _stop.Dispose();
            _stop = null;
        }

        clock.Stop();
        if (cursor.IsFinished && _cursor == cursor)
            CloseQuery();

        var what = stopped ? string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_LoadStopped, _loaded.Count)
            : HasMoreRows ? string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_RowsLoadedMore, _loaded.Count)
            : _loaded.Count == 1 ? Strings.SqlEditor_OneRow
            : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_Rows, _loaded.Count);
        Summary = string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_SummaryWithTime, what, FormatElapsed(clock.Elapsed));
    }

    // Closes the shown result's open query, if it has one; its loaded rows stay.
    private void CloseQuery()
    {
        _cursor?.Dispose();
        _cursor = null;
        HasMoreRows = false;
    }

    // ---- The rows shown ----

    // Shows a new result (null for none): its first rows, filtered by the current filter, unsorted.
    private void ShowResult(QueryResultData? result)
    {
        _loaded.Clear();
        _loadOrder.Clear();
        _sort = null;
        ResultColumns = result?.Columns ?? [];
        foreach (var row in result?.Rows ?? [])
            AddLoaded(row);
        Rebuild();
    }

    private void AddLoaded(object?[] row)
    {
        _loadOrder[row] = _loaded.Count;
        _loaded.Add(row);
    }

    // Adds rows read after the first ones, keeping the sort and filter, without rebuilding the view
    // (so the grid keeps its scroll position).
    private void Append(IReadOnlyList<object?[]> rows)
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

    // Where a row goes in the sorted view: after every row that sorts before or with it.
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

    // Sorts by a column: ascending, then descending, then back to the order read.
    public void SortBy(int column)
    {
        if (column < 0 || column >= ResultColumns.Count)
            return;

        _sort = _sort?.Column != column ? new ResultComparer(column, ResultColumns[column].Kind, ListSortDirection.Ascending, Order)
            : _sort.Direction == ListSortDirection.Ascending ? new ResultComparer(column, ResultColumns[column].Kind, ListSortDirection.Descending, Order)
            : null;
        Rebuild();
    }

    private int Order(object?[] row) => _loadOrder[row];

    partial void OnFilterTextChanged(string value) => Rebuild();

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
        ResultRows = _visible;
        OnPropertyChanged(nameof(SortColumn));
        OnPropertyChanged(nameof(SortDirection));
        OnPropertyChanged(nameof(FilterStatus));
    }

    // ---- Copying ----

    // The given rows (in that order) as text, with only the given columns (by index, in that order).
    public string CopyText(ResultCopyFormat format, IEnumerable<object?[]> rows, IReadOnlyList<int> columns)
    {
        var picked = columns.Select(i => ResultColumns[i]).ToList();
        var values = rows.Select(row => columns.Select(i => row[i]).ToArray());
        return format switch
        {
            ResultCopyFormat.Csv => ResultExport.ToCsv(picked, values),
            ResultCopyFormat.Inserts => ResultExport.ToInserts(picked, values),
            _ => ResultExport.ToTsv(picked, values),
        };
    }

    // What a run did: for one statement its rows or rows affected, for several how many ran.
    private static string Describe(int done, QueryResultData? single)
    {
        if (single is null)
            return string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_StatementsExecuted, done);
        if (single.Columns.Count > 0 && single.Truncated)
            return string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_RowsTruncated, single.Rows.Count);
        if (single.Columns.Count > 0)
            return single.Rows.Count == 1 ? Strings.SqlEditor_OneRow : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_Rows, single.Rows.Count);
        if (single.RowsAffected is { } affected)
            return affected == 1 ? Strings.SqlEditor_OneRowAffected : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_RowsAffected, affected);
        return Strings.SqlEditor_Executed;
    }

    public static string FormatElapsed(TimeSpan elapsed) =>
        elapsed.TotalSeconds < 1
            ? string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_Milliseconds, Math.Max(0, (int)Math.Round(elapsed.TotalMilliseconds)))
            : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_Seconds, elapsed.TotalSeconds);

    // Shows a message in the error line (e.g. a file that could not be opened).
    public void ShowError(string message) => ErrorMessage = message;

    // ---- Files ----

    // Reads a .sql file into this tab (UTF-8 unless it has another byte order mark). Throws
    // IOException or UnauthorizedAccessException when it cannot be read.
    public void Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        _writeBom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        _savedText = reader.ReadToEnd();
        Text = _savedText;
        FilePath = path;
        UpdateTitle();
    }

    // Saves to the file it came from, or asks where. False when cancelled or it failed (the
    // reason shows in the error line).
    public bool Save() => FilePath is null ? SaveAs() : WriteTo(FilePath);

    public bool SaveAs()
    {
        var path = _dialogs.PickFileToSave(Strings.SqlEditor_SaveTitle, FilePath is null ? $"{Name}.sql" : Path.GetFileName(FilePath), Strings.SqlEditor_FileFilter);
        return path is not null && WriteTo(path);
    }

    private bool WriteTo(string path)
    {
        try
        {
            File.WriteAllText(path, Text, new UTF8Encoding(_writeBom));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_SaveFailed, Path.GetFileName(path), ex.Message);
            return false;
        }

        _savedText = Text;
        FilePath = path;
        OnPropertyChanged(nameof(HasChanges));
        UpdateTitle();
        return true;
    }

    // ---- Following the database ----

    private void OnConnectionAdded(object? sender, ActiveConnection connection)
    {
        if (Connection is null && IsTarget(connection))
            Connection = connection;
    }

    private void OnConnectionRemoved(object? sender, ActiveConnection connection)
    {
        if (Connection == connection)
        {
            CloseQuery();
            Connection = null;
        }
    }

    private bool IsTarget(ActiveConnection connection)
    {
        if (_savedConnectionId is { } id && connection.SavedConnectionId == id)
            return true;
        var settings = connection.Session.Settings;
        return string.Equals(settings.Host ?? string.Empty, _target.Host ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            && settings.Port == _target.Port
            && string.Equals(settings.Database, _target.Database, StringComparison.OrdinalIgnoreCase)
            && string.Equals(settings.User, _target.User, StringComparison.OrdinalIgnoreCase);
    }

    // Closing the tab stops its running statement, which would otherwise hold the editor connection
    // that every tab on the database shares.
    public void Dispose()
    {
        _isDisposed = true;
        _stop?.Cancel();
        CloseQuery();
        _connections.Added -= OnConnectionAdded;
        _connections.Removed -= OnConnectionRemoved;
    }
}

// What CopyText writes.
public enum ResultCopyFormat
{
    Tsv,
    Csv,
    Inserts,
}
