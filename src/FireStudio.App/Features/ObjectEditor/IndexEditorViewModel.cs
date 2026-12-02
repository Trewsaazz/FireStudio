using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.App.Connections;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.ObjectEditor;

// Creates an index on a table's columns or on an expression, or activates, deactivates and
// describes one. An existing index's table and key cannot change: that means dropping it and
// creating it again.
public sealed partial class IndexEditorViewModel : ObjectEditorViewModel
{
    private IndexDefinition? _loaded;

    // The ticked columns in the order they were ticked: the index's key order.
    private readonly List<string> _key = [];

    public IndexEditorViewModel(ActiveConnection connection, string databaseName, string? name)
        : base(connection, databaseName, DatabaseObjectType.Index, name)
    {
    }

    // The user tables a new index can go on.
    public ObservableCollection<string> Tables { get; } = [];

    // The chosen table's columns, to tick for a new index.
    public ObservableCollection<IndexColumnChoice> Columns { get; } = [];

    // The name typed for a new index (ignored once it exists: indices are not renamed here).
    [ObservableProperty]
    public partial string NewName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? Table { get; set; }

    // A new index on an expression (COMPUTED BY) instead of on columns.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OnColumns), nameof(KeyText))]
    public partial bool OnExpression { get; set; }

    public bool OnColumns
    {
        get => !OnExpression;
        set => OnExpression = !value;
    }

    // An SQL expression on the table's columns, e.g. UPPER(last_name).
    [ObservableProperty]
    public partial string Expression { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool Unique { get; set; }

    [ObservableProperty]
    public partial bool Descending { get; set; }

    // Inactive indices are not kept up to date nor used by queries.
    [ObservableProperty]
    public partial bool Active { get; set; } = true;

    [ObservableProperty]
    public partial string Description { get; set; } = string.Empty;

    // "Key: CUST_NO, ORDER_DATE": what the index is on, in key order.
    public string KeyText
    {
        get
        {
            if (_loaded is not null && !string.IsNullOrEmpty(_loaded.Expression))
                return string.Format(CultureInfo.CurrentCulture, Strings.Index_KeyExpression, _loaded.Expression);
            if (_loaded is null && OnExpression)
                return string.Empty;
            var columns = _loaded?.Columns ?? (IReadOnlyList<string>)_key;
            return columns.Count == 0 ? Strings.Index_NoKey : string.Format(CultureInfo.CurrentCulture, Strings.Index_Key, string.Join(", ", columns));
        }
    }

    partial void OnNewNameChanged(string value) => FormChanged();

    partial void OnTableChanged(string? value)
    {
        if (IsNew)
            _ = LoadColumnsAsync(value);
        FormChanged();
    }

    partial void OnOnExpressionChanged(bool value) => FormChanged();

    partial void OnExpressionChanged(string value) => FormChanged();

    partial void OnUniqueChanged(bool value) => FormChanged();

    partial void OnDescendingChanged(bool value) => FormChanged();

    partial void OnActiveChanged(bool value) => FormChanged();

    partial void OnDescriptionChanged(string value) => FormChanged();

    protected override string NewObjectName => Ddl.StoredName(NewName);

    protected override async Task LoadAsync(IDatabaseSession session, string name)
    {
        _loaded = await session.DescribeIndexAsync(name);
        Tables.Clear();
        Tables.Add(_loaded.Table);
        Table = _loaded.Table;
        Unique = _loaded.Unique;
        Descending = _loaded.Descending;
        Active = _loaded.Active;
        Description = _loaded.Description ?? string.Empty;
        OnPropertyChanged(nameof(KeyText));
    }

    protected override void ResetForNew()
    {
        NewName = string.Empty;
        Table = null;
        OnExpression = false;
        Expression = string.Empty;
        Unique = false;
        Descending = false;
        Active = true;
        Description = string.Empty;
    }

    protected override async Task PrepareNewAsync(IDatabaseSession session)
    {
        var tables = await session.ListObjectsAsync(DatabaseObjectType.Table);
        Tables.Clear();
        foreach (var table in tables)
            Tables.Add(table.Name);
    }

    // Shows a table's columns to tick; ticks are lost when the table changes.
    private async Task LoadColumnsAsync(string? table)
    {
        Columns.Clear();
        _key.Clear();
        OnPropertyChanged(nameof(KeyText));
        if (table is null)
            return;

        try
        {
            var definition = await Connection.Session.DescribeTableAsync(table);
            if (Table != table)
                return; // Another table was chosen meanwhile.
            foreach (var column in definition.Columns)
                Columns.Add(new IndexColumnChoice(column.Name, ColumnTicked));
        }
        catch (CoreException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    private void ColumnTicked(IndexColumnChoice column)
    {
        _key.Remove(column.Name);
        if (column.IsSelected)
            _key.Add(column.Name);
        OnPropertyChanged(nameof(KeyText));
        FormChanged();
    }

    protected override IReadOnlyList<string> BuildStatements()
    {
        var statements = new List<string>();
        if (IsNew)
        {
            var expression = Expression.Trim();
            if (string.IsNullOrWhiteSpace(NewName) || Table is null || (OnExpression ? expression.Length == 0 : _key.Count == 0))
                return statements;

            var name = NewObjectName;
            var kind = (Unique ? "unique " : string.Empty) + (Descending ? "descending " : string.Empty);
            var key = OnExpression ? $"computed by ({expression})" : $"({string.Join(", ", _key.Select(Ddl.Quote))})";
            statements.Add($"create {kind}index {Ddl.Quote(name)} on {Ddl.Quote(Table)} {key}");
            if (!string.IsNullOrWhiteSpace(Description))
                statements.Add(Ddl.Comment("index", name, Description));
            return statements;
        }

        if (_loaded is null || Name is not { } existing)
            return statements;

        if (Active != _loaded.Active)
            statements.Add($"alter index {Ddl.Quote(existing)} {(Active ? "active" : "inactive")}");
        if (Description != (_loaded.Description ?? string.Empty))
            statements.Add(Ddl.Comment("index", existing, Description));
        return statements;
    }
}

// One of the table's columns in the new index form, ticked or not.
public sealed partial class IndexColumnChoice : ObservableObject
{
    private readonly Action<IndexColumnChoice> _ticked;

    public IndexColumnChoice(string name, Action<IndexColumnChoice> ticked)
    {
        Name = name;
        _ticked = ticked;
    }

    public string Name { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool value) => _ticked(this);
}
