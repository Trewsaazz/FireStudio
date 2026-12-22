using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using FireStudio.App.Connections;
using FireStudio.App.Features.BlobEditor;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.DataTransfer;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FireStudio.App.Features.TableData;

// A document showing the rows of a table or view, a page at a time, sorted and filtered on the server.
// Tables with a primary key can be edited in place: inserts, cell edits and deletes are staged in
// the grid and sent together, in one transaction, by Commit (or all discarded by Rollback).
public sealed partial class TableDataViewModel : DocumentViewModel, IDatabaseDocument, IStoppableDocument
{
    public const int PageSize = 200;

    public int RowsPerPage { get; set; } = PageSize;

    private readonly IDialogService _dialogs;
    private bool _keysLoaded;
    private TimeSpan? _lastElapsed;
    private IReadOnlyList<OutlineForeignKey> _outgoingForeignKeys = [];
    private IReadOnlyList<OutlineForeignKey> _incomingForeignKeys = [];

    public TableDataViewModel(ActiveConnection connection, string databaseName, string table, IDialogService dialogs,
        DatabaseObjectType objectType = DatabaseObjectType.Table, string? initialFilter = null, string? contentId = null,
        string? initialSortColumn = null, bool initialSortDescending = false)
        : base(contentId ?? ContentIdFor(connection, table), $"{table} ({databaseName})")
    {
        _dialogs = dialogs;
        Connection = connection;
        DatabaseName = databaseName;
        Table = table;
        ObjectType = objectType;
        Filter = initialFilter?.Trim() ?? string.Empty;
        AppliedFilter = Filter;
        SortColumn = string.IsNullOrWhiteSpace(initialSortColumn) ? null : initialSortColumn;
        SortDescending = SortColumn is not null && initialSortDescending;
        Connection.SchemaChanged += OnSchemaChanged;
    }

    public ActiveConnection Connection { get; }

    public string DatabaseName { get; }

    public string Table { get; }
    public DatabaseObjectType ObjectType { get; }

    public override DocumentIcon Icon => DocumentIcon.Table;

    public override bool HasUnsavedChanges => HasChanges;

