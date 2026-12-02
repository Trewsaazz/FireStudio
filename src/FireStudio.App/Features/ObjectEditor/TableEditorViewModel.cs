using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.ObjectEditor;

// Creates a table, or adds, changes and drops its columns and changes its primary key and
// description. Each column is a row of the form; the statements compare the rows with what was
// loaded.
public sealed partial class TableEditorViewModel : ObjectEditorViewModel
{
    private TableDefinition? _loaded;

    // Existing columns removed from the form, dropped on Apply.
    private readonly List<string> _dropped = [];

    // The primary key's columns in key order: as loaded, then in the order they were ticked.
    private readonly List<TableColumnRow> _key = [];
    private List<TableColumnRow> _loadedKey = [];

    public TableEditorViewModel(ActiveConnection connection, string databaseName, string? name)
        : base(connection, databaseName, DatabaseObjectType.Table, name)
    {
    }

    public ObservableCollection<TableColumnRow> Columns { get; } = [];

    // The name typed for a new table (ignored once it exists: tables cannot be renamed).
    [ObservableProperty]
    public partial string NewName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Description { get; set; } = string.Empty;

    partial void OnNewNameChanged(string value) => FormChanged();

    partial void OnDescriptionChanged(string value) => FormChanged();

    protected override string NewObjectName => Ddl.StoredName(NewName);

    [RelayCommand]
    private void AddColumn() => Add(new TableColumnRow(this, original: null));

    [RelayCommand]
    private void RemoveColumn(TableColumnRow? row)
    {
        if (row is null || !Columns.Remove(row))
            return;
        if (row.Original is { } original)
            _dropped.Add(original.Name);
        _key.Remove(row);
        FormChanged();
    }

    protected override async Task LoadAsync(IDatabaseSession session, string name)
    {
        _loaded = await session.DescribeTableAsync(name);
        Clear();
        foreach (var column in _loaded.Columns)
            Add(new TableColumnRow(this, column));
        _key.AddRange(_loaded.PrimaryKey.Select(key => Columns.First(row => row.Original!.Name == key)));
        foreach (var row in _key)
            row.SetPrimaryKeyQuietly();
        _loadedKey = [.. _key];
        Description = _loaded.Description ?? string.Empty;
    }

    protected override void ResetForNew()
    {
        Clear();
        _loadedKey = [];
        NewName = string.Empty;
        Description = string.Empty;
        Add(new TableColumnRow(this, original: null));
    }

    private void Clear()
    {
        Columns.Clear();
        _dropped.Clear();
        _key.Clear();
    }

    private void Add(TableColumnRow row)
    {
        Columns.Add(row);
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

    // Rows still without a name are not part of the table yet.
    private IEnumerable<TableColumnRow> NamedColumns => Columns.Where(row => !string.IsNullOrWhiteSpace(row.Name));

    private string PrimaryKeyClause =>
        $"primary key ({string.Join(", ", _key.Where(row => !string.IsNullOrWhiteSpace(row.Name)).Select(row => Ddl.Quote(row.StoredName)))})";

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
            var indent = Environment.NewLine + "    ";
            statements.Add($"create table {Ddl.Quote(name)} ({indent}{string.Join("," + indent, parts)}{Environment.NewLine})");
            if (!string.IsNullOrWhiteSpace(Description))
                statements.Add(Ddl.Comment("table", name, Description));
            return statements;
        }

        if (_loaded is null || Name is not { } existing)
            return statements;

        var table = $"alter table {Ddl.Quote(existing)}";
        var keyChanged = !_key.SequenceEqual(_loadedKey);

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

        if (keyChanged && _key.Count > 0)
            statements.Add($"{table} add {PrimaryKeyClause}");
        if (Description != (_loaded.Description ?? string.Empty))
            statements.Add(Ddl.Comment("table", existing, Description));
        return statements;
    }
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

    // The column as written in CREATE TABLE or ALTER TABLE ADD: name type [default] [not null].
    internal string Definition
    {
        get
        {
            var text = $"{Ddl.Quote(StoredName)} {DataType.Trim()}";
            if (DefaultValue.Trim() is { Length: > 0 } value)
                text += $" default {value}";
            if (NotNull)
                text += " not null";
            return text;
        }
    }

    // The ALTER TABLE statements that turn the loaded column into this row: the rename first, so
    // the rest use the new name.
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
