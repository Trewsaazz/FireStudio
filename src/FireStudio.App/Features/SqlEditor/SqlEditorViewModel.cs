using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.History;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.TableData;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SqlEditor;

// A SQL editor tab on one database. Run (Ctrl+Enter) runs the selection, or the statement at the
// caret; the result shows under the editor. With auto-commit on (the default) each statement runs in
// its own transaction, committed when it succeeds. With it off, the first Run starts the tab's own
// transaction (with the chosen isolation) and every Run after it works inside it until Commit or
// Roll Back; typed COMMIT, ROLLBACK and SET TRANSACTION do the same. Statements run on the
// database's editor connection (ActiveConnection.Editor), and Stop (Ctrl+Break) cancels the one
// running: what already ran stays. On a production database committing asks first. The tab keeps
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

    // The tab's open transaction while auto-commit is off, and how many statements ran in it.
    private EditorTransaction? _transaction;
    private int _transactionStatements;
    private bool _autoCommit = true;

    public SqlEditorViewModel(ConnectionManager connections, ActiveConnection connection, string databaseName, int number, IDialogService dialogs)
        : this(connections, SqlEditorTarget.Of(connection, databaseName), number, dialogs)
    {
        Connection = connection;
    }

    // A tab for a database that may not be connected: it attaches when it is.
    public SqlEditorViewModel(ConnectionManager connections, SqlEditorTarget target, int number, IDialogService dialogs)
        : base(ContentIdFor(number), string.Empty)
    {
        _connections = connections;
        _dialogs = dialogs;
        Target = target;
        Number = number;
        Connection = connections.Connections.FirstOrDefault(target.Matches);
        connections.Added += OnConnectionAdded;
        connections.Removed += OnConnectionRemoved;
        UpdateTitle();
    }

    public static string ContentIdFor(int number) => $"sql:{number}";

    public int Number { get; }

    // The database the tab runs on (or will, once it is connected).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DatabaseName))]
    public partial SqlEditorTarget Target { get; private set; }

    public string DatabaseName => Target.DatabaseName;

    // The open session statements run on; null while its database is disconnected.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected), nameof(StatusText), nameof(IsProduction))]
    [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(LoadMoreCommand), nameof(LoadAllCommand))]
    public partial ActiveConnection? Connection { get; private set; }

    public bool IsConnected => Connection is not null;

    // The database is marked as production: committing asks first.
    public bool IsProduction => Connection?.IsProduction == true;

    partial void OnConnectionChanged(ActiveConnection? oldValue, ActiveConnection? newValue)
    {
        if (oldValue is not null)
            oldValue.PropertyChanged -= OnConnectionPropertyChanged;
        if (newValue is not null)
            newValue.PropertyChanged += OnConnectionPropertyChanged;
        // Another database: what was found on the last one does not hold.
        _checker.Forget();
        ScheduleCheck();
    }

    private void OnConnectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ActiveConnection.IsProduction))
            OnPropertyChanged(nameof(IsProduction));
    }

    // ---- Transactions ----

    // Whether each statement commits as it runs. Turning it on while a transaction is open asks
    // whether to commit or roll that back first (and stays off if cancelled; see WhenIdle).
    public bool AutoCommit
    {
        get => _autoCommit;
        set
        {
            if (value == _autoCommit)
                return;
            if (value && IsInTransaction)
            {
                WhenIdle = TurnOnAutoCommitAsync();
                OnPropertyChanged(); // A two-way binding reads it back: still off until answered.
                return;
            }
            SetAutoCommit(value);
        }
    }

    private void SetAutoCommit(bool value)
    {
        _autoCommit = value;
        OnPropertyChanged(nameof(AutoCommit));
    }

    // Completes when the work AutoCommit's setter started has finished.
    public Task WhenIdle { get; private set; } = Task.CompletedTask;

    // The isolation of the next transaction the tab starts.
    [ObservableProperty]
    public partial TransactionIsolation Isolation { get; set; } = TransactionIsolation.ReadCommitted;

    public static IReadOnlyList<IsolationChoice> IsolationChoices { get; } =
    [
        new(TransactionIsolation.ReadCommitted, Strings.SqlEditor_IsolationReadCommitted),
        new(TransactionIsolation.Snapshot, Strings.SqlEditor_IsolationSnapshot),
        new(TransactionIsolation.SnapshotTableStability, Strings.SqlEditor_IsolationStable),
    ];

    // The tab's transaction is open: its work is not committed yet.
    public bool IsInTransaction => _transaction is { IsOpen: true };

    public bool CanChangeIsolation => !IsInTransaction;

    // "Transaction open · 3 statements" while one is open; null otherwise.
    public string? TransactionStatus => !IsInTransaction ? null
        : _transactionStatements == 0 ? Strings.SqlEditor_TransactionOpen
        : _transactionStatements == 1 ? Strings.SqlEditor_TransactionOpenOne
        : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_TransactionOpenMany, _transactionStatements);

    private void TransactionChanged()
    {
        OnPropertyChanged(nameof(IsInTransaction));
        OnPropertyChanged(nameof(CanChangeIsolation));
        OnPropertyChanged(nameof(TransactionStatus));
        CommitCommand.NotifyCanExecuteChanged();
        RollbackCommand.NotifyCanExecuteChanged();
        MoveChanged();
        if (!IsInTransaction && _transactionHadDdl)
        {
            _transactionHadDdl = false;
            _checker.Forget();
            ScheduleCheck();
            Connection?.NotifySchemaChanged();
        }
    }

    private bool CanEndTransaction() => IsInTransaction && !IsRunning;

    [RelayCommand(CanExecute = nameof(CanEndTransaction))]
    private Task Commit() => CommitAsync();

    [RelayCommand(CanExecute = nameof(CanEndTransaction))]
    private Task Rollback() => RollbackAsync();

    // Commits the open transaction (asking first on a production database). False if declined or
    // it failed (the transaction then stays open and the reason shows in the error line). True when
    // no transaction is open.
    public Task<bool> CommitAsync() => EndOnRequestAsync(commit: true);

    // Rolls the open transaction back. True when no transaction is open.
    public Task<bool> RollbackAsync() => EndOnRequestAsync(commit: false);

    private async Task<bool> EndOnRequestAsync(bool commit)
    {
        if (!IsInTransaction || IsRunning)
            return !IsInTransaction;

        ErrorMessage = null;
        IsRunning = true;
        var clock = Stopwatch.StartNew();
        bool ended;
        try
        {
            ended = await EndTransactionAsync(commit, retain: false) == true;
        }
        finally
        {
            IsRunning = false;
        }

        if (ended)
            Summary = string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_SummaryWithTime,
                commit ? Strings.SqlEditor_Committed : Strings.SqlEditor_RolledBack, FormatElapsed(clock.Elapsed));
        return ended;
    }

    // Ends the open transaction (nothing to do when none is): true when ended, null when the user
    // declined to commit on a production database, false when it failed (the reason shows in the
    // error line). Closes the shown result's query first: it runs in the transaction. A failed commit
    // keeps the transaction; a failed rollback drops it all the same (Firebird rolls back a
    // transaction whose connection has failed).
    private async Task<bool?> EndTransactionAsync(bool commit, bool retain)
    {
        if (_transaction is not { IsOpen: true } transaction)
            return true;
        if (commit && IsProduction && !ConfirmProduction(Strings.SqlEditor_ProductionCommitPrompt, Strings.SqlEditor_CommitChoice))
            return null;

        CloseQuery();
        try
        {
            if (commit)
                await transaction.CommitAsync(CancellationToken.None);
            else
                await transaction.RollbackAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is CoreException or OperationCanceledException)
        {
            ErrorMessage = ex is CoreException ? ex.Message : Strings.SqlEditor_TransactionLost;
            if (commit && transaction.IsOpen)
            {
                TransactionChanged();
                return false;
            }
            transaction.Dispose();
        }

        _transaction = null;
        _transactionStatements = 0;
        TransactionChanged();
        if (retain && IsConnected)
            await BeginTransactionAsync(transaction.Isolation, CancellationToken.None);
        return true;
    }

    // Starts the tab's transaction. Throws as EditorConnection.BeginTransactionAsync does.
    private async Task BeginTransactionAsync(TransactionIsolation isolation, CancellationToken cancellationToken)
    {
        _transaction = await Connection!.Editor.BeginTransactionAsync(isolation, cancellationToken);
        _transactionStatements = 0;
        TransactionChanged();
    }

    private async Task TurnOnAutoCommitAsync()
    {
        var choice = _dialogs.Choose(Strings.SqlEditor_OpenTransactionTitle,
            string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_AutoCommitPrompt, Name),
            new DialogChoice(Strings.SqlEditor_CommitChoice, DialogChoiceKind.Primary),
            new DialogChoice(Strings.SqlEditor_RollbackChoice));
        if (choice is { } chosen && await EndOnRequestAsync(commit: chosen == 0))
            SetAutoCommit(true);
        else
            OnPropertyChanged(nameof(AutoCommit));
    }

    // Asks before committing on a production database; true to go ahead.
    private bool ConfirmProduction(string prompt, string choice) =>
        _dialogs.Choose(Strings.SqlEditor_ProductionTitle, string.Format(CultureInfo.CurrentCulture, prompt, DatabaseName),
            new DialogChoice(choice, DialogChoiceKind.Danger)) == 0;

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
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(ShowsResultsPlaceholder))]
    [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(StopCommand), nameof(LoadMoreCommand), nameof(LoadAllCommand),
        nameof(CommitCommand), nameof(RollbackCommand))]
    public partial bool IsRunning { get; private set; }

    partial void OnIsRunningChanged(bool value) => MoveChanged();

    // The columns and rows of the last statement that returned rows; empty for none.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsResultsPlaceholder))]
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
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(ShowsResultsPlaceholder))]
    public partial string? Summary { get; private set; }

    // Firebird's message when the last run failed, or why a file could not be saved.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsResultsPlaceholder))]
    public partial string? ErrorMessage { get; private set; }

    // True while nothing has run in this tab (or the last result was cleared): the results card then
    // shows its empty state instead of an empty grid.
    public bool ShowsResultsPlaceholder => !IsRunning && ResultColumns.Count == 0 && Summary is null && ErrorMessage is null;

    // The line under the results: running, not connected, the summary or a hint.
    public string StatusText =>
        IsRunning ? Strings.SqlEditor_Running
        : !IsConnected ? string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_NotConnected, DatabaseName)
        : Summary ?? Strings.SqlEditor_Hint;

    // Asks the view to put the caret at this offset (where Firebird says a statement went wrong).
    public event EventHandler<int>? ErrorPositionFound;

    partial void OnTextChanged(string value)
    {
        UpdateTitle();
        ScheduleCheck();
    }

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

        var kinds = statements.Select(statement => TransactionStatement.Classify(statement.Text)).ToList();
        if (AutoCommit && IsProduction && kinds.Any(kind => kind is TransactionStatement.Other { ChangesData: true })
            && !ConfirmProduction(Strings.SqlEditor_ProductionRunPrompt, Strings.SqlEditor_RunAndCommitChoice))
        {
            Summary = Strings.SqlEditor_NotRun;
            return;
        }

        CloseQuery();
        _stop = new CancellationTokenSource();
        IsRunning = true;
        var clock = Stopwatch.StartNew();
        QueryResultData? last = null;
        QueryResultData? shown = null; // The last result with rows.
        IQueryCursor? open = null;     // Its query, while it can still be read further.
        var openCanStay = false;       // Whether that query may stay open after the run.
        string? note = null;           // What a lone COMMIT, ROLLBACK or SET TRANSACTION did.
        var noteHasTime = true;
        var done = 0;
        var cancelled = false;
        var committedDdl = false;      // Whether DDL ran and was committed, so the schema changed.
        try
        {
            for (var index = 0; index < statements.Count; index++)
            {
                var statement = statements[index];
                var statementClock = Stopwatch.StartNew();

                // An open query keeps the tables it reads in use, so a later DROP or ALTER in the
                // script would fail: only the last statement's result can stay open.
                open?.Dispose();
                open = null;

                switch (kinds[index])
                {
                    case TransactionStatement.Commit or TransactionStatement.Rollback when AutoCommit:
                        done++;
                        note = Strings.SqlEditor_AutoCommitNothingToEnd;
                        noteHasTime = false;
                        continue;

                    case TransactionStatement.Commit { Retain: var retain }:
                        if (await EndTransactionAsync(commit: true, retain) is not true and var ended)
                        {
                            cancelled = ended is null;
                            if (ended is false)
                                Record(statement.Text, statementClock, QueryOutcome.Failed, error: ErrorMessage);
                            goto Stopped;
                        }
                        Record(statement.Text, statementClock, QueryOutcome.Executed);
                        done++;
                        note = Strings.SqlEditor_Committed;
                        continue;

                    case TransactionStatement.Rollback { Retain: var retain }:
                        if (await EndTransactionAsync(commit: false, retain) is not true)
                        {
                            Record(statement.Text, statementClock, QueryOutcome.Failed, error: ErrorMessage);
                            goto Stopped;
                        }
                        Record(statement.Text, statementClock, QueryOutcome.Executed);
                        done++;
                        note = Strings.SqlEditor_RolledBack;
                        continue;

                    case TransactionStatement.SetTransaction setTransaction:
                        if (setTransaction.Unsupported.Count > 0)
                        {
                            ErrorMessage = string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_SetTransactionUnsupported,
                                string.Join(", ", setTransaction.Unsupported));
                            goto Stopped;
                        }
                        if (IsInTransaction)
                        {
                            ErrorMessage = Strings.SqlEditor_TransactionAlreadyOpen;
                            goto Stopped;
                        }
                        SetAutoCommit(false);
                        Isolation = setTransaction.Isolation;
                        break;
                }

                IQueryCursor cursor;
                try
                {
                    if (AutoCommit)
                    {
                        cursor = await connection.Editor.OpenQueryAsync(statement.Text, MaxRows, _stop.Token);
                        committedDdl |= SqlChecker.IsDdl(statement.Text);
                    }
                    else
                    {
                        if (!IsInTransaction)
                            await BeginTransactionAsync(Isolation, _stop.Token);
                        if (kinds[index] is TransactionStatement.SetTransaction)
                        {
                            Record(statement.Text, statementClock, QueryOutcome.Executed);
                            done++;
                            note = Strings.SqlEditor_TransactionStarted;
                            continue;
                        }
                        cursor = await _transaction!.OpenQueryAsync(statement.Text, MaxRows, _stop.Token);
                        _transactionStatements++;
                        // The checker connection cannot see objects this transaction made or changed.
                        _transactionHadDdl |= SqlChecker.IsDdl(statement.Text);
                        TransactionChanged();
                    }
                }
                catch (OperationCanceledException)
                {
                    Record(statement.Text, statementClock, QueryOutcome.Cancelled);
                    cancelled = true;
                    break;
                }
                catch (CoreException ex)
                {
                    Record(statement.Text, statementClock, QueryOutcome.Failed, error: ex.Message);
                    ErrorMessage = statements.Count == 1
                        ? ex.Message
                        : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_StatementFailed, done + 1, statements.Count, ex.Message);
                    if (SqlScript.ErrorPosition(ex.Message) is var (line, column))
                        ErrorPositionFound?.Invoke(this, statement.Start + SqlScript.OffsetOf(statement.Text, line, column));
                    break;
                }

                done++;
                note = null;
                last = cursor.First;
                if (last.Columns.Count > 0)
                    Record(statement.Text, statementClock, QueryOutcome.Rows, last.Rows.Count);
                else if (last.RowsAffected is { } affected)
                    Record(statement.Text, statementClock, QueryOutcome.Affected, affected);
                else
                    Record(statement.Text, statementClock, QueryOutcome.Executed);
                if (last.Columns.Count > 0)
                {
                    shown = last;
                    open = cursor;
                    // A SELECT ... WITH LOCK in its own transaction would keep its row locks for as
                    // long as the result is open; in the tab's transaction they last until it ends anyway.
                    openCanStay = !AutoCommit || !TakesRowLocks(statement.Text);
                }
                else
                {
                    cursor.Dispose();
                }
            }

        Stopped:;
        }
        finally
        {
            IsRunning = false;
            _stop.Dispose();
            _stop = null;
            // What ran may have created, changed or dropped objects the text uses.
            _checker.Forget();
            ScheduleCheck();
            if (committedDdl)
                connection.NotifySchemaChanged();
        }

        clock.Stop();
        if (shown is not null)
        {
            ShowResult(shown);
            if (open is null || open.IsFinished || !openCanStay || _isDisposed || Connection is null)
                open?.Dispose();
            else
                _cursor = open;
            HasMoreRows = _cursor is not null;
        }
        else if (done > 0 && note is null)
        {
            ShowResult(null);
        }

        if (statements.Count == 1 && note is not null && !cancelled && ErrorMessage is null)
        {
            Summary = noteHasTime
                ? string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_SummaryWithTime, note, FormatElapsed(clock.Elapsed))
                : note;
            return;
        }

        var what = cancelled
            ? statements.Count == 1
                ? Strings.SqlEditor_Cancelled
                : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_CancelledAfter, done, statements.Count)
            : done == 0 ? Strings.SqlEditor_Failed : Describe(done, statements.Count == 1 ? last : null);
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

    // Inserts text at the caret (e.g. from the query history) and puts the caret after it.
    public void InsertAtCaret(string text)
    {
        var caret = Math.Clamp(CaretOffset, 0, Text.Length);
        Text = Text.Insert(caret, text);
        CaretOffset = caret + text.Length;
        CaretMoveRequested?.Invoke(this, CaretOffset);
    }

    // Raised when the view should move its caret here (and give the editor focus).
    public event EventHandler<int>? CaretMoveRequested;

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

    // Set by the shell: the databases the tab's picker offers (the explorer's).
    public Func<IReadOnlyList<SqlDatabaseChoice>>? DatabaseChoices { get; set; }

    // The picker's list, read again each time it opens (RefreshDatabaseChoices).
    public IReadOnlyList<SqlDatabaseChoice> DatabaseChoiceList => DatabaseChoices?.Invoke() ?? [];

    public void RefreshDatabaseChoices() => OnPropertyChanged(nameof(DatabaseChoiceList));

    // Moving would lose nothing: no statement is running and no transaction is open.
    public bool CanMove => !IsRunning && !IsInTransaction;

    public string MoveTip =>
        IsInTransaction ? Strings.SqlEditor_MoveBlockedByTransaction
        : IsRunning ? Strings.SqlEditor_MoveBlockedByRun
        : Strings.SqlEditor_MoveTip;

    private void MoveChanged()
    {
        OnPropertyChanged(nameof(CanMove));
        OnPropertyChanged(nameof(MoveTip));
        MoveToCommand.NotifyCanExecuteChanged();
    }

    private bool CanMoveTo(SqlDatabaseChoice? choice) => CanMove;

    // Runs the tab on another database, connecting it first if needed.
    [RelayCommand(CanExecute = nameof(CanMoveTo))]
    private async Task MoveToAsync(SqlDatabaseChoice? choice)
    {
        if (choice is null || choice.IsCurrent || !CanMove)
            return;
        if (await choice.ConnectAsync() is not { } connection || !CanMove || _isDisposed)
            return;
        MoveTo(connection, choice.Name);
    }

    private void MoveTo(ActiveConnection connection, string databaseName)
    {
        // The shown result's query belongs to the old database's connection.
        CloseQuery();
        Target = SqlEditorTarget.Of(connection, databaseName);
        Connection = connection;
        UpdateTitle();
    }

    private void OnConnectionAdded(object? sender, ActiveConnection connection)
    {
        if (Connection is null && Target.Matches(connection))
            Connection = connection;
    }

    private void OnConnectionRemoved(object? sender, ActiveConnection connection)
    {
        if (Connection != connection)
            return;

        CloseQuery();
        // Closing the connection rolls back the tab's transaction: say so, as its work is gone.
        if (_transaction is { } transaction)
        {
            var wasOpen = transaction.IsOpen || transaction.IsLost;
            transaction.Dispose();
            _transaction = null;
            _transactionStatements = 0;
            TransactionChanged();
            if (wasOpen)
                Summary = Strings.SqlEditor_TransactionRolledBackOnDisconnect;
        }
        Connection = null;
    }

    // ---- Checking as you type ----

    private readonly SqlChecker _checker = new();
    private CancellationTokenSource? _checkCancel;
    private bool _transactionHadDdl;

    // How long after the last change a check starts (tests set zero).
    public TimeSpan CheckDelay { get; set; } = TimeSpan.FromMilliseconds(600);

    // Completes when the check scheduled last has finished (or was dropped).
    public Task WhenChecked { get; private set; } = Task.CompletedTask;

    // How Format writes keywords (Preferences).
    public KeywordCase KeywordCase { get; set; } = KeywordCase.Upper;

    // ---- Format ----

    // Lays out the selection, or the whole text without one (Ctrl+Shift+F), as one undo step; the
    // caret stays by the same code. Text the formatter cannot lay out safely is left as it is.
    [RelayCommand]
    private void Format()
    {
        var start = SelectionLength > 0 ? Math.Clamp(SelectionStart, 0, Text.Length) : 0;
        var length = SelectionLength > 0 ? Math.Clamp(SelectionLength, 0, Text.Length - start) : Text.Length;
        var part = Text.Substring(start, length);
        if (!SqlFormatter.TryFormat(part, KeywordCase, out var formatted))
        {
            ErrorMessage = Strings.SqlEditor_FormatFailed;
            return;
        }
        if (formatted == part)
            return;

        var caret = Math.Clamp(CaretOffset, start, start + length);
        var newCaret = start + MapOffset(part, caret - start, formatted);
        Text = string.Concat(Text.AsSpan(0, start), formatted, Text.AsSpan(start + length));
        CaretOffset = newCaret;
        CaretMoveRequested?.Invoke(this, CaretOffset);
    }

    // The offset in `after` with as many non-space characters before it as `before` has before `offset`.
    private static int MapOffset(string before, int offset, string after)
    {
        var count = 0;
        for (var k = 0; k < offset; k++)
        {
            if (!char.IsWhiteSpace(before[k]))
                count++;
        }
        var position = 0;
        while (position < after.Length && count > 0)
        {
            if (!char.IsWhiteSpace(after[position]))
                count--;
            position++;
        }
        return position;
    }

    // ---- Font size and zoom ----

    public const double MinZoom = 0.5;
    public const double MaxZoom = 3.0;
    private const double ZoomStep = 0.1;

    // The editor font size from Preferences; each tab zooms from it.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditorFontSize))]
    public partial int BaseFontSize { get; set; } = AppSettings.DefaultFontSize;

    // This tab's zoom (1 = the Preferences size): Ctrl+wheel, Ctrl+Plus / Ctrl+Minus, Ctrl+0 resets.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditorFontSize), nameof(ZoomText))]
    public partial double Zoom { get; set; } = 1.0;

    partial void OnZoomChanged(double value)
    {
        var clamped = double.IsFinite(value) ? Math.Round(Math.Clamp(value, MinZoom, MaxZoom), 2) : 1.0;
        if (clamped != value)
            Zoom = clamped;
    }

    public double EditorFontSize => Math.Round(BaseFontSize * Zoom, 1);

    // "120 %" while zoomed; null at 100 %.
    public string? ZoomText => Zoom == 1.0 ? null : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_Zoom, Math.Round(Zoom * 100));

    [RelayCommand]
    private void ZoomIn() => Zoom = Math.Round(Zoom + ZoomStep, 2);

    [RelayCommand]
    private void ZoomOut() => Zoom = Math.Round(Zoom - ZoomStep, 2);

    [RelayCommand]
    private void ResetZoom() => Zoom = 1.0;

    // Whether the text is checked as it is typed (Preferences).
    [ObservableProperty]
    public partial bool CheckAsYouType { get; set; } = true;

    partial void OnCheckAsYouTypeChanged(bool value) => ScheduleCheck();

    // Whether completion opens by itself while typing (Preferences); Ctrl+Space always opens it.
    [ObservableProperty]
    public partial bool SuggestCompletions { get; set; } = true;

    // The schema outline completion offers names from: the tab's database's, read once and kept
    // until the schema changes (ActiveConnection.Schema). Null while the tab is disconnected or
    // when the outline cannot be read; completion then offers keywords only.
    public async Task<SchemaOutline?> GetOutlineAsync()
    {
        if (Connection is not { } connection)
            return null;
        try
        {
            return await connection.Schema.GetAsync();
        }
        catch (Exception ex) when (ex is CoreException or ObjectDisposedException)
        {
            return null;
        }
    }

    // What the last check found, in text order.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProblemSummary))]
    public partial IReadOnlyList<SqlCheckProblem> Problems { get; private set; } = [];

    // "2 problems"; null when there are none.
    public string? ProblemSummary => Problems.Count switch
    {
        0 => null,
        1 => Strings.SqlEditor_OneProblem,
        var count => string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_Problems, count),
    };

    // Why checking is not happening (the checker connection could not be opened); null normally.
    [ObservableProperty]
    public partial string? CheckStatus { get; private set; }

    // Starts a check CheckDelay after now, replacing one not finished yet. Nothing is checked while
    // the tab is disconnected, or with checking turned off.
    private void ScheduleCheck()
    {
        _checkCancel?.Cancel();
        _checkCancel?.Dispose();
        _checkCancel = null;
        if (!CheckAsYouType || Connection is not { } connection || _isDisposed)
        {
            Problems = [];
            CheckStatus = null;
            WhenChecked = Task.CompletedTask;
            return;
        }

        var cancel = _checkCancel = new CancellationTokenSource();
        WhenChecked = CheckLaterAsync(Text, connection.Checker, cancel.Token);
    }

    private async Task CheckLaterAsync(string text, CheckerConnection checker, CancellationToken cancellationToken)
    {
        try
        {
            if (CheckDelay > TimeSpan.Zero)
                await Task.Delay(CheckDelay, cancellationToken);
            while (true)
            {
                var result = await _checker.CheckAsync(text, CaretOffset, _transactionHadDdl, checker.CheckAsync, cancellationToken);
                // The text changed meanwhile: its own check will say what is wrong now.
                if (result is null || cancellationToken.IsCancellationRequested || Text != text)
                    return;
                Problems = result.Problems;
                CheckStatus = null;
                if (result.IsComplete)
                    return;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
            // The database disconnected meanwhile.
        }
        catch (CoreException ex)
        {
            if (cancellationToken.IsCancellationRequested)
                return;
            Problems = [];
            CheckStatus = string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_CheckPaused, ex.Message);
        }
    }

    // ---- History ----

    // Raised for each statement a run sent to the database (and each COMMIT, ROLLBACK or SET
    // TRANSACTION the editor carried out), with its outcome: the shell keeps them in the history.
    public event EventHandler<QueryHistoryEntry>? StatementRan;

    private void Record(string sql, Stopwatch clock, QueryOutcome outcome, long? count = null, string? error = null) =>
        StatementRan?.Invoke(this, new QueryHistoryEntry
        {
            At = DateTimeOffset.Now - clock.Elapsed,
            Sql = sql.Trim(),
            DatabaseName = DatabaseName,
            Target = Target,
            DurationMs = (long)clock.Elapsed.TotalMilliseconds,
            Outcome = outcome,
            Count = count,
            Error = error,
        });

    // ---- Session ----

    // The tab as session.json keeps it. A file's text is kept only when it has unsaved edits, so an
    // unchanged file is read again on restore (and shows any change made to it meanwhile).
    public SqlTabState SaveState(bool isActive) => new()
    {
        Number = Number,
        FilePath = FilePath,
        Draft = FilePath is null ? (Text.Length == 0 ? null : Text) : (HasChanges ? Text : null),
        CaretOffset = CaretOffset,
        Target = Target,
        AutoCommit = AutoCommit,
        Isolation = Isolation,
        Zoom = Zoom,
        IsActive = isActive,
    };

    // A tab as it was saved: disconnected until its database is connected. A file that cannot be
    // read any more keeps its path (Save writes it again) and says why in the error line.
    public static SqlEditorViewModel Restore(ConnectionManager connections, SqlTabState state, IDialogService dialogs)
    {
        var editor = new SqlEditorViewModel(connections, state.Target, state.Number, dialogs);
        string? error = null;
        if (state.FilePath is { } path)
        {
            try
            {
                editor.Load(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                editor.FilePath = path;
                error = string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_OpenFailed, Path.GetFileName(path), ex.Message);
            }
        }
        if (state.Draft is { } draft)
            editor.Text = draft;
        editor.CaretOffset = Math.Clamp(state.CaretOffset, 0, editor.Text.Length);
        editor.AutoCommit = state.AutoCommit;
        editor.Isolation = state.Isolation;
        editor.Zoom = state.Zoom > 0 ? state.Zoom : 1.0; // Sessions saved before zoom have none.
        editor.ErrorMessage = error;
        editor.UpdateTitle();
        return editor;
    }

    // Closing the tab stops its running statement, which would otherwise hold the editor connection
    // that every tab on the database shares.
    public void Dispose()
    {
        _isDisposed = true;
        _checkCancel?.Cancel();
        _stop?.Cancel();
        CloseQuery();
        // Rolls back an open transaction (after the cancelled statement has ended).
        _transaction?.Dispose();
        _transaction = null;
        _connections.Added -= OnConnectionAdded;
        _connections.Removed -= OnConnectionRemoved;
    }
}

// One entry of the isolation dropdown.
public sealed record IsolationChoice(TransactionIsolation Isolation, string Label);

// What CopyText writes.
public enum ResultCopyFormat
{
    Tsv,
    Csv,
    Inserts,
}