    // Column descriptions from the last load; the view builds its grid columns from these.
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportCsvCommand), nameof(ImportCsvCommand))]
    public partial IReadOnlyList<ResultColumn> Columns { get; private set; } = [];

    public ObservableCollection<TableRow> Rows { get; } = [];

    // The table's primary key columns; empty for views and tables without one.
    [ObservableProperty]
    public partial IReadOnlyList<string> PrimaryKey { get; private set; } = [];

    // The table's columns that take part in a foreign key; shown with a link icon.
    [ObservableProperty]
    public partial IReadOnlyList<string> ForeignKeyColumns { get; private set; } = [];

    // Whether rows can be edited: only when each one can be targeted through its primary key.
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddNewRowCommand), nameof(DeleteRowsCommand))]
    public partial bool IsEditable { get; private set; }

    // WHERE condition being typed, e.g. CITY = 'Madrid'. Applied with ApplyFilter.
    [ObservableProperty]
    public partial string Filter { get; set; }

    // The condition the current rows were loaded with.
    [ObservableProperty]
    public partial string AppliedFilter { get; private set; }

    [ObservableProperty]
    public partial string? SortColumn { get; private set; }

    [ObservableProperty]
    public partial bool SortDescending { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreCommand), nameof(RefreshCommand), nameof(ApplyFilterCommand), nameof(SortByCommand),
        nameof(AddNewRowCommand), nameof(DeleteRowsCommand), nameof(CommitCommand), nameof(RollbackCommand),
        nameof(ExportCsvCommand), nameof(ImportCsvCommand))]
    [NotifyPropertyChangedFor(nameof(StatusQueryText))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreCommand))]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(StatusQueryText))]
    public partial bool HasMoreRows { get; private set; }

    // Rows with staged inserts, edits or deletes, not yet committed.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges), nameof(HasUnsavedChanges), nameof(StatusText))]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand), nameof(ApplyFilterCommand), nameof(SortByCommand),
        nameof(CommitCommand), nameof(RollbackCommand), nameof(ImportCsvCommand))]
    public partial int PendingChanges { get; private set; }

    public bool HasChanges => PendingChanges > 0;

    // Why the last load or commit failed, in Firebird's words.
    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    [ObservableProperty]
    public partial string? ImportStatus { get; private set; }

    [ObservableProperty]
    public partial bool IsFindOpen { get; private set; }

    [ObservableProperty]
    public partial string FindQuery { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FindStatusText { get; private set; } = string.Empty;

    public IReadOnlyList<GridCellPosition> FindMatches { get; private set; } = [];

    public int CurrentFindIndex { get; private set; } = -1;

    public event EventHandler<GridCellPosition>? RevealCellRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusCursorText))]
    public partial string? SelectionAggregatesText { get; private set; }

    [ObservableProperty]
    public partial bool ShowValueInspector { get; set; }

    [ObservableProperty]
    public partial InspectedValue? InspectedCell { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DuplicateRowCommand), nameof(PreviousRecordCommand), nameof(NextRecordCommand))]
    [NotifyPropertyChangedFor(nameof(FormRecordPositionText))]
    public partial TableRow? SelectedRow { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGridView))]
    public partial bool IsFormView { get; set; }

    public bool IsGridView => !IsFormView;

    public ObservableCollection<RecordFormField> FormFields { get; } = [];

    public string FormRecordPositionText
    {
        get
        {
            if (SelectedRow is null || Rows.Count == 0)
                return Strings.TableData_FormNoRow;
            var index = Rows.IndexOf(SelectedRow);
            return index < 0
                ? Strings.TableData_FormNoRow
                : string.Format(CultureInfo.CurrentCulture, Strings.TableData_FormPosition, index + 1, Rows.Count);
        }
    }

    partial void OnSelectedRowChanged(TableRow? value)
    {
        if (IsFormView)
            RebuildFormFields();
    }

    partial void OnIsFormViewChanged(bool value)
    {
        if (value)
        {
            if (SelectedRow is null && Rows.Count > 0)
                SelectedRow = Rows[0];
            RebuildFormFields();
        }
    }

    [RelayCommand]
    private void ToggleFormView() => IsFormView = !IsFormView;

    private bool CanGoPreviousRecord() => Rows.Count > 0 && SelectedRow is not null && Rows.IndexOf(SelectedRow) > 0;

    [RelayCommand(CanExecute = nameof(CanGoPreviousRecord))]
    private void PreviousRecord()
    {
        if (SelectedRow is null)
            return;
        var index = Rows.IndexOf(SelectedRow);
        if (index > 0)
            SelectedRow = Rows[index - 1];
    }

    private bool CanGoNextRecord() => Rows.Count > 0 && SelectedRow is not null && Rows.IndexOf(SelectedRow) is >= 0 and var idx && idx < Rows.Count - 1;

    [RelayCommand(CanExecute = nameof(CanGoNextRecord))]
    private void NextRecord()
    {
        if (SelectedRow is null)
            return;
        var index = Rows.IndexOf(SelectedRow);
        if (index >= 0 && index < Rows.Count - 1)
            SelectedRow = Rows[index + 1];
    }

    private void RebuildFormFields()
    {
        FormFields.Clear();
        if (SelectedRow is not { } row || Columns.Count == 0)
            return;

        for (var i = 0; i < Columns.Count; i++)
        {
            var col = Columns[i];
            var canEdit = IsColumnEditable(i) && !row.IsDeleted;
            var raw = row[i];
            var field = new RecordFormField(
                i,
                col.Name,
                col.TypeName,
                PrimaryKey.Contains(col.Name, StringComparer.Ordinal),
                ForeignKeyColumns.Contains(col.Name, StringComparer.Ordinal),
                canEdit,
                raw is null,
                raw is null ? string.Empty : ValueFormatter.Format(raw),
                ApplyFormFieldValue,
                SetFormFieldNull);
            FormFields.Add(field);
        }
    }

    private string? ApplyFormFieldValue(int columnIndex, string text)
    {
        if (SelectedRow is not { } row || !IsColumnEditable(columnIndex) || row.IsDeleted)
            return null;

        try
        {
            var parsed = ValueParser.Parse(text, Columns[columnIndex].Kind);
            if (!Equals(row[columnIndex], parsed))
            {
                RecordUndoSnapshot();
                row[columnIndex] = parsed;
            }
            return null;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            return ex.Message;
        }
    }

    private void SetFormFieldNull(int columnIndex)
    {
        if (SelectedRow is not { } row || !CanSetNull(row, columnIndex))
            return;

        SetNull(row, columnIndex);
        if (columnIndex >= 0 && columnIndex < FormFields.Count)
            FormFields[columnIndex].SyncFromRow(null);
    }

    private sealed record StagedSnapshot(
        List<(TableRow Row, object?[] Values, bool IsDeleted, int[] Dirty)> Existing,
        List<(TableRow Row, int Index, object?[] Values)> Added);

    private readonly Stack<StagedSnapshot> _undoStack = new();
    private readonly Stack<StagedSnapshot> _redoStack = new();

    public bool CanUndoEdit => !IsLoading && _undoStack.Count > 0;

    public bool CanRedoEdit => !IsLoading && _redoStack.Count > 0;

    public void InspectCell(TableRow? row, int columnIndex)
    {
        if (row is null || columnIndex < 0 || columnIndex >= Columns.Count)
        {
            InspectedCell = null;
            return;
        }
        InspectedCell = ValueInspector.Inspect(Columns[columnIndex].Name, row[columnIndex]);
    }

    [RelayCommand]
    private void ToggleValueInspector() => ShowValueInspector = !ShowValueInspector;

    public void RecordUndoSnapshot()
    {
        var existing = new List<(TableRow, object?[], bool, int[])>();
        var added = new List<(TableRow, int, object?[])>();
        for (var i = 0; i < Rows.Count; i++)
        {
            var r = Rows[i];
            if (r.IsNew)
                added.Add((r, i, r.CloneValues()));
            else
                existing.Add((r, r.CloneValues(), r.IsDeleted, r.DirtyColumns()));
        }
        _undoStack.Push(new StagedSnapshot(existing, added));
        _redoStack.Clear();
        NotifyUndoRedoChanged();
    }

    private StagedSnapshot CaptureSnapshot()
    {
        var existing = new List<(TableRow, object?[], bool, int[])>();
        var added = new List<(TableRow, int, object?[])>();
        for (var i = 0; i < Rows.Count; i++)
        {
            var r = Rows[i];
            if (r.IsNew)
                added.Add((r, i, r.CloneValues()));
            else
                existing.Add((r, r.CloneValues(), r.IsDeleted, r.DirtyColumns()));
        }
        return new StagedSnapshot(existing, added);
    }

    private void RestoreSnapshot(StagedSnapshot snap)
    {
        foreach (var r in Rows.Where(x => x.IsNew).ToList())
            Rows.Remove(r);
        foreach (var (row, values, isDeleted, dirty) in snap.Existing)
            row.RestoreState(values, isDeleted, dirty);
        foreach (var (row, idx, values) in snap.Added.OrderBy(a => a.Index))
        {
            row.RestoreState(values, false, Enumerable.Range(0, values.Length));
            Track(row);
            Rows.Insert(Math.Clamp(idx, 0, Rows.Count), row);
        }
        UpdatePendingChanges();
    }

    private void NotifyUndoRedoChanged()
    {
        OnPropertyChanged(nameof(CanUndoEdit));
        OnPropertyChanged(nameof(CanRedoEdit));
        UndoEditCommand.NotifyCanExecuteChanged();
        RedoEditCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanUndoEdit))]
    private void UndoEdit()
    {
        if (_undoStack.Count == 0)
            return;
        _redoStack.Push(CaptureSnapshot());
        RestoreSnapshot(_undoStack.Pop());
        NotifyUndoRedoChanged();
        if (IsFormView)
            RebuildFormFields();
    }

    [RelayCommand(CanExecute = nameof(CanRedoEdit))]
    private void RedoEdit()
    {
        if (_redoStack.Count == 0)
            return;
        _undoStack.Push(CaptureSnapshot());
        RestoreSnapshot(_redoStack.Pop());
        NotifyUndoRedoChanged();
        if (IsFormView)
            RebuildFormFields();
    }

    public override string? StatusCursorText => SelectionAggregatesText;

    // "200 rows (more available)" or "57 rows", plus "3 unsaved changes" while edits are staged.
    public string StatusText
    {
        get
        {
            var rows = string.Format(CultureInfo.CurrentCulture,
                HasMoreRows ? Strings.TableData_RowsMore : Strings.TableData_Rows, Rows.Count(r => !r.IsNew));
            return HasChanges
                ? rows + " · " + string.Format(CultureInfo.CurrentCulture, Strings.TableData_PendingChanges, PendingChanges)
                : rows;
        }
    }

    public override string? StatusQueryText
    {
        get
        {
            if (IsLoading)
                return Strings.Explorer_Loading;
            if (_lastElapsed is not { } elapsed)
                return null;
            var rows = string.Format(CultureInfo.CurrentCulture,
                HasMoreRows ? Strings.TableData_RowsMore : Strings.TableData_Rows, Rows.Count(r => !r.IsNew));
            return string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_SummaryWithTime,
                rows, SqlEditorViewModel.FormatElapsed(elapsed));
        }
    }

    public event EventHandler<ForeignKeyTarget>? NavigateForeignKeyRequested;

    public IReadOnlyList<ForeignKeyTarget> GetOutgoingForeignKeys(TableRow row, int columnIndex) =>
        ForeignKeyNavigation.GetOutgoingTargets(row, columnIndex, Columns, _outgoingForeignKeys);

    public IReadOnlyList<ForeignKeyTarget> GetIncomingForeignKeys(TableRow row) =>
        ForeignKeyNavigation.GetIncomingTargets(row, Columns, _incomingForeignKeys);

    public void NavigateForeignKey(ForeignKeyTarget target) =>
        NavigateForeignKeyRequested?.Invoke(this, target);

    public Task ApplyFilterTextAsync(string filter)
    {
        if (!CanReload())
            return Task.CompletedTask;

        Filter = filter.Trim();
        AppliedFilter = Filter;
        return LoadPageAsync(reset: true);
    }

    public string? BuildValueFilter(TableRow row, int columnIndex)
    {
        if (columnIndex < 0 || columnIndex >= Columns.Count)
            return null;

        var column = Columns[columnIndex];
        if (column.Kind == ResultColumnKind.Unknown)
            return null;

        if (row[columnIndex] is null)
            return $"{TableQuery.Quote(column.Name)} is null";

        if (column.Kind == ResultColumnKind.Binary)
            return null;

        return $"{TableQuery.Quote(column.Name)} = {ResultExport.Literal(row[columnIndex], column.Kind)}";
    }

    public bool CanFilterByValue(TableRow row, int columnIndex) =>
        CanReload() && BuildValueFilter(row, columnIndex) is not null;

    public Task FilterByValueAsync(TableRow row, int columnIndex) =>
        CanFilterByValue(row, columnIndex) && BuildValueFilter(row, columnIndex) is { } clause
            ? ApplyFilterTextAsync(clause)
            : Task.CompletedTask;

    public void UpdateSelectionAggregates(IEnumerable<(object? Value, ResultColumnKind Kind)> cells) =>
        SelectionAggregatesText = SelectionAggregates.Summarize(cells);

    [RelayCommand]
    private void OpenFind()
    {
        IsFindOpen = true;
        RefreshFindMatches(revealFirst: true);
    }

    [RelayCommand]
    private void CloseFind()
    {
        IsFindOpen = false;
        FindMatches = [];
        CurrentFindIndex = -1;
        FindStatusText = string.Empty;
        FindNextCommand.NotifyCanExecuteChanged();
        FindPreviousCommand.NotifyCanExecuteChanged();
    }

    private bool HasFindMatches() => FindMatches.Count > 0;

    [RelayCommand(CanExecute = nameof(HasFindMatches))]
    private void FindNext() => MoveFindMatch(1);

    [RelayCommand(CanExecute = nameof(HasFindMatches))]
    private void FindPrevious() => MoveFindMatch(-1);

    partial void OnFindQueryChanged(string value)
    {
        if (IsFindOpen)
            RefreshFindMatches(revealFirst: true);
    }

    private void MoveFindMatch(int delta)
    {
        if (FindMatches.Count == 0)
            return;

        CurrentFindIndex = CurrentFindIndex < 0
            ? (delta >= 0 ? 0 : FindMatches.Count - 1)
            : (CurrentFindIndex + delta + FindMatches.Count) % FindMatches.Count;
        UpdateFindStatus();
        RevealCellRequested?.Invoke(this, FindMatches[CurrentFindIndex]);
    }

    private void RefreshFindMatches(bool revealFirst)
    {
        FindMatches = SelectionAggregates.FindMatches(Rows, Columns.Count, FindQuery)
            .Where(match => !_layout.TryGetValue(Columns[match.ColumnIndex].Name, out var state) || !state.IsHidden)
            .ToList();
        CurrentFindIndex = FindMatches.Count > 0 ? 0 : -1;
        UpdateFindStatus();
        FindNextCommand.NotifyCanExecuteChanged();
        FindPreviousCommand.NotifyCanExecuteChanged();
        if (revealFirst && CurrentFindIndex >= 0)
            RevealCellRequested?.Invoke(this, FindMatches[CurrentFindIndex]);
    }

    private void UpdateFindStatus()
    {
        if (string.IsNullOrWhiteSpace(FindQuery))
            FindStatusText = string.Empty;
        else if (FindMatches.Count == 0)
            FindStatusText = Strings.TableData_FindNoMatches;
        else
            FindStatusText = string.Format(CultureInfo.CurrentCulture, Strings.TableData_FindMatchCount, CurrentFindIndex + 1, FindMatches.Count);
    }

    public static string ContentIdFor(ActiveConnection connection, string table) =>
        $"table:{connection.Id:N}:{table}";

    // ---- Column layout: which columns show, how wide and in what order, and how many are frozen ----

    public TableViewStateStore? ViewStateStore { get; set; }

    public bool RememberColumnLayout { get; set; } = true;

    public ObservableCollection<ColumnChoice> ColumnChoices { get; } = [];

    public IReadOnlyList<int> FrozenColumnChoices { get; private set; } = [0];

    [ObservableProperty]
    public partial int FrozenColumnCount { get; set; }

    // Per column name: the width, position and visibility the grid should start with.
    public IReadOnlyDictionary<string, TableColumnState> SavedColumnStates => _layout;

    // Visibility or the frozen count changed (the grid applies them); LayoutReset: rebuild the columns from scratch.
    public event EventHandler? LayoutChanged;

    public event EventHandler? LayoutReset;

    private readonly Dictionary<string, TableColumnState> _layout = new(StringComparer.Ordinal);
    private bool _applyingLayout;
    private bool _layoutDirty;

    private bool UsesLayoutStore => RememberColumnLayout && ViewStateStore is not null;

    private ConnectionSettings StateDatabase => Connection.Session.Settings;

    private void LoadLayout(IReadOnlyList<ResultColumn> columns, bool useSaved = true)
    {
        _applyingLayout = true;
        try
        {
            var saved = useSaved && _layout.Count > 0
                ? new TableViewState { Columns = [.. _layout.Values], FrozenColumnCount = FrozenColumnCount }
                : useSaved && UsesLayoutStore ? ViewStateStore!.Get(StateDatabase, Table) : null;

            foreach (var old in ColumnChoices)
                old.PropertyChanged -= OnColumnChoiceChanged;
            ColumnChoices.Clear();
            _layout.Clear();

            var savedByName = (saved?.Columns ?? []).GroupBy(c => c.Name, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            for (var i = 0; i < columns.Count; i++)
            {
                var name = columns[i].Name;
                var state = savedByName.TryGetValue(name, out var known)
                    ? known
                    : new TableColumnState { Name = name, DisplayIndex = int.MaxValue };
                if (state.Width is { } width && (!double.IsFinite(width) || width <= 0))
                    state.Width = null;
                _layout[name] = state;
                var choice = new ColumnChoice(name, !state.IsHidden);
                choice.PropertyChanged += OnColumnChoiceChanged;
                ColumnChoices.Add(choice);
            }

            var displayIndex = 0;
            foreach (var state in _layout.Values.OrderBy(c => c.DisplayIndex))
                state.DisplayIndex = displayIndex++;

            UpdateFrozenColumnChoices(saved?.FrozenColumnCount ?? 0);
        }
        finally
        {
            _applyingLayout = false;
        }
    }

    private void OnColumnChoiceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_applyingLayout || sender is not ColumnChoice choice || e.PropertyName != nameof(ColumnChoice.IsVisible))
            return;
        if (_layout.TryGetValue(choice.Name, out var state))
            state.IsHidden = !choice.IsVisible;
        _applyingLayout = true;
        try
        {
            UpdateFrozenColumnChoices(FrozenColumnCount);
        }
        finally
        {
            _applyingLayout = false;
        }
        _layoutDirty = true;
        PersistLayout();
        LayoutChanged?.Invoke(this, EventArgs.Empty);
        if (IsFindOpen)
            RefreshFindMatches(revealFirst: true);
    }

    private void UpdateFrozenColumnChoices(int count)
    {
        FrozenColumnChoices = [.. Enumerable.Range(0, ColumnChoices.Count(c => c.IsVisible) + 1)];
        OnPropertyChanged(nameof(FrozenColumnChoices));
        FrozenColumnCount = Math.Clamp(count, 0, FrozenColumnChoices[^1]);
    }

    partial void OnFrozenColumnCountChanged(int value)
    {
        if (_applyingLayout)
            return;
        _layoutDirty = true;
        PersistLayout();
        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    // The grid reports the widths and positions the user dragged the columns to.
    public bool RecordColumnLayout(IEnumerable<(string Name, double? Width, int DisplayIndex)> columns)
    {
        var changed = false;
        foreach (var (name, width, displayIndex) in columns)
        {
            if (!_layout.TryGetValue(name, out var state))
                continue;
            changed |= state.Width != width || state.DisplayIndex != displayIndex;
            state.Width = width;
            state.DisplayIndex = displayIndex;
        }
        _layoutDirty |= changed;
        return changed;
    }

    public void PersistLayout()
    {
        if (!_layoutDirty)
            return;
        _layoutDirty = false;
        if (!UsesLayoutStore || _layout.Count == 0)
            return;
        ViewStateStore!.Save(StateDatabase, Table, new TableViewState
        {
            FrozenColumnCount = FrozenColumnCount,
            Columns = [.. _layout.Values.OrderBy(c => c.DisplayIndex)],
        });
    }

    [RelayCommand]
    private void ResetColumnLayout()
    {
        _layoutDirty = false;
        ViewStateStore?.Reset(StateDatabase, Table);
        LoadLayout(Columns, useSaved: false);
        LayoutReset?.Invoke(this, EventArgs.Empty);
        if (IsFindOpen)
            RefreshFindMatches(revealFirst: true);
    }

    // Whether cells of a column can be typed into. Binary values use the blob editor (EditValue) instead.
    public bool IsColumnEditable(int index) =>
        IsEditable && Columns[index].Kind is not (ResultColumnKind.Binary or ResultColumnKind.Unknown);

    // Loads the first page. Called when the document opens.
    public Task LoadAsync() => LoadPageAsync(reset: true);

    // Opens a cell in the blob viewer/editor. On OK the new value is staged like any cell edit;
    // the editor is read-only where the grid is (no primary key, row marked for deletion, ...).
    public void EditValue(TableRow row, int column)
    {
        var canEdit = IsEditable && !row.IsDeleted && Columns[column].Kind != ResultColumnKind.Unknown;
        var editor = new BlobEditorViewModel(_dialogs, Columns[column], row[column], canEdit);
        if (_dialogs.ShowBlobEditor(editor) && canEdit && editor.IsChanged)
        {
            RecordUndoSnapshot();
            row[column] = editor.Value;
        }
    }

    public bool CanSetNull(TableRow row, int column) =>
        IsEditable && !row.IsDeleted && column >= 0 && column < Columns.Count && Columns[column].Kind != ResultColumnKind.Unknown;

    public void SetNull(TableRow row, int column)
    {
        if (CanSetNull(row, column))
        {
            RecordUndoSnapshot();
            row[column] = null;
        }
    }

    // Stages a new, blank row at the end of the grid and returns it.
    public TableRow AddRow()
    {
        RecordUndoSnapshot();
        var row = new TableRow(new object?[Columns.Count], isNew: true);
        Track(row);
        Rows.Add(row);
        UpdatePendingChanges();
        return row;
    }

    private bool CanDuplicateRow() => CanEdit() && SelectedRow is not null;

    [RelayCommand(CanExecute = nameof(CanDuplicateRow))]
    private void DuplicateRow()
    {
        if (!CanDuplicateRow() || SelectedRow is not { } source)
            return;
        RecordUndoSnapshot();
        var copy = new TableRow(source.CloneValues(), isNew: true);
        Track(copy);
        Rows.Add(copy);
        UpdatePendingChanges();
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void PasteTsv()
    {
        if (!System.Windows.Clipboard.ContainsText())
            return;
        PasteTsvRows(System.Windows.Clipboard.GetText());
    }

    public int PasteTsvRows(string tsv)
    {
        if (!CanEdit() || string.IsNullOrWhiteSpace(tsv) || Columns.Count == 0)
            return 0;

        var lines = tsv.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var staged = new List<object?[]>();
        foreach (var rawLine in lines)
        {
            if (rawLine.Length == 0)
                continue;
            var fields = rawLine.Split('\t');
            var values = new object?[Columns.Count];
            for (var i = 0; i < Math.Min(fields.Length, Columns.Count); i++)
            {
                var cell = fields[i];
                if (string.Equals(cell, "NULL", StringComparison.OrdinalIgnoreCase) || cell.Length == 0)
                    values[i] = null;
                else
                    values[i] = cell;
            }
            staged.Add(values);
        }

        if (staged.Count == 0)
            return 0;

        RecordUndoSnapshot();
        foreach (var values in staged)
        {
            var row = new TableRow(values, isNew: true);
            Track(row);
            Rows.Add(row);
        }
        UpdatePendingChanges();
        return staged.Count;
    }

    [RelayCommand(CanExecute = nameof(CanReload))]
    private Task RefreshAsync() => LoadPageAsync(reset: true);

    [RelayCommand(CanExecute = nameof(CanReload))]
    private Task ApplyFilterAsync()
    {
        AppliedFilter = Filter.Trim();
        return LoadPageAsync(reset: true);
    }

    [RelayCommand(CanExecute = nameof(CanLoadMore))]
    private Task LoadMoreAsync() => LoadPageAsync(reset: false);

    private bool CanExportCsv() => !IsLoading && Columns.Count > 0;

    [RelayCommand(CanExecute = nameof(CanExportCsv), IncludeCancelCommand = true)]
    private async Task ExportCsvAsync(CancellationToken token)
    {
        var path = _dialogs.PickFileToSave(Strings.Csv_Export, "table-data.csv", Strings.Csv_FileFilter);
        if (path is null)
            return;

        var select = TableQuery.BuildSelect(Table, AppliedFilter, SortColumn, SortDescending, PrimaryKey, ObjectType == DatabaseObjectType.Table);
        IsLoading = true;
        ErrorMessage = null;
        try
        {
            await Task.Run(async () =>
            {
                using var attachment = await Connection.Session.OpenAnotherAsync(token);
                using var snapshot = await attachment.BeginReadOnlySnapshotAsync(token);
                using var cursor = await snapshot.OpenQueryAsync(select, 1000, token);
                await ScriptOutput.SaveCsvAsync(path, writer => ScriptOutput.WriteAsync(writer, cursor, token), token);
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is CoreException or IOException or UnauthorizedAccessException)
        {
            ErrorMessage = string.Format(CultureInfo.CurrentCulture, Strings.Csv_ExportFailed, ex.Message);
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExportCsv))]
    private async Task ExportDataAsync()
    {
        var path = _dialogs.PickFileToSave(
            Strings.ExportFormat_Title,
            $"{Table}.json",
            Strings.ExportFormat_Filter);
        if (path is null)
            return;

        var select = TableQuery.BuildSelect(Table, AppliedFilter, SortColumn, SortDescending, PrimaryKey, ObjectType == DatabaseObjectType.Table);
        var cols = Columns;
        IsLoading = true;
        ErrorMessage = null;
        try
        {
            await Task.Run(async () =>
            {
                using var attachment = await Connection.Session.OpenAnotherAsync();
                using var snapshot = await attachment.BeginReadOnlySnapshotAsync();
                using var cursor = await snapshot.OpenQueryAsync(select, 1000);
                var allRows = new List<object?[]>(cursor.First.Rows);
                while (!cursor.IsFinished)
                {
                    var next = await cursor.FetchAsync(1000);
                    if (next.Count == 0)
                        break;
                    allRows.AddRange(next);
                }

                await using var stream = File.Create(path);
                var ext = Path.GetExtension(path);
                if (string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase))
                {
                    DataFormats.WriteXlsx(stream, Table, cols, allRows);
                }
                else if (string.Equals(ext, ".sql", StringComparison.OrdinalIgnoreCase))
                {
                    await using var writer = new StreamWriter(stream, Encoding.UTF8);
                    DataFormats.WriteSqlScript(writer, Table, cols, allRows, updateOrInsert: false);
                }
                else
                {
                    DataFormats.WriteJson(stream, cols, allRows);
                }
            });
        }
        catch (Exception ex) when (ex is CoreException or IOException or UnauthorizedAccessException)
        {
            ErrorMessage = string.Format(CultureInfo.CurrentCulture, Strings.Csv_ExportFailed, ex.Message);
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanImportCsv))]
    private async Task ImportJsonAsync()
    {
        var path = _dialogs.PickFileToOpen(Strings.ImportJson_Title, Strings.ImportJson_Filter);
        if (path is null)
            return;
        if (Connection.IsProduction && !_dialogs.Confirm(Strings.SqlEditor_ProductionTitle,
            string.Format(CultureInfo.CurrentCulture, Strings.CsvImport_Production, Path.GetFileName(path), Title)))
            return;

        IsLoading = true;
        ErrorMessage = null;
        try
        {
            var json = await File.ReadAllTextAsync(path);
            var parsed = DataFormats.ReadJson(json);
            if (parsed.Columns.Count > 0 && parsed.Rows.Count > 0)
            {
                var quotedTable = Ddl.Quote(Table);
                var colList = string.Join(", ", parsed.Columns.Select(Ddl.Quote));
                var placeholders = string.Join(", ", Enumerable.Repeat("?", parsed.Columns.Count));
                var sql = $"insert into {quotedTable} ({colList}) values ({placeholders})";
                using var tx = await Connection.Session.BeginTransactionAsync();
                foreach (var row in parsed.Rows)
                    await tx.ExecuteAsync(sql, parameters: row);
                await tx.CommitAsync();
            }
            await LoadPageAsync(reset: true);
        }
        catch (Exception ex) when (ex is CoreException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    private bool CanImportCsv() => ObjectType == DatabaseObjectType.Table && CanReload() && Columns.Count > 0 && !Connection.IsReadOnly;

    [RelayCommand(CanExecute = nameof(CanImportCsv), IncludeCancelCommand = true)]
    private async Task ImportCsvAsync(CancellationToken token)
    {
        var path = _dialogs.PickFileToOpen(Strings.CsvImport_Title, Strings.Csv_FileFilter);
        if (path is null)
            return;
        if (Connection.IsProduction && !_dialogs.Confirm(Strings.SqlEditor_ProductionTitle,
            string.Format(CultureInfo.CurrentCulture, Strings.CsvImport_Production, Path.GetFileName(path), Title)))
            return;

        var columns = Columns;
        IsLoading = true;
        ErrorMessage = null;
        ImportStatus = Strings.CsvImport_Importing;
        long imported;
        try
        {
            imported = await Task.Run(() => TableDataImport.AppendCsvAsync(Connection.Session, Table, columns, path, token), token);
            ImportStatus = string.Format(CultureInfo.CurrentCulture, Strings.CsvImport_Imported, imported);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            ImportStatus = null;
            return;
        }
        catch (Exception ex) when (ex is CoreException or IOException or UnauthorizedAccessException or FormatException or DecoderFallbackException)
        {
            ImportStatus = null;
            ErrorMessage = ex.Message;
            return;
        }
        finally
        {
            IsLoading = false;
        }

        if (imported > 0)
            await LoadPageAsync(reset: true);
    }

    public Task StopAsync()
    {
        Dispose();
        return Task.WhenAll(ExportCsvCommand.ExecutionTask ?? Task.CompletedTask,
            ImportCsvCommand.ExecutionTask ?? Task.CompletedTask);
    }

    public void Dispose()
    {
        PersistLayout();
        Connection.SchemaChanged -= OnSchemaChanged;
        ExportCsvCommand.Cancel();
        ImportCsvCommand.Cancel();
    }

    private void OnSchemaChanged(object? sender, DatabaseObjectType? type)
    {
        if (type is null or DatabaseObjectType.Table)
            _keysLoaded = false;
    }

    // Sorts by a column: ascending first, descending when clicked again.
    [RelayCommand(CanExecute = nameof(CanSort))]
    private Task SortByAsync(string column)
    {
        SortDescending = SortColumn == column && !SortDescending;
        SortColumn = column;
        return LoadPageAsync(reset: true);
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void AddNewRow() => AddRow();

    // Stages the given rows for deletion, or un-stages them if they already are. Rows added in
    // the grid and never committed are simply removed.
    [RelayCommand(CanExecute = nameof(CanDeleteRows))]
    private void DeleteRows(IList? rows)
    {
        var list = rows?.OfType<TableRow>().ToList() ?? [];
        if (list.Count == 0)
            return;
        RecordUndoSnapshot();
        foreach (var row in list)
        {
            if (row.IsNew)
                Rows.Remove(row);
            else
                row.ToggleDeleted();
        }

        UpdatePendingChanges();
    }

    // Sends every staged change in one transaction: all of them are saved, or none are.
    [RelayCommand(CanExecute = nameof(CanCommitOrRollback))]
    private async Task CommitAsync()
    {
        if (Connection.IsProduction && !_dialogs.Confirm(Strings.SqlEditor_ProductionTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.TableData_ProductionCommit, PendingChanges, Title)))
            return;

        var columns = Columns.Select(c => c.Name).ToList();
        var key = PrimaryKey.Select(name => columns.IndexOf(name)).ToList();
        var dirty = Rows.Where(r => r.IsDirty).ToList();

        // Deletes first, so a new row may reuse a key that one of them frees.
        var statements = dirty.Where(r => r.IsDeleted).Select(r => TableEdit.Delete(Table, columns, key, r))
            .Concat(dirty.Where(r => !r.IsDeleted && !r.IsNew).Select(r => TableEdit.Update(Table, columns, key, r)))
            .Concat(dirty.Where(r => r.IsNew).Select(r => TableEdit.Insert(Table, columns, r)))
            .ToList();

        IsLoading = true;
        ErrorMessage = null;
        try
        {
            // Disposing without committing rolls back, so a failure leaves the database untouched.
            using var transaction = await Connection.Session.BeginTransactionAsync();
            foreach (var statement in statements)
            {
                var result = await transaction.ExecuteAsync(statement.Sql, statement.Parameters);
                if (statement.TargetsOneRow && result.RowsAffected is { } rows && rows != 1)
                {
                    // Returning disposes the transaction, which rolls everything back; the staged edits stay.
                    ErrorMessage = Strings.TableData_RowChangedElsewhere;
                    return;
                }
            }
            await transaction.CommitAsync();
        }
        catch (CoreException ex)
        {
            // E.g. a NOT NULL column left empty: keep every staged edit so it can be fixed.
            ErrorMessage = ex.Message;
            return;
        }
        finally
        {
            IsLoading = false;
        }

        // Reload so the grid shows what the database now holds (generated IDs, defaults, triggers).
        await LoadPageAsync(reset: true);
    }

    // Discards every staged change.
    [RelayCommand(CanExecute = nameof(CanCommitOrRollback))]
    private void Rollback()
    {
        foreach (var row in Rows.Where(r => r.IsNew).ToList())
            Rows.Remove(row);
        foreach (var row in Rows)
            row.Reset();

        ErrorMessage = null;
        UpdatePendingChanges();
    }

    // Reloading replaces the rows, which would silently drop staged edits.
    private bool CanReload() => !IsLoading && !HasChanges;

    private bool CanSort(string column) => CanReload();

    private bool CanLoadMore() => !IsLoading && HasMoreRows;

    private bool CanEdit() => !IsLoading && IsEditable;

    private bool CanDeleteRows(IList? rows) => CanEdit();

    private bool CanCommitOrRollback() => !IsLoading && HasChanges;

    private async Task LoadPageAsync(bool reset)
    {
        IsLoading = true;
        ErrorMessage = null;
        try
        {
            if (!_keysLoaded)
            {
                ForeignKeyColumns = await Connection.Session.GetForeignKeyColumnsAsync(Table);
                PrimaryKey = await Connection.Session.GetPrimaryKeyColumnsAsync(Table);
                try
                {
                    var outline = await Connection.Schema.GetAsync();
                    _outgoingForeignKeys = outline.ForeignKeys
                        .Where(fk => string.Equals(fk.Table, Table, StringComparison.Ordinal))
                        .ToList();
                    _incomingForeignKeys = outline.ForeignKeys
                        .Where(fk => string.Equals(fk.ReferencedTable, Table, StringComparison.Ordinal))
                        .ToList();
                }
                catch (CoreException)
                {
                    _outgoingForeignKeys = [];
                    _incomingForeignKeys = [];
                }
                _keysLoaded = true;
            }

            var pageSize = Math.Clamp(RowsPerPage, AppSettings.MinTablePageSize, AppSettings.MaxTablePageSize);
            var skip = reset ? 0 : Rows.Count(r => !r.IsNew);
            var sql = TableQuery.Build(Table, AppliedFilter, SortColumn, SortDescending, skip, pageSize, PrimaryKey, ObjectType == DatabaseObjectType.Table);
            var clock = Stopwatch.StartNew();
            var result = await Connection.Session.ExecuteAsync(sql, maxRows: pageSize);
            _lastElapsed = clock.Elapsed;

            if (reset)
            {
                Rows.Clear();
                SelectionAggregatesText = null;
                // Keep the grid's columns (and their widths) unless the table itself changed.
                if (!Columns.Select(c => c.Name).SequenceEqual(result.Columns.Select(c => c.Name)))
                {
                    LoadLayout(result.Columns);
                    Columns = result.Columns;
                }
                IsEditable = CanTargetRows();
            }

            // Loaded rows go before any new ones still being staged, keeping those at the end.
            var insertAt = Rows.Count(r => !r.IsNew);
            foreach (var values in result.Rows)
            {
                var row = new TableRow(values, isNew: false);
                Track(row);
                Rows.Insert(insertAt++, row);
            }

            HasMoreRows = result.Truncated;
            UpdatePendingChanges();
            if (IsFindOpen)
                RefreshFindMatches(revealFirst: false);
        }
        catch (CoreException ex)
        {
            // E.g. a typo in the filter: show it above the grid and keep the old rows.
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(StatusQueryText));
        }
    }

    // Every key column must be in the result, with values that can be sent back as parameters.
    private bool CanTargetRows() =>
        !Connection.IsReadOnly
        && PrimaryKey.Count > 0 && PrimaryKey.All(name =>
            Columns.FirstOrDefault(c => c.Name == name) is { Kind: not ResultColumnKind.Unknown });

    private void Track(TableRow row) => row.PropertyChanged += OnRowPropertyChanged;

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TableRow.IsDirty))
            UpdatePendingChanges();
    }

    private void UpdatePendingChanges()
    {
        PendingChanges = Rows.Count(r => r.IsDirty);
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(FormRecordPositionText));
        PreviousRecordCommand.NotifyCanExecuteChanged();
        NextRecordCommand.NotifyCanExecuteChanged();
    }
}

