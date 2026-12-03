using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SqlEditor;

// A SQL editor tab on one database. Run (Ctrl+Enter) runs the selection, or the statement at the
// caret, each statement in its own transaction, committed when it succeeds; the result shows under
// the editor. Statements run on the database's editor connection (ActiveConnection.Editor), and
// Stop (Ctrl+Break) cancels the one running: those already finished stay committed. The tab keeps its text when its database disconnects, and can run again once that
// database is connected again (from the same saved connection, or the same server, file and user).
public sealed partial class SqlEditorViewModel : DocumentViewModel, IDisposable
{
    public const int MaxRows = 1000;

    private readonly ConnectionManager _connections;
    private readonly IDialogService _dialogs;
    private readonly ConnectionSettings _target;
    private readonly Guid? _savedConnectionId;
    private string _savedText = string.Empty;
    private CancellationTokenSource? _stop;
    private bool _writeBom;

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
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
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
    [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(StopCommand))]
    public partial bool IsRunning { get; private set; }

    // The columns and rows of the last statement that returned rows; empty for none.
    [ObservableProperty]
    public partial IReadOnlyList<ResultColumn> ResultColumns { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<object?[]> ResultRows { get; private set; } = [];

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

        _stop = new CancellationTokenSource();
        IsRunning = true;
        var clock = Stopwatch.StartNew();
        QueryResultData? last = null;
        QueryResultData? lastWithRows = null;
        var done = 0;
        var cancelled = false;
        try
        {
            foreach (var statement in statements)
            {
                try
                {
                    last = await connection.Editor.ExecuteAsync(statement.Text, MaxRows, _stop.Token);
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
                if (last.Columns.Count > 0)
                    lastWithRows = last;
            }
        }
        finally
        {
            IsRunning = false;
            _stop.Dispose();
            _stop = null;
        }

        clock.Stop();
        if (lastWithRows is not null)
        {
            ResultColumns = lastWithRows.Columns;
            ResultRows = lastWithRows.Rows;
        }
        else if (done > 0)
        {
            ResultColumns = [];
            ResultRows = [];
        }

        var what = cancelled
            ? statements.Count == 1
                ? Strings.SqlEditor_Cancelled
                : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_CancelledAfter, done, statements.Count)
            : done == 0 ? Strings.SqlEditor_Failed : Describe(done, statements.Count == 1 ? last! : null);
        Summary = string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_SummaryWithTime, what, FormatElapsed(clock.Elapsed));
    }

    // Cancels the running statement; the run ends there, and later statements do not run.
    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Stop() => _stop?.Cancel();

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
            Connection = null;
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
        _stop?.Cancel();
        _connections.Added -= OnConnectionAdded;
        _connections.Removed -= OnConnectionRemoved;
    }
}
