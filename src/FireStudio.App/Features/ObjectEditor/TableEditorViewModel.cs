using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.ObjectEditor;

// Creates a table, or changes it: adds, changes, moves and drops its columns, and changes its
// primary key, its CHECK, UNIQUE and FOREIGN KEY constraints and the descriptions. Each column and
// constraint is a row of the form; the statements compare the rows with what was loaded.
public sealed partial class TableEditorViewModel : ObjectEditorViewModel
{
    private TableDefinition? _loaded;

    // Existing columns removed from the form, dropped on Apply.
    private readonly List<string> _dropped = [];

    // Existing constraints removed from the form, dropped on Apply.
    private readonly List<TableConstraintRow> _droppedConstraints = [];

    // The primary key's columns in key order: as loaded, then in the order they were ticked.
    private readonly List<TableColumnRow> _key = [];
    private List<TableColumnRow> _loadedKey = [];

    public TableEditorViewModel(ActiveConnection connection, string databaseName, string? name)
        : base(connection, databaseName, DatabaseObjectType.Table, name)
    {
    }

    public ObservableCollection<TableColumnRow> Columns { get; } = [];

    public ObservableCollection<CheckConstraintRow> Checks { get; } = [];

    public ObservableCollection<UniqueConstraintRow> UniqueKeys { get; } = [];

    public ObservableCollection<ForeignKeyRow> ForeignKeys { get; } = [];

    // The tables a foreign key can reference.
    public ObservableCollection<string> Tables { get; } = [];

    // What ON UPDATE and ON DELETE can do, for the foreign key dropdowns.
    public static IReadOnlyList<ReferentialAction> ReferentialActions { get; } =
    [
        new(ReferentialAction.NoAction, Strings.Table_ActionNoAction),
        new("CASCADE", Strings.Table_ActionCascade),
        new("SET NULL", Strings.Table_ActionSetNull),
        new("SET DEFAULT", Strings.Table_ActionSetDefault),
    ];

    // The name typed for a new table (ignored once it exists: tables cannot be renamed).
    [ObservableProperty]
    public partial string NewName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Description { get; set; } = string.Empty;

    // The column whose details (description, collation, position) show under the list.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedColumn))]
    [NotifyCanExecuteChangedFor(nameof(MoveColumnUpCommand), nameof(MoveColumnDownCommand))]
    public partial TableColumnRow? SelectedColumn { get; set; }

    public bool HasSelectedColumn => SelectedColumn is not null;

    partial void OnNewNameChanged(string value) => FormChanged();

    partial void OnDescriptionChanged(string value) => FormChanged();

    partial void OnSelectedColumnChanged(TableColumnRow? oldValue, TableColumnRow? newValue)
    {
        if (oldValue is not null)
            oldValue.IsSelected = false;
        if (newValue is not null)
            newValue.IsSelected = true;
    }

    protected override string NewObjectName => Ddl.StoredName(NewName);

    // The table's name in statements: as stored, or as typed for a new one.
    private string TableName => Name ?? NewObjectName;

    [RelayCommand]
    private void AddColumn()
    {
        var row = new TableColumnRow(this, original: null);
        Add(row);
        SelectedColumn = row;
    }

    [RelayCommand]
    private void RemoveColumn(TableColumnRow? row)
    {
        if (row is null)
            return;
        var index = Columns.IndexOf(row);
        if (index < 0)
            return;
        Columns.RemoveAt(index);
        if (row.Original is { } original)
            _dropped.Add(original.Name);
        _key.Remove(row);
        if (SelectedColumn == row)
            SelectedColumn = Columns.Count == 0 ? null : Columns[Math.Min(index, Columns.Count - 1)];
        MoveColumnUpCommand.NotifyCanExecuteChanged();
        MoveColumnDownCommand.NotifyCanExecuteChanged();
        FormChanged();
    }

    [RelayCommand(CanExecute = nameof(CanMoveColumnUp))]
    private void MoveColumnUp() => MoveSelectedColumn(-1);

    private bool CanMoveColumnUp() => SelectedColumn is { } row && Columns.IndexOf(row) > 0;

    [RelayCommand(CanExecute = nameof(CanMoveColumnDown))]
    private void MoveColumnDown() => MoveSelectedColumn(1);

    private bool CanMoveColumnDown() => SelectedColumn is { } row && Columns.IndexOf(row) is var index && index >= 0 && index < Columns.Count - 1;