public sealed partial class ColumnChoice : ObservableObject
{
    public ColumnChoice(string name, bool isVisible)
    {
        Name = name;
        IsVisible = isVisible;
    }

    public string Name { get; }

    [ObservableProperty]
    public partial bool IsVisible { get; set; }
}

public sealed partial class RecordFormField : ObservableObject
{
    private readonly Func<int, string, string?> _applyValue;
    private readonly Action<int> _setNull;
    private bool _suppressSync;

    public RecordFormField(
        int columnIndex,
        string columnName,
        string typeName,
        bool isPrimaryKey,
        bool isForeignKey,
        bool isEditable,
        bool isNull,
        string valueText,
        Func<int, string, string?> applyValue,
        Action<int> setNull)
    {
        ColumnIndex = columnIndex;
        ColumnName = columnName;
        TypeName = typeName;
        IsPrimaryKey = isPrimaryKey;
        IsForeignKey = isForeignKey;
        IsEditable = isEditable;
        _applyValue = applyValue;
        _setNull = setNull;
        _suppressSync = true;
        IsNull = isNull;
        ValueText = valueText;
        _suppressSync = false;
    }

    public int ColumnIndex { get; }
    public string ColumnName { get; }
    public string TypeName { get; }
    public bool IsPrimaryKey { get; }
    public bool IsForeignKey { get; }
    public bool IsEditable { get; }

    [ObservableProperty]
    public partial bool IsNull { get; set; }

    [ObservableProperty]
    public partial string ValueText { get; set; }

    [ObservableProperty]
    public partial string? ErrorText { get; set; }

    partial void OnValueTextChanged(string value)
    {
        if (_suppressSync || !IsEditable)
            return;

        ErrorText = _applyValue(ColumnIndex, value);
        if (ErrorText is null)
            IsNull = string.IsNullOrEmpty(value);
    }

    [RelayCommand(CanExecute = nameof(IsEditable))]
    private void SetNull() => _setNull(ColumnIndex);

    internal void SyncFromRow(object? raw)
    {
        _suppressSync = true;
        try
        {
            IsNull = raw is null;
            ValueText = raw is null ? string.Empty : ValueFormatter.Format(raw);
            ErrorText = null;
        }
        finally
        {
            _suppressSync = false;
        }
    }
}
