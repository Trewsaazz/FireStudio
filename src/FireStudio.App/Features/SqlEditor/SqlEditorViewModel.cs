using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.DataTransfer;
using FireStudio.App.Features.History;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.Scripts;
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
    private readonly IScriptDatabases? _scriptDatabases;
    private readonly TimeProvider _time;
    private string _savedText = string.Empty;
    private CancellationTokenSource? _stop;
    private Encoding _fileEncoding = new UTF8Encoding(false, true);
    private string? _lineEnding;
    private EditorConnection? _fileConnection;
    // Disposing a script-file session can wait behind a cursor or transaction release.
    internal Task WhenFileConnectionClosed { get; private set; } = Task.CompletedTask;
    private EditorConnection ExecutionConnection => IsFileRun
        ? _fileConnection ??= new EditorConnection(Connection!.Session)
        : Connection!.Editor;

    public string? RunFilePath { get; private set; }
    public bool IsFileRun => RunFilePath is not null;
    public long RunFileSize { get; private set; }
    public string RunFileEncoding { get; set; } = string.Empty;

    internal void ConfigureFileRun(string path, Encoding encoding, long size)
    {
        RunFilePath = path;
        ExplainPlanCommand.NotifyCanExecuteChanged();
        RunFileSize = size;
        RunFileEncoding = encoding.WebName;
        _fileEncoding = encoding;
        ScriptOnError = FireStudio.App.Features.Scripts.ScriptOnError.Stop;
        OnPropertyChanged(nameof(Icon));
        OnPropertyChanged(nameof(StatusCursorText));
        OnPropertyChanged(nameof(StatusFileFormatText));
        UpdateTitle();
    }
    private bool _isDisposed;

    // The open query behind the shown result while it has more rows; null otherwise, and which
    // result tab owns it.
    private IQueryCursor? _cursor;
    private ScriptResultTab? _cursorTab;

    // Output tabs (0..MaxResults ResultOutputTabs followed by the LogOutputTab).
    private readonly LogOutputTab _logTab = new();
    private readonly List<ScriptLogRow> _allLogRows = [];
    private readonly List<ScriptLogRow> _pendingLogRows = [];
    private bool _userPickedOutputTab;
    private bool _suppressOutputTabPick;

    // Active run & pause/continue state.
    private Task _activeRun = Task.CompletedTask;
    private TaskCompletionSource<ErrorDecision>? _pauseDecision;
    private ScriptPosition? _continueAt;
    private int? _continueSelectionEnd;
    private int _offsetDelta;
    private int _pausedTextLength;
    private int _pausedPrefixLen;
    private int _pausedSuffixLen;
    private readonly List<SqlCheckProblem> _scriptFailures = [];

    // The tab's open transaction while auto-commit is off, and how many statements ran in it.
    private EditorTransaction? _transaction;
    private int _transactionStatements;
    private bool _autoCommit = true;

    public SqlEditorViewModel(
        ConnectionManager connections, ActiveConnection connection, string databaseName, int number, IDialogService dialogs,
        IScriptDatabases? scriptDatabases = null, TimeProvider? time = null)
        : this(connections, SqlEditorTarget.Of(connection, databaseName), number, dialogs, scriptDatabases, time)
    {
        Connection = connection;
    }

    // A tab for a database that may not be connected: it attaches when it is.
    public SqlEditorViewModel(
        ConnectionManager connections, SqlEditorTarget target, int number, IDialogService dialogs,
        IScriptDatabases? scriptDatabases = null, TimeProvider? time = null)
        : base(ContentIdFor(number), string.Empty)
    {
        _connections = connections;
        _dialogs = dialogs;
        _scriptDatabases = scriptDatabases;
        _time = time ?? TimeProvider.System;
        Target = target;
        Number = number;
        Connection = connections.Connections.FirstOrDefault(target.Matches);
        connections.Added += OnConnectionAdded;
        connections.Removed += OnConnectionRemoved;
        UpdateTitle();
    }

    public static string ContentIdFor(int number) => $"sql:{number}";

    public override DocumentIcon Icon => IsFileRun ? DocumentIcon.ScriptFile : DocumentIcon.Sql;

    public override bool HasUnsavedChanges => HasChanges;

    public int Number { get; }

    // The database the tab runs on (or will, once it is connected).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DatabaseName))]
    public partial SqlEditorTarget Target { get; private set; }

    public string DatabaseName => Target.DatabaseName;

    // The open session statements run on; null while its database is disconnected.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected), nameof(StatusText), nameof(IsProduction), nameof(IsReadOnly), nameof(CanContinue))]
    [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(RunScriptCommand), nameof(RunFromCaretCommand),
        nameof(ContinueCommand), nameof(LoadMoreCommand), nameof(LoadAllCommand), nameof(ExplainPlanCommand), nameof(ProfileCommand))]
    public partial ActiveConnection? Connection { get; private set; }

    public bool IsConnected => Connection is not null;

    // The database is marked as production: committing asks first.
    public bool IsProduction => Connection?.IsProduction == true;

    public bool IsReadOnly => Connection?.IsReadOnly == true;

    partial void OnConnectionChanged(ActiveConnection? oldValue, ActiveConnection? newValue)
    {
        _executionPlan?.Cancel();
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
        else if (e.PropertyName == nameof(ActiveConnection.IsReadOnly))
            OnPropertyChanged(nameof(IsReadOnly));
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
    private async Task<bool?> EndTransactionAsync(bool commit, bool retain, bool confirm = true)
    {
        if (_transaction is not { IsOpen: true } transaction)
            return true;
        if (confirm && commit && IsProduction
            && !ConfirmProduction(Strings.SqlEditor_ProductionCommitPrompt, Strings.SqlEditor_CommitChoice))
            return null;

        CloseQuery();
        try
        {
            if (commit)
                await transaction.CommitAsync(CancellationToken.None);
            else
                await transaction.RollbackAsync(CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (CoreException ex)
        {
            if (!confirm)
            {
                if (!commit)
                {
                    transaction.Dispose();
                    _transaction = null;
                    _transactionStatements = 0;
                    TransactionChanged();
                }
                throw;
            }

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
        _transaction = await ExecutionConnection.BeginTransactionAsync(isolation, cancellationToken);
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
    [NotifyPropertyChangedFor(nameof(HasChanges), nameof(HasUnsavedChanges))]
    public partial string Text { get; set; } = string.Empty;

    // The view's editor document (text and undo history), kept here so it outlives the view when
    // the docking manager builds the view again. Opaque to the view model.
    public object? EditorState { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<int> BookmarkLines { get; set; } = [];

    // Where the caret and selection are, as the view reports them.
    public int CaretOffset { get; set; }

    public int CaretLine { get; private set; } = 1;

    public int CaretColumn { get; private set; } = 1;

    public int SelectionStart { get; set; }

    public int SelectionLength { get; set; }
    private int _cursorCount = 1;

    public void UpdateCursor(int caretOffset, int line, int column, int selectionStart, int selectionLength, int cursorCount = 1)
    {
        var previousSelection = SelectionLength;
        CaretOffset = caretOffset;
        SelectionStart = selectionStart;
        SelectionLength = selectionLength;

        var normalizedLine = Math.Max(1, line);
        var normalizedColumn = Math.Max(1, column);
        if (normalizedLine != CaretLine || normalizedColumn != CaretColumn || selectionLength != previousSelection || cursorCount != _cursorCount)
        {
            _cursorCount = cursorCount;
            CaretLine = normalizedLine;
            CaretColumn = normalizedColumn;
            OnPropertyChanged(nameof(CaretLine));
            OnPropertyChanged(nameof(CaretColumn));
            OnPropertyChanged(nameof(StatusCursorText));
        }
    }

    public override string? StatusCursorText => IsFileRun ? null : FormatCursorStatus(CaretLine, CaretColumn, SelectionLength, _cursorCount);

    public override string? StatusFileFormatText => IsFileRun ? null : string.Format(CultureInfo.CurrentCulture,
        Strings.Status_FileFormat,
        _fileEncoding.WebName.ToUpperInvariant() + (_fileEncoding.Preamble.IsEmpty ? "" : " BOM"),
        _lineEnding switch { null => Strings.Status_NoLineEndings, "mixed" => Strings.Status_MixedLineEndings, _ => _lineEnding });

    public override string? StatusQueryText => IsRunning ? (ProgressText ?? Strings.SqlEditor_Running) : Summary;

    // The file this tab was opened from or saved to; null for a new one.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name))]
    public partial string? FilePath { get; private set; }

    internal void SetRestoredFilePath(string path) => FilePath = path;

    // "SQL 1", or the file's name.
    public string Name => FilePath is null
        ? string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_Name, Number)
        : Path.GetFileName(FilePath);

    // Whether the text differs from the file (or, for a new tab, is not empty).
    public bool HasChanges => Text != _savedText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(StatusQueryText), nameof(ShowsResultsPlaceholder), nameof(IsEditorReadOnly), nameof(CanContinue))]
    [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(RunScriptCommand), nameof(RunFromCaretCommand),
        nameof(ContinueCommand), nameof(StopCommand), nameof(LoadMoreCommand), nameof(LoadAllCommand),
        nameof(CommitCommand), nameof(RollbackCommand), nameof(FormatCommand), nameof(ExplainPlanCommand), nameof(ProfileCommand), nameof(ExportCsvCommand))]
    public partial bool IsRunning { get; private set; }

    partial void OnIsRunningChanged(bool value) => MoveChanged();

    [ObservableProperty]
    public partial bool IsScriptRun { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditorReadOnly), nameof(StatusText))]
    [NotifyCanExecuteChangedFor(nameof(RetryCommand), nameof(SkipCommand), nameof(SkipAllCommand),
        nameof(StopPausedCommand), nameof(FormatCommand))]
    public partial bool IsPaused { get; private set; }

    public bool IsEditorReadOnly => IsFileRun || (IsRunning && !IsPaused);

    [ObservableProperty]
    public partial string? PausedErrorHeader { get; private set; }

    [ObservableProperty]
    public partial string? PausedErrorDetail { get; private set; }

    [ObservableProperty]
    public partial bool IsPausedOnExternalFile { get; private set; }

    [ObservableProperty]
    public partial string PausedExternalSql { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsProgressIndeterminate { get; private set; } = true;

    [ObservableProperty]
    public partial double ProgressValue { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(StatusQueryText))]
    public partial string? ProgressText { get; private set; }

    [ObservableProperty]
    public partial int ScriptErrorCount { get; private set; }

    public bool CanContinue => !IsRunning && IsConnected && _continueAt is not null;

    public Task WhenRunFinished => _activeRun;

    // ---- Output tabs (Results 1..N + Log) ----

    public ObservableCollection<SqlResultsTabItem> OutputTabs { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLogTabSelected), nameof(IsStatsTabSelected), nameof(IsProfilerTabSelected),
        nameof(IsResultPanelVisible), nameof(HasResultTabSelected), nameof(IsSelectedResultPinned),
        nameof(SelectedExecutionStats), nameof(SelectedProfilerReport),
        nameof(ResultColumns), nameof(ResultRows), nameof(HasMoreRows),
        nameof(FilterText), nameof(FilterStatus), nameof(SortColumn), nameof(SortDirection),
        nameof(ShowsResultsPlaceholder))]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreCommand), nameof(LoadAllCommand), nameof(ExportCsvCommand),
        nameof(ExportResultDataCommand), nameof(TogglePinResultCommand), nameof(CompareResultsCommand))]
    public partial SqlResultsTabItem? SelectedOutputTab { get; set; }

    private ScriptResultTab? SelectedResultTab => (SelectedOutputTab as ResultOutputTab)?.Result;

    partial void OnSelectedOutputTabChanged(SqlResultsTabItem? oldValue, SqlResultsTabItem? newValue)
    {
        if (!_suppressOutputTabPick && IsRunning)
            _userPickedOutputTab = true;

        if (oldValue is ResultOutputTab oldResult)
            oldResult.Result.PropertyChanged -= OnSelectedResultPropertyChanged;
        if (newValue is ResultOutputTab newResult)
            newResult.Result.PropertyChanged += OnSelectedResultPropertyChanged;
    }

    private void OnSelectedResultPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ScriptResultTab.Rows):
                OnPropertyChanged(nameof(ResultRows));
                break;
            case nameof(ScriptResultTab.HasMoreRows):
                OnPropertyChanged(nameof(HasMoreRows));
                LoadMoreCommand.NotifyCanExecuteChanged();
                LoadAllCommand.NotifyCanExecuteChanged();
                break;
            case nameof(ScriptResultTab.FilterText):
                OnPropertyChanged(nameof(FilterText));
                break;
            case nameof(ScriptResultTab.FilterStatus):
                OnPropertyChanged(nameof(FilterStatus));
                break;
            case nameof(ScriptResultTab.SortColumn):
                OnPropertyChanged(nameof(SortColumn));
                break;
            case nameof(ScriptResultTab.SortDirection):
                OnPropertyChanged(nameof(SortDirection));
                break;
            case nameof(ScriptResultTab.IsPinned):
                OnPropertyChanged(nameof(IsSelectedResultPinned));
                break;
        }
    }

    public bool IsLogTabSelected => SelectedOutputTab?.IsLog == true;

    public bool IsStatsTabSelected => SelectedOutputTab is StatsOutputTab;

    public bool IsProfilerTabSelected => SelectedOutputTab is ProfilerOutputTab;

    public bool IsResultPanelVisible => SelectedOutputTab is null or ResultOutputTab;

    public bool HasResultTabSelected => SelectedOutputTab is ResultOutputTab;

    public bool IsSelectedResultPinned => SelectedResultTab?.IsPinned == true;

    public bool CanCompareResults => OutputTabs.OfType<ResultOutputTab>().Count() >= 2;

    [RelayCommand(CanExecute = nameof(HasResultTabSelected))]
    private void TogglePinResult(ResultOutputTab? tab = null)
    {
        var target = tab?.Result ?? SelectedResultTab;
        if (target is null)
            return;

        target.IsPinned = !target.IsPinned;
        OnPropertyChanged(nameof(IsSelectedResultPinned));
        OnPropertyChanged(nameof(CanCompareResults));
        CompareResultsCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void CloseResultTab(ResultOutputTab? tab)
    {
        if (tab is null || !OutputTabs.Contains(tab))
            return;

        var wasSelected = ReferenceEquals(SelectedOutputTab, tab);
        var idx = OutputTabs.IndexOf(tab);
        OutputTabs.Remove(tab);
        if (wasSelected)
        {
            var next = OutputTabs.Count == 0
                ? null
                : OutputTabs[Math.Min(idx, OutputTabs.Count - 1)];
            SelectOutputTab(next);
        }

        OnPropertyChanged(nameof(CanCompareResults));
        OnPropertyChanged(nameof(ShowsResultsPlaceholder));
        CompareResultsCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanCompareResults))]
    private void CompareResults()
    {
        var tabs = OutputTabs.OfType<ResultOutputTab>().Select(t => t.Result).ToList();
        if (tabs.Count < 2)
            return;

        var left = tabs.FirstOrDefault(t => t.IsPinned) ?? tabs[0];
        var right = SelectedResultTab is { } selected && !ReferenceEquals(selected, left)
            ? selected
            : tabs.Last(t => !ReferenceEquals(t, left));

        _dialogs.ShowResultSetCompare(tabs, left, right);
    }

    public QueryExecutionStatsData? SelectedExecutionStats => (SelectedOutputTab as StatsOutputTab)?.Stats;

    public ProfilerReportData? SelectedProfilerReport => (SelectedOutputTab as ProfilerOutputTab)?.Report;

    // The columns and rows of the selected result tab; empty for none.
    public IReadOnlyList<ResultColumn> ResultColumns => SelectedResultTab?.Columns ?? [];

    public IReadOnlyList<object?[]> ResultRows => SelectedResultTab?.Rows ?? [];

    // Whether the selected result has rows not loaded yet.
    public bool HasMoreRows => SelectedResultTab?.HasMoreRows == true;

    // Shows only rows with a value containing this text (ignoring case); empty shows all.
    public string FilterText
    {
        get => SelectedResultTab?.FilterText ?? _pendingFilterText;
        set
        {
            if (SelectedResultTab is { } tab)
            {
                if (tab.FilterText != value)
                    tab.FilterText = value;
            }
            else if (_pendingFilterText != value)
            {
                _pendingFilterText = value;
                OnPropertyChanged();
            }
        }
    }

    private string _pendingFilterText = string.Empty;

    public string? FilterStatus => SelectedResultTab?.FilterStatus;

    public int? SortColumn => SelectedResultTab?.SortColumn;

    public ListSortDirection? SortDirection => SelectedResultTab?.SortDirection;

    private bool CanExportCsv() => !_isDisposed && !IsRunning && ResultColumns.Count > 0;

    [RelayCommand(CanExecute = nameof(CanExportCsv), IncludeCancelCommand = true)]
    private async Task ExportCsvAsync(CancellationToken token)
    {
        var path = _dialogs.PickFileToSave(Strings.Csv_Export, "query-result.csv", Strings.Csv_FileFilter);
        if (path is null)
            return;

        var columns = ResultColumns;
        var rows = ResultRows.ToArray();
        try
        {
            await Task.Run(() => ScriptOutput.SaveCsvAsync(path,
                writer => ScriptOutput.WriteAsync(writer, columns, rows, token), token), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = string.Format(CultureInfo.CurrentCulture, Strings.Csv_ExportFailed, ex.Message);
        }
    }

    // ---- Script Log ----

    public ObservableCollection<ScriptLogRow> FilteredLogRows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLogFilterAll), nameof(IsLogFilterErrors), nameof(IsLogFilterSkipped))]
    public partial ScriptLogFilter LogFilter { get; set; } = ScriptLogFilter.All;

    partial void OnLogFilterChanged(ScriptLogFilter value) => RebuildFilteredLog();

    public bool IsLogFilterAll => LogFilter == ScriptLogFilter.All;

    public bool IsLogFilterErrors => LogFilter == ScriptLogFilter.Errors;

    public bool IsLogFilterSkipped => LogFilter == ScriptLogFilter.Skipped;

    [RelayCommand]
    private void SetLogFilter(ScriptLogFilter filter) => LogFilter = filter;

    [RelayCommand(CanExecute = nameof(CanExportCsv))]
    private async Task ExportResultDataAsync()
    {
        var path = _dialogs.PickFileToSave(
            Strings.ExportFormat_Title,
            "query-result.json",
            Strings.ExportFormat_Filter);
        if (path is null)
            return;

        var cols = ResultColumns;
        var rows = ResultRows.ToList();
        try
        {
            await using var stream = File.Create(path);
            var ext = Path.GetExtension(path);
            if (string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                DataFormats.WriteXlsx(stream, "Results", cols, rows);
            }
            else if (string.Equals(ext, ".sql", StringComparison.OrdinalIgnoreCase))
            {
                await using var writer = new StreamWriter(stream, Encoding.UTF8);
                DataFormats.WriteSqlScript(writer, "RESULTS", cols, rows, updateOrInsert: false);
            }
            else
            {
                DataFormats.WriteJson(stream, cols, rows);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = string.Format(CultureInfo.CurrentCulture, Strings.Csv_ExportFailed, ex.Message);
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsResultsPlaceholder), nameof(LogFilterAllLabel))]
    [NotifyCanExecuteChangedFor(nameof(SaveLogCommand))]
    public partial int LogCount { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogFilterErrorsLabel))]
    public partial int LogErrorCount { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogFilterSkippedLabel))]
    public partial int LogSkippedCount { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogCappedNotice))]
    public partial int LogSuccessesNotKept { get; private set; }

    public string LogFilterAllLabel => string.Format(CultureInfo.CurrentCulture, Strings.Script_LogFilterAll, LogCount);

    public string LogFilterErrorsLabel => string.Format(CultureInfo.CurrentCulture, Strings.Script_LogFilterErrors, LogErrorCount);

    public string LogFilterSkippedLabel => string.Format(CultureInfo.CurrentCulture, Strings.Script_LogFilterSkipped, LogSkippedCount);

    public string? LogCappedNotice => LogSuccessesNotKept <= 0
        ? null
        : string.Format(CultureInfo.CurrentCulture, Strings.Script_LogSuccessesNotKept, LogSuccessesNotKept);

    public string CopyLogText(IEnumerable<ScriptLogRow>? selectedRows)
    {
        var rows = selectedRows?.ToList();
        IReadOnlyList<ScriptLogRow> source = rows is { Count: > 0 } ? rows : FilteredLogRows;
        return ScriptLogExport.ToTsv(source.Select(row => row.Entry));
    }

    private bool CanSaveLog() => LogCount > 0;

    [RelayCommand(CanExecute = nameof(CanSaveLog))]
    private void SaveLog()
    {
        var baseName = Path.GetFileNameWithoutExtension(Name);
        var path = _dialogs.PickFileToSave(Strings.Script_SaveLogTitle, $"{baseName}-log.txt", Strings.Script_SaveLogFilter);
        if (path is null)
            return;

        var entries = _allLogRows.Select(row => row.Entry);
        var content = path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
            ? ScriptLogExport.ToCsv(entries)
            : ScriptLogExport.ToText(entries, Summary);
        try
        {
            File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = string.Format(CultureInfo.CurrentCulture, Strings.Script_SaveLogFailed, Path.GetFileName(path), ex.Message);
        }
    }

    public void ActivateLogRow(ScriptLogRow? row)
    {
        if (row is null)
            return;
        if (row.EditorOffset is { } offset)
        {
            MoveCaretTo(offset);
        }
        else if (row.InputFilePath is { } path && row.InputLine is { } line)
        {
            OpenFileAtLineRequested?.Invoke(this, (path, line));
        }
    }

    public void MoveCaretTo(int offset)
    {
        CaretOffset = Math.Clamp(offset, 0, Text.Length);
        CaretMoveRequested?.Invoke(this, CaretOffset);
    }

    public event EventHandler<(int Start, int Length)>? SelectionRevealRequested;

    public void RevealSpan(int start, int length)
    {
        var clampedStart = Math.Clamp(start, 0, Text.Length);
        var clampedLength = Math.Clamp(length, 0, Text.Length - clampedStart);
        SelectionStart = clampedStart;
        SelectionLength = clampedLength;
        CaretOffset = clampedStart + clampedLength;
        SelectionRevealRequested?.Invoke(this, (clampedStart, clampedLength));
    }

    // What the last run did ("12 rows · 8 ms", "3 rows affected · 2 ms").
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(StatusQueryText), nameof(ShowsResultsPlaceholder))]
    public partial string? Summary { get; private set; }

    // Firebird's message when the last run failed, or why a file could not be saved.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsResultsPlaceholder))]
    public partial string? ErrorMessage { get; private set; }

    // True while nothing has run in this tab (or the last result was cleared): the results card then
    // shows its empty state instead of an empty grid.
    public bool ShowsResultsPlaceholder => !IsRunning && ResultColumns.Count == 0 && Summary is null && ErrorMessage is null && LogCount == 0;

    // The line under the results: running/paused progress, not connected, the summary or a hint.
    public string StatusText =>
        IsRunning ? (ProgressText ?? Strings.SqlEditor_Running)
        : !IsConnected ? string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_NotConnected, DatabaseName)
        : Summary ?? Strings.SqlEditor_Hint;

    // Asks the view to put the caret at this offset (where Firebird says a statement went wrong).
    public event EventHandler<int>? ErrorPositionFound;

    // View hooks & events for gutter marks, runtime failure navigation, pause/continue anchors,
    // external INPUT file jumps, and background window attention.
    public Func<string?>? ReadPausedStatementText { get; set; }

    public Func<(int Offset, int Line, int Column)?>? ReadContinueAnchor { get; set; }

    public IReadOnlyList<SqlCheckProblem> ScriptFailures => _scriptFailures;

    public event EventHandler<ScriptStatementMarkEventArgs>? StatementMarkUpdated;

    public event EventHandler<IReadOnlyList<SqlCheckProblem>>? ScriptFailuresChanged;

    public event EventHandler<PauseEditRange?>? PauseEditChanged;

    public event EventHandler<int?>? ContinueAnchorChanged;

    public event EventHandler<(string FilePath, int Line)>? OpenFileAtLineRequested;

    public event EventHandler? ScriptAttentionRequested;

    partial void OnTextChanged(string value)
    {
        UpdateTitle();
        var ending = DetectLineEnding(value.AsSpan());
        if (_lineEnding != ending)
        {
            _lineEnding = ending;
            OnPropertyChanged(nameof(StatusFileFormatText));
        }
        ScheduleCheck();
    }

    private static string? DetectLineEnding(ReadOnlySpan<char> text)
    {
        string? ending = null;
        for (var index = text.IndexOfAny('\r', '\n'); index >= 0; index = text.IndexOfAny('\r', '\n'))
        {
            var pair = text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n';
            var next = pair ? "CRLF" : text[index] == '\r' ? "CR" : "LF";
            if (ending is not null && next != ending)
                return "mixed";
            ending = next;
            text = text[(index + (pair ? 2 : 1))..];
        }
        return ending;
    }

    partial void OnFilePathChanged(string? value) => UpdateTitle();

    private void UpdateTitle() =>
        Title = string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_Title, RunFilePath is null ? Name : Path.GetFileName(RunFilePath), DatabaseName);

    // Cancels the running statement, or the loading of more rows; a run ends there, and later
    // statements do not run.
    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Stop() => _stop?.Cancel();

    // ---- Loading more rows ----

    private bool CanLoadMore() => _cursorTab is not null && SelectedResultTab == _cursorTab && HasMoreRows && IsConnected && !IsRunning;

    // Loads the next MaxRows rows of the shown result.
    [RelayCommand(CanExecute = nameof(CanLoadMore))]
    private Task LoadMoreAsync() => FetchAsync(all: false);

    // Loads every remaining row of the shown result, LoadAllBatch at a time, until Stop.
    [RelayCommand(CanExecute = nameof(CanLoadMore))]
    private Task LoadAllAsync() => FetchAsync(all: true);

    private async Task FetchAsync(bool all)
    {
        if (_cursor is not { } cursor || _cursorTab is not { } tab)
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
                tab.Append(await cursor.FetchAsync(all ? LoadAllBatch : MaxRows, _stop.Token));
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

        var loadedCount = tab.LoadedCount;
        var what = stopped ? string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_LoadStopped, loadedCount)
            : tab.HasMoreRows ? string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_RowsLoadedMore, loadedCount)
            : loadedCount == 1 ? Strings.SqlEditor_OneRow
            : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_Rows, loadedCount);
        Summary = string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_SummaryWithTime, what, FormatElapsed(clock.Elapsed));
    }

    // Closes the shown result's open query, if it has one; its loaded rows stay.
    private void CloseQuery()
    {
        _cursor?.Dispose();
        _cursor = null;
        if (_cursorTab is not null)
        {
            _cursorTab.HasMoreRows = false;
            _cursorTab = null;
        }
        OnPropertyChanged(nameof(HasMoreRows));
        LoadMoreCommand.NotifyCanExecuteChanged();
        LoadAllCommand.NotifyCanExecuteChanged();
    }

    // ---- The rows shown ----

    // Shows a single result (null for none) for plain Run, preserving FilterText across runs while
    // clearing any previous sort.
    private void ShowSingleResult(QueryResultData? result)
    {
        var previousFilter = FilterText;
        ResetOutputTabs();
        if (result is not null)
        {
            var pinnedCount = OutputTabs.OfType<ResultOutputTab>().Count();
            var nextNumber = pinnedCount == 0
                ? 1
                : OutputTabs.OfType<ResultOutputTab>().Max(t => t.Result.QueryNumber) + 1;
            var header = pinnedCount == 0
                ? Strings.SqlEditor_Results
                : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_ResultsNumbered, nextNumber);
            var tab = new ScriptResultTab(nextNumber, header, null, result);
            if (!string.IsNullOrEmpty(previousFilter))
                tab.FilterText = previousFilter;
            var outputTab = new ResultOutputTab(tab);
            OutputTabs.Insert(pinnedCount, outputTab);
            SelectOutputTab(outputTab);
        }
        else
        {
            _pendingFilterText = previousFilter;
            SelectOutputTab(OutputTabs.Count > 0 ? OutputTabs[0] : null);
        }
        OnPropertyChanged(nameof(ResultColumns));
        OnPropertyChanged(nameof(ResultRows));
        OnPropertyChanged(nameof(ShowsResultsPlaceholder));
        OnPropertyChanged(nameof(CanCompareResults));
        CompareResultsCommand.NotifyCanExecuteChanged();
    }

    private void AttachStatsTab(QueryExecutionStatsData? stats)
    {
        if (stats is null)
            return;

        var tab = new StatsOutputTab(stats);
        OutputTabs.Add(tab);
        OnPropertyChanged(nameof(ShowsResultsPlaceholder));
    }

    private void ShowProfilerResult(QueryResultData? result, ProfilerReportData report)
    {
        ShowSingleResult(result);
        var profilerTab = new ProfilerOutputTab(report);
        OutputTabs.Add(profilerTab);
        SelectOutputTab(profilerTab);
        OnPropertyChanged(nameof(ShowsResultsPlaceholder));
    }

    private void ResetOutputTabs()
    {
        _suppressOutputTabPick = true;
        try
        {
            var pinned = OutputTabs.OfType<ResultOutputTab>().Where(t => t.IsPinned).ToList();
            SelectedOutputTab = null;
            OutputTabs.Clear();
            foreach (var tab in pinned)
                OutputTabs.Add(tab);
        }
        finally
        {
            _suppressOutputTabPick = false;
        }
        OnPropertyChanged(nameof(CanCompareResults));
        CompareResultsCommand.NotifyCanExecuteChanged();
    }

    private void SelectOutputTab(SqlResultsTabItem? tab)
    {
        _suppressOutputTabPick = true;
        try
        {
            SelectedOutputTab = tab;
        }
        finally
        {
            _suppressOutputTabPick = false;
        }
    }

    private void RebuildFilteredLog()
    {
        FilteredLogRows.Clear();
        var filter = LogFilter;
        foreach (var row in _allLogRows)
        {
            if (row.Matches(filter))
                FilteredLogRows.Add(row);
        }
    }

    // Sorts the active result tab by a column: ascending, then descending, then back to order read.
    public void SortBy(int column) => SelectedResultTab?.SortBy(column);

    // ---- Copying ----

    // The given rows (in that order) as text, with only the given columns (by index, in that order).
    public string CopyText(ResultCopyFormat format, IEnumerable<object?[]> rows, IReadOnlyList<int> columns) =>
        SelectedResultTab?.CopyText(format, rows, columns) ?? string.Empty;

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
    public void Load(string path) => Load(path, null);

    internal void Load(string path, Encoding? encoding)
    {
        using var reader = ScriptFileEncoding.Open(path, CancellationToken.None, encoding);
        string content;
        try
        {
            content = reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            // Strict decoding: a byte the encoding cannot represent is an error, not U+FFFD.
            throw new IOException(string.Format(CultureInfo.CurrentCulture, Strings.Script_FileNotDecodable,
                reader.CurrentEncoding.WebName));
        }
        _fileEncoding = reader.CurrentEncoding;
        OnPropertyChanged(nameof(StatusFileFormatText));
        _savedText = content;
        Text = _savedText;
        FilePath = path;
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(HasUnsavedChanges));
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
            var encoding = _fileEncoding;
            try
            {
                _ = encoding.GetByteCount(Text);
            }
            catch (EncoderFallbackException)
            {
                if (!_dialogs.Confirm(Strings.Command_SaveAs, Strings.Script_SaveAsUtf8))
                    return false;
                encoding = new UTF8Encoding(false, true);
            }
            var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
            var temporary = Path.Combine(directory, Path.GetRandomFileName());
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, encoding))
                    writer.Write(Text);
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                File.Delete(temporary);
            }
            _fileEncoding = encoding;
            OnPropertyChanged(nameof(StatusFileFormatText));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_SaveFailed, Path.GetFileName(path), ex.Message);
            return false;
        }

        _savedText = Text;
        FilePath = path;
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(HasUnsavedChanges));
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
        ClearContinueState();
        CloseFileConnection();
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

        _stop?.Cancel();
        ClearContinueState();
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
        CloseFileConnection();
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

    // ---- Script options ----

    private AppSettings _scriptDefaults = new();
    private bool _scriptOptionsCustomized;
    private bool _applyingScriptDefaults;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScriptUsesTransaction), nameof(ScriptOptionsSummary))]
    public partial ScriptMode ScriptMode { get; set; } = ScriptMode.IsqlCompatible;

    public bool ScriptUsesTransaction => ScriptMode != ScriptMode.EachStatement;

    [ObservableProperty]
    public partial ScriptOnError ScriptOnError { get; set; } = ScriptOnError.Pause;

    [ObservableProperty]
    public partial bool ScriptIgnoreHarmlessErrors { get; set; } = true;

    [ObservableProperty]
    public partial ScriptAtEnd ScriptAtEnd { get; set; } = ScriptAtEnd.CommitIfNoErrors;

    [ObservableProperty]
    public partial int ScriptCommitEvery { get; set; }

    [ObservableProperty]
    public partial TransactionIsolation ScriptIsolation { get; set; } = TransactionIsolation.Snapshot;

    [ObservableProperty]
    public partial int ScriptRowsPerResult { get; set; } = AppSettings.DefaultRowsPerResult;

    public string ScriptCommitEveryText
    {
        get => ScriptCommitEvery.ToString(CultureInfo.CurrentCulture);
        set
        {
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.CurrentCulture, out var parsed) && parsed >= 0)
                ScriptCommitEvery = Math.Clamp(parsed, 0, AppSettings.MaxCommitEvery);
        }
    }

    public string ScriptRowsPerResultText
    {
        get => ScriptRowsPerResult.ToString(CultureInfo.CurrentCulture);
        set
        {
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.CurrentCulture, out var parsed) && parsed > 0)
                ScriptRowsPerResult = Math.Clamp(parsed, AppSettings.MinRowsPerResult, AppSettings.MaxRowsPerResult);
        }
    }

    public string ScriptOptionsSummary => ScriptOptionChoices.ShortModeLabel(ScriptMode);

    public bool HasCustomScriptOptions => _scriptOptionsCustomized;

    partial void OnScriptModeChanged(ScriptMode value) => MarkScriptOptionsCustomized();
    partial void OnScriptOnErrorChanged(ScriptOnError value) => MarkScriptOptionsCustomized();
    partial void OnScriptIgnoreHarmlessErrorsChanged(bool value) => MarkScriptOptionsCustomized();
    partial void OnScriptAtEndChanged(ScriptAtEnd value) => MarkScriptOptionsCustomized();
    partial void OnScriptCommitEveryChanged(int value)
    {
        OnPropertyChanged(nameof(ScriptCommitEveryText));
        MarkScriptOptionsCustomized();
    }
    partial void OnScriptIsolationChanged(TransactionIsolation value) => MarkScriptOptionsCustomized();
    partial void OnScriptRowsPerResultChanged(int value)
    {
        OnPropertyChanged(nameof(ScriptRowsPerResultText));
        MarkScriptOptionsCustomized();
    }

    private void MarkScriptOptionsCustomized()
    {
        if (_applyingScriptDefaults)
            return;
        if (!_scriptOptionsCustomized)
        {
            _scriptOptionsCustomized = true;
            OnPropertyChanged(nameof(HasCustomScriptOptions));
        }
    }

    // Updates this tab's script options from Preferences unless the user customized them on this tab.
    public void ApplyScriptDefaults(AppSettings settings)
    {
        _scriptDefaults = settings;
        if (_scriptOptionsCustomized)
            return;
        ApplyScriptOptionsCore(settings.ToScriptOptions(), customized: false);
    }

    [RelayCommand]
    private void ResetScriptOptions() => ApplyScriptOptionsCore(_scriptDefaults.ToScriptOptions(), customized: false);

    private void ApplyScriptOptionsCore(ScriptOptions options, bool customized)
    {
        _applyingScriptDefaults = true;
        try
        {
            ScriptMode = options.Mode;
            ScriptOnError = options.OnError;
            ScriptIgnoreHarmlessErrors = options.IgnoreHarmlessErrors;
            ScriptAtEnd = options.AtEnd;
            ScriptCommitEvery = options.CommitEvery;
            ScriptIsolation = options.Isolation;
            ScriptRowsPerResult = options.RowsPerResult;
        }
        finally
        {
            _applyingScriptDefaults = false;
        }
        if (_scriptOptionsCustomized != customized)
        {
            _scriptOptionsCustomized = customized;
            OnPropertyChanged(nameof(HasCustomScriptOptions));
        }
    }

    public ScriptOptions BuildScriptOptions() => new()
    {
        Mode = ScriptMode,
        OnError = ScriptOnError,
        IgnoreHarmlessErrors = ScriptIgnoreHarmlessErrors,
        AtEnd = ScriptAtEnd,
        CommitEvery = Math.Clamp(ScriptCommitEvery, 0, AppSettings.MaxCommitEvery),
        Isolation = ScriptIsolation,
        RowsPerResult = Math.Clamp(ScriptRowsPerResult, AppSettings.MinRowsPerResult, AppSettings.MaxRowsPerResult),
    };

    // How Format writes keywords (Preferences).
    public KeywordCase KeywordCase { get; set; } = KeywordCase.Upper;

    // ---- Format ----

    private bool CanFormat() => !IsEditorReadOnly;

    // Lays out the selection, or the whole text without one (Ctrl+Shift+F), as one undo step; the
    // caret stays by the same code. Text the formatter cannot lay out safely is left as it is.
    [RelayCommand(CanExecute = nameof(CanFormat))]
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

    // Line numbers and wrapping of long lines in the editor (Preferences).
    [ObservableProperty]
    public partial bool ShowLineNumbers { get; set; } = true;

    [ObservableProperty]
    public partial bool WordWrap { get; set; }

    public bool WarnUnsafeDml { get; set; } = true;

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

    private void Record(string sql, TimeSpan elapsed, QueryOutcome outcome, long? count = null, string? error = null) =>
        StatementRan?.Invoke(this, new QueryHistoryEntry
        {
            At = DateTimeOffset.Now - elapsed,
            Sql = sql.Trim(),
            DatabaseName = DatabaseName,
            Target = Target,
            DurationMs = (long)elapsed.TotalMilliseconds,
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
        BookmarkLines = [.. BookmarkLines],
        Target = Target,
        AutoCommit = AutoCommit,
        Isolation = Isolation,
        Zoom = Zoom,
        ScriptOptions = _scriptOptionsCustomized ? ScriptTabOptions.From(BuildScriptOptions()) : null,
        IsActive = isActive,
        IsPinned = IsPinned,
    };

    // A tab as it was saved: disconnected until its database is connected. A file that cannot be
    // read any more keeps its path (Save writes it again) and says why in the error line.
    public static SqlEditorViewModel Restore(
        ConnectionManager connections, SqlTabState state, IDialogService dialogs, IScriptDatabases? scriptDatabases = null)
    {
        var editor = new SqlEditorViewModel(connections, state.Target, state.Number, dialogs, scriptDatabases);
        string? error = null;
        if (state.FilePath is { } path)
        {
            try
            {
                editor.Load(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A file that is gone keeps its path (Save writes it again). One that exists but cannot be
                // read or decoded must not get it: Save would replace the user's file with the empty tab.
                if (!File.Exists(path))
                    editor.FilePath = path;
                error = string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_OpenFailed, Path.GetFileName(path), ex.Message);
            }
        }
        if (state.Draft is { } draft)
            editor.Text = draft;
        editor.CaretOffset = Math.Clamp(state.CaretOffset, 0, editor.Text.Length);
        editor.BookmarkLines = (state.BookmarkLines ?? []).Where(line => line > 0).Distinct().Order().ToArray();
        editor.AutoCommit = state.AutoCommit;
        editor.Isolation = state.Isolation;
        editor.Zoom = state.Zoom > 0 ? state.Zoom : 1.0; // Sessions saved before zoom have none.
        if (state.ScriptOptions is { } scriptOptions)
            editor.ApplyScriptOptionsCore(scriptOptions.ToScriptOptions(), customized: true);
        editor.ErrorMessage = error;
        editor.IsPinned = state.IsPinned;
        editor.UpdateTitle();
        return editor;
    }

    // Closing the tab stops its running statement, which would otherwise hold the editor connection
    // that every tab on the database shares.
    public void Dispose()
    {
        _isDisposed = true;
        ExportCsvCommand.Cancel();
        _executionPlan?.Cancel();
        ExplainPlanCommand.NotifyCanExecuteChanged();
        _checkCancel?.Cancel();
        _stop?.Cancel();
        CloseQuery();
        // Rolls back an open transaction (after the cancelled statement has ended).
        _transaction?.Dispose();
        _transaction = null;
        CloseFileConnection();
        _connections.Added -= OnConnectionAdded;
        _connections.Removed -= OnConnectionRemoved;
    }

    private void CloseFileConnection()
    {
        if (_fileConnection is not { } connection)
            return;
        _fileConnection = null;
        connection.Dispose();
        WhenFileConnectionClosed = Task.WhenAll(WhenFileConnectionClosed, connection.Closed);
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