    private void MoveSelectedColumn(int offset)
    {
        if (SelectedColumn is not { } row)
            return;
        var index = Columns.IndexOf(row);
        Columns.Move(index, index + offset);
        MoveColumnUpCommand.NotifyCanExecuteChanged();
        MoveColumnDownCommand.NotifyCanExecuteChanged();
        FormChanged();
    }

    [RelayCommand]
    private void AddCheck() => AddConstraint(Checks, new CheckConstraintRow(this, original: null));

    [RelayCommand]
    private void AddUniqueKey() => AddConstraint(UniqueKeys, new UniqueConstraintRow(this, original: null));

    [RelayCommand]
    private void AddForeignKey() => AddConstraint(ForeignKeys, new ForeignKeyRow(this, original: null));

    private void AddConstraint<T>(ObservableCollection<T> list, T row) where T : TableConstraintRow
    {
        list.Add(row);
        FormChanged();
    }

    [RelayCommand]
    private void RemoveConstraint(TableConstraintRow? row)
    {
        var removed = row switch
        {
            CheckConstraintRow check => Checks.Remove(check),
            UniqueConstraintRow unique => UniqueKeys.Remove(unique),
            ForeignKeyRow foreign => ForeignKeys.Remove(foreign),
            _ => false,
        };
        if (!removed)
            return;
        if (row!.OriginalName is not null)
            _droppedConstraints.Add(row);
        FormChanged();
    }

    protected override async Task LoadAsync(IDatabaseSession session, string name)
    {
        _loaded = await session.DescribeTableAsync(name);
        Clear();
        await LoadTablesAsync(session);
        foreach (var column in _loaded.Columns)
            Add(new TableColumnRow(this, column));
        _key.AddRange(_loaded.PrimaryKey.Select(key => Columns.First(row => row.Original!.Name == key)));
        foreach (var row in _key)
            row.SetPrimaryKeyQuietly();
        _loadedKey = [.. _key];

        foreach (var check in _loaded.Checks ?? [])
            Checks.Add(new CheckConstraintRow(this, check));
        foreach (var unique in _loaded.UniqueKeys ?? [])
            UniqueKeys.Add(new UniqueConstraintRow(this, unique));
        foreach (var foreign in _loaded.ForeignKeys ?? [])
        {
            // The dropdown can only show a table it lists.
            if (!Tables.Contains(foreign.ReferencedTable))
                Tables.Add(foreign.ReferencedTable);
            ForeignKeys.Add(new ForeignKeyRow(this, foreign));
        }

        Description = _loaded.Description ?? string.Empty;
        SelectedColumn = Columns.FirstOrDefault();
    }

    protected override void ResetForNew()
    {
        Clear();
        _loadedKey = [];
        NewName = string.Empty;
        Description = string.Empty;
        AddColumn();
    }

    protected override Task PrepareNewAsync(IDatabaseSession session) => LoadTablesAsync(session);

    private async Task LoadTablesAsync(IDatabaseSession session)
    {
        var tables = await session.ListObjectsAsync(DatabaseObjectType.Table);
        Tables.Clear();
        foreach (var table in tables)
            Tables.Add(table.Name);
    }

    private void Clear()
    {
        SelectedColumn = null;
        Columns.Clear();
        Checks.Clear();
        UniqueKeys.Clear();
        ForeignKeys.Clear();
        _dropped.Clear();
        _droppedConstraints.Clear();
        _key.Clear();
    }

    private void Add(TableColumnRow row)
    {
        Columns.Add(row);
        MoveColumnUpCommand.NotifyCanExecuteChanged();
        MoveColumnDownCommand.NotifyCanExecuteChanged();
        FormChanged();
    }

    // Called by a row when one of its fields changes.
    internal void RowChanged(TableColumnRow row, bool keyChanged)
    {
        if (keyChanged)
        {
            _key.Remove(row);
            if (row.IsPrimaryKey)
                _key.Add(row);
        }
        FormChanged();
    }

    // Called by a constraint row when one of its fields changes.
    internal void ConstraintChanged() => FormChanged();

    // Rows still without a name are not part of the table yet.
    private IEnumerable<TableColumnRow> NamedColumns => Columns.Where(row => !string.IsNullOrWhiteSpace(row.Name));

    private string PrimaryKeyClause =>
        $"primary key ({string.Join(", ", _key.Where(row => !string.IsNullOrWhiteSpace(row.Name)).Select(row => Ddl.Quote(row.StoredName)))})";

