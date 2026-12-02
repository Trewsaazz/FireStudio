using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.App.Connections;
using FireStudio.Bridge;

namespace FireStudio.App.Features.ObjectEditor;

// Creates a view or changes its SELECT (CREATE OR ALTER VIEW), its column names and description.
public sealed partial class ViewEditorViewModel : ObjectEditorViewModel
{
    private ViewDefinition? _loaded;

    public ViewEditorViewModel(ActiveConnection connection, string databaseName, string? name)
        : base(connection, databaseName, DatabaseObjectType.View, name)
    {
    }

    // The name typed for a new view (ignored once it exists: views are not renamed here).
    [ObservableProperty]
    public partial string NewName { get; set; } = string.Empty;

    // Names for the view's columns, separated by commas, typed like SQL; empty to take the
    // SELECT's own names.
    [ObservableProperty]
    public partial string ColumnNames { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Select { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Description { get; set; } = string.Empty;

    partial void OnNewNameChanged(string value) => FormChanged();

    partial void OnColumnNamesChanged(string value) => FormChanged();

    partial void OnSelectChanged(string value) => FormChanged();

    partial void OnDescriptionChanged(string value) => FormChanged();

    protected override string NewObjectName => Ddl.StoredName(NewName);

    // The column names as Firebird will store them.
    private IReadOnlyList<string> StoredColumns => Ddl.SplitNames(ColumnNames).Select(Ddl.StoredName).ToList();

    protected override async Task LoadAsync(IDatabaseSession session, string name)
    {
        _loaded = await session.DescribeViewAsync(name);
        ColumnNames = string.Join(", ", _loaded.Columns.Select(Ddl.TypedName));
        Select = _loaded.Source ?? string.Empty;
        Description = _loaded.Description ?? string.Empty;
    }

    protected override void ResetForNew()
    {
        NewName = string.Empty;
        ColumnNames = string.Empty;
        Select = string.Empty;
        Description = string.Empty;
    }

    protected override IReadOnlyList<string> BuildStatements()
    {
        var statements = new List<string>();
        var select = Select.Trim().TrimEnd(';').TrimEnd();
        if (IsNew)
        {
            if (string.IsNullOrWhiteSpace(NewName) || select.Length == 0)
                return statements;

            var name = NewObjectName;
            statements.Add(ViewStatement("create view", name, select));
            if (!string.IsNullOrWhiteSpace(Description))
                statements.Add(Ddl.Comment("view", name, Description));
            return statements;
        }

        if (_loaded is null || Name is not { } existing)
            return statements;

        var columnsChanged = !StoredColumns.SequenceEqual(_loaded.Columns);
        if ((select != (_loaded.Source ?? string.Empty).Trim() || columnsChanged) && select.Length > 0)
            statements.Add(ViewStatement("create or alter view", existing, select));
        if (Description != (_loaded.Description ?? string.Empty))
            statements.Add(Ddl.Comment("view", existing, Description));
        return statements;
    }

    private string ViewStatement(string verb, string name, string select)
    {
        var columns = StoredColumns;
        var list = columns.Count == 0 ? string.Empty : $" ({string.Join(", ", columns.Select(Ddl.Quote))})";
        return $"{verb} {Ddl.Quote(name)}{list} as{Environment.NewLine}{select}";
    }
}
