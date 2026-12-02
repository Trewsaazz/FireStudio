using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.Bridge;

namespace FireStudio.App.Features.ObjectEditor;

// One CHECK, UNIQUE or FOREIGN KEY constraint in the table form: a new one (OriginalName null) or
// an existing one as edited. Firebird cannot alter a constraint, so a changed one is dropped and
// added again; the editor decides when.
public abstract partial class TableConstraintRow : ObservableObject
{
    private readonly TableEditorViewModel _owner;
    private string? _loadedClause;
    private bool _quiet = true;

    protected TableConstraintRow(TableEditorViewModel owner, string? originalName)
    {
        _owner = owner;
        OriginalName = originalName;
        if (originalName is not null)
            Name = Ddl.TypedName(originalName);
    }

    // The stored name of the loaded constraint; null for a new one.
    public string? OriginalName { get; }

    // Empty lets Firebird name it (INTEG_n).
    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    partial void OnNameChanged(string value) => Changed();

    // What follows CONSTRAINT name: "check (qty > 0)", "unique (A, B)", ...; null while the row is
    // not filled in enough to be written.
    internal abstract string? Clause { get; }

    // The constraint as written in CREATE TABLE or ALTER TABLE ADD; null while incomplete.
    internal string? Definition => Clause switch
    {
        null => null,
        var clause when string.IsNullOrWhiteSpace(Name) => clause,
        var clause => $"constraint {Ddl.Quote(Ddl.StoredName(Name))} {clause}",
    };

    // Whether Apply adds it: a new row once filled in, or a loaded one whose name or definition
    // changed. A row left incomplete changes nothing.
    internal bool IsChanged =>
        Clause is { } clause
        && (OriginalName is null || Ddl.StoredName(Name) != OriginalName || clause != _loadedClause);

    // For subclasses: call at the end of the constructor, once the fields hold what was loaded.
    protected void Loaded()
    {
        _loadedClause = Clause;
        _quiet = false;
    }

    protected void Changed()
    {
        if (!_quiet)
            _owner.ConstraintChanged();
    }

    // "A, B" for loaded names, typed the way StoredName reads them back.
    protected static string TypedNames(IEnumerable<string>? names) => string.Join(", ", (names ?? []).Select(Ddl.TypedName));

    // The quoted, stored names typed in a "A, b" box; null if there are none.
    protected static string? QuotedNames(string typed)
    {
        var names = Ddl.SplitNames(typed);
        return names.Count == 0 ? null : string.Join(", ", names.Select(name => Ddl.Quote(Ddl.StoredName(name))));
    }
}

public sealed partial class CheckConstraintRow : TableConstraintRow
{
    public CheckConstraintRow(TableEditorViewModel owner, CheckConstraint? original)
        : base(owner, original?.Name)
    {
        Condition = original?.Condition ?? string.Empty;
        Loaded();
    }

    // Without CHECK and its parentheses: "qty > 0".
    [ObservableProperty]
    public partial string Condition { get; set; } = string.Empty;

    partial void OnConditionChanged(string value) => Changed();

    internal override string? Clause => Condition.Trim() is { Length: > 0 } condition ? $"check ({condition})" : null;
}

public sealed partial class UniqueConstraintRow : TableConstraintRow
{
    public UniqueConstraintRow(TableEditorViewModel owner, UniqueConstraint? original)
        : base(owner, original?.Name)
    {
        Columns = TypedNames(original?.Columns);
        Loaded();
    }

    // The key's columns, separated by commas.
    [ObservableProperty]
    public partial string Columns { get; set; } = string.Empty;

    partial void OnColumnsChanged(string value) => Changed();

    internal override string? Clause => QuotedNames(Columns) is { } columns ? $"unique ({columns})" : null;
}

public sealed partial class ForeignKeyRow : TableConstraintRow
{
    public ForeignKeyRow(TableEditorViewModel owner, ForeignKeyConstraint? original)
        : base(owner, original?.Name)
    {
        Columns = TypedNames(original?.Columns);
        ReferencedTable = original?.ReferencedTable;
        ReferencedColumns = TypedNames(original?.ReferencedColumns);
        OnUpdate = original?.OnUpdate is { Length: > 0 } onUpdate ? onUpdate : ReferentialAction.NoAction;
        OnDelete = original?.OnDelete is { Length: > 0 } onDelete ? onDelete : ReferentialAction.NoAction;
        Loaded();
    }

    // This table's columns, separated by commas.
    [ObservableProperty]
    public partial string Columns { get; set; } = string.Empty;

    // The table it references, as stored.
    [ObservableProperty]
    public partial string? ReferencedTable { get; set; }

    // That table's columns; empty for its primary key.
    [ObservableProperty]
    public partial string ReferencedColumns { get; set; } = string.Empty;

    // ReferentialAction.Sql values.
    [ObservableProperty]
    public partial string OnUpdate { get; set; } = ReferentialAction.NoAction;

    [ObservableProperty]
    public partial string OnDelete { get; set; } = ReferentialAction.NoAction;

    partial void OnColumnsChanged(string value) => Changed();

    partial void OnReferencedTableChanged(string? value) => Changed();

    partial void OnReferencedColumnsChanged(string value) => Changed();

    partial void OnOnUpdateChanged(string value) => Changed();

    partial void OnOnDeleteChanged(string value) => Changed();

    internal override string? Clause
    {
        get
        {
            if (QuotedNames(Columns) is not { } columns || string.IsNullOrWhiteSpace(ReferencedTable))
                return null;
            var text = $"foreign key ({columns}) references {Ddl.Quote(ReferencedTable)}";
            if (QuotedNames(ReferencedColumns) is { } referenced)
                text += $" ({referenced})";
            if (OnUpdate is { Length: > 0 } onUpdate && onUpdate != ReferentialAction.NoAction)
                text += $" on update {onUpdate.ToLowerInvariant()}";
            if (OnDelete is { Length: > 0 } onDelete && onDelete != ReferentialAction.NoAction)
                text += $" on delete {onDelete.ToLowerInvariant()}";
            return text;
        }
    }
}