    // Every constraint row in the order they are added: checks, unique keys, then foreign keys
    // (which may need a unique key added before them).
    private IEnumerable<TableConstraintRow> Constraints =>
        Checks.Cast<TableConstraintRow>().Concat(UniqueKeys).Concat(ForeignKeys);

    protected override IReadOnlyList<string> BuildStatements()
    {
        var statements = new List<string>();
        if (IsNew)
        {
            var columns = NamedColumns.ToList();
            if (string.IsNullOrWhiteSpace(NewName) || columns.Count == 0)
                return statements;

            var name = NewObjectName;
            var parts = columns.Select(row => row.Definition).ToList();
            if (_key.Any(row => !string.IsNullOrWhiteSpace(row.Name)))
                parts.Add(PrimaryKeyClause);
            parts.AddRange(Constraints.Select(row => row.Definition).OfType<string>());
            var indent = Environment.NewLine + "    ";
            statements.Add($"create table {Ddl.Quote(name)} ({indent}{string.Join("," + indent, parts)}{Environment.NewLine})");
            if (!string.IsNullOrWhiteSpace(Description))
                statements.Add(Ddl.Comment("table", name, Description));
            statements.AddRange(columns.Where(row => !string.IsNullOrWhiteSpace(row.Description))
                .Select(row => Ddl.ColumnComment(name, row.StoredName, row.Description)));
            return statements;
        }

        if (_loaded is null || Name is not { } existing)
            return statements;

        var table = $"alter table {Ddl.Quote(existing)}";
        var keyChanged = !_key.SequenceEqual(_loadedKey);

        // Constraints that change are dropped and added again, as Firebird cannot alter them. They
        // go first, so the columns they use can be dropped or changed: foreign keys before the
        // unique keys they may rely on. The new ones come last, once their columns exist.
        var changed = Constraints.Where(row => row.IsChanged).ToList();
        var drops = _droppedConstraints.Concat(changed.Where(row => row.OriginalName is not null))
            .OrderBy(row => row is ForeignKeyRow ? 0 : 1);
        statements.AddRange(drops.Select(row => $"{table} drop constraint {Ddl.Quote(row.OriginalName!)}"));

        // The old key goes first, so its columns can be dropped or changed; the new one comes last,
        // once its columns exist.
        if (keyChanged && !string.IsNullOrEmpty(_loaded.PrimaryKeyName))
            statements.Add($"{table} drop constraint {Ddl.Quote(_loaded.PrimaryKeyName)}");
        statements.AddRange(_dropped.Select(column => $"{table} drop {Ddl.Quote(column)}"));

        foreach (var row in Columns)
        {
            if (row.Original is { } original)
                statements.AddRange(row.Changes(table, original));
            else if (!string.IsNullOrWhiteSpace(row.Name))
                statements.Add($"{table} add {row.Definition}");
        }

        statements.AddRange(PositionChanges(table));

        if (keyChanged && _key.Count > 0)
            statements.Add($"{table} add {PrimaryKeyClause}");
        statements.AddRange(changed.Select(row => $"{table} add {row.Definition}"));

        if (Description != (_loaded.Description ?? string.Empty))
            statements.Add(Ddl.Comment("table", existing, Description));
        foreach (var row in NamedColumns)
        {
            var loaded = row.Original?.Description ?? string.Empty;
            if (row.Description != loaded && (row.Original is not null || !string.IsNullOrWhiteSpace(row.Description)))
                statements.Add(Ddl.ColumnComment(existing, row.StoredName, row.Description));
        }
        return statements;
    }

    // ALTER COLUMN ... POSITION for the columns not where the form has them. After the drops and
    // adds, the table holds its remaining columns in their old order with the new ones at the end;
    // each statement moves one column to its place (positions count from 1), as Firebird does.
    private IEnumerable<string> PositionChanges(string table)
    {
        var wanted = Columns.Where(row => row.Original is not null || !string.IsNullOrWhiteSpace(row.Name)).ToList();
        var current = _loaded!.Columns
            .Select(column => wanted.FirstOrDefault(row => row.Original == column))
            .OfType<TableColumnRow>()
            .Concat(wanted.Where(row => row.Original is null))
            .ToList();

        for (var i = 0; i < wanted.Count; i++)
        {
            if (current[i] == wanted[i])
                continue;
            current.Remove(wanted[i]);
            current.Insert(i, wanted[i]);
            yield return $"{table} alter column {Ddl.Quote(wanted[i].StoredName)} position {(i + 1).ToString(CultureInfo.InvariantCulture)}";
        }
    }
}

// What a foreign key does ON UPDATE or ON DELETE: the SQL words and how the dropdown names them.
public sealed record ReferentialAction(string Sql, string Label)
{
    public const string NoAction = "NO ACTION";
}

// One column in the table form: a new one (Original null) or an existing one as edited.
public sealed partial class TableColumnRow : ObservableObject
{
    private readonly TableEditorViewModel _owner;
    private bool _quiet;

    public TableColumnRow(TableEditorViewModel owner, ColumnDefinition? original)
    {
        _owner = owner;
        Original = original;
        if (original is null)
            return;

        _quiet = true;
        Name = Ddl.TypedName(original.Name);
        DataType = OriginalType;
        DefaultValue = original.DefaultValue ?? string.Empty;
        NotNull = original.NotNull;
        Collation = original.Collation ?? string.Empty;
        Description = original.Description ?? string.Empty;
        _quiet = false;
    }

    public ColumnDefinition? Original { get; }

    // Computed and identity columns keep their type, default and NOT NULL here.
    public bool IsFixed => Original is { } original && (!string.IsNullOrEmpty(original.ComputedBy) || original.Identity);

    // What a fixed column is, shown in place of its default.
    public string? FixedNote => Original switch
    {
        { ComputedBy: { Length: > 0 } computed } => string.Format(CultureInfo.CurrentCulture, Strings.Table_Computed, computed),
        { Identity: true } => Strings.Table_Identity,
        _ => null,
    };

    // Firebird sets a column's collation when the column is added and cannot change it afterwards.
    public bool CanEditCollation => Original is null;

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    // A type or a domain name, as written in SQL.
    [ObservableProperty]
    public partial string DataType { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DefaultValue { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool NotNull { get; set; }

    [ObservableProperty]
    public partial bool IsPrimaryKey { get; set; }

    // COLLATE for a text column; empty for the character set's default.
    [ObservableProperty]
    public partial string Collation { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Description { get; set; } = string.Empty;

    // Whether its details show under the list (set by the editor's SelectedColumn).
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    internal string StoredName => Ddl.StoredName(Name);

    // A column of the primary key must be NOT NULL.
    partial void OnIsPrimaryKeyChanged(bool value)
    {
        if (_quiet)
            return;
        if (value)
            NotNull = true;
        _owner.RowChanged(this, keyChanged: true);
    }

    partial void OnNameChanged(string value) => Changed();

    partial void OnDataTypeChanged(string value) => Changed();

    partial void OnDefaultValueChanged(string value) => Changed();

    partial void OnNotNullChanged(bool value) => Changed();

    partial void OnCollationChanged(string value) => Changed();

    partial void OnDescriptionChanged(string value) => Changed();

    private void Changed()
    {
        if (!_quiet)
            _owner.RowChanged(this, keyChanged: false);
    }

    // Marks a loaded key column without counting it as a change.
    internal void SetPrimaryKeyQuietly()
    {
        _quiet = true;
        IsPrimaryKey = true;
        _quiet = false;
    }

    private string OriginalType => Original is { Domain: { Length: > 0 } domain } ? Ddl.TypedName(domain) : Original?.DataType ?? string.Empty;

    // The column as written in CREATE TABLE or ALTER TABLE ADD: name type [default] [not null]
    // [collate].
    internal string Definition
    {
        get
        {
            var text = $"{Ddl.Quote(StoredName)} {DataType.Trim()}";
            if (DefaultValue.Trim() is { Length: > 0 } value)
                text += $" default {value}";
            if (NotNull)
                text += " not null";
            if (Collation.Trim() is { Length: > 0 } collation)
                text += $" collate {collation}";
            return text;
        }
    }

    // The ALTER TABLE statements that turn the loaded column into this row: the rename first, so
    // the rest use the new name. Its position and description are the editor's.
    internal IEnumerable<string> Changes(string table, ColumnDefinition original)
    {
        var name = StoredName;
        if (name != original.Name)
            yield return $"{table} alter column {Ddl.Quote(original.Name)} to {Ddl.Quote(name)}";
        if (IsFixed)
            yield break;

        var column = $"{table} alter column {Ddl.Quote(name)}";
        if (DataType.Trim() is { Length: > 0 } type && type != OriginalType)
            yield return $"{column} type {type}";
        var value = DefaultValue.Trim();
        if (value != (original.DefaultValue ?? string.Empty))
            yield return value.Length == 0 ? $"{column} drop default" : $"{column} set default {value}";
        if (NotNull != original.NotNull)
            yield return $"{column} {(NotNull ? "set" : "drop")} not null";
    }
}
