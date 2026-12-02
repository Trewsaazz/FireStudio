using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.App.Connections;
using FireStudio.Bridge;

namespace FireStudio.App.Features.ObjectEditor;

// Creates a domain or changes its type, default, NOT NULL, check and description. The type,
// default and check are SQL, typed as they would be written after AS, DEFAULT and CHECK.
public sealed partial class DomainEditorViewModel : ObjectEditorViewModel
{
    private DomainDefinition? _loaded;

    public DomainEditorViewModel(ActiveConnection connection, string databaseName, string? name)
        : base(connection, databaseName, DatabaseObjectType.Domain, name)
    {
    }

    // The name typed for a new domain (ignored once it exists: domains are not renamed here).
    [ObservableProperty]
    public partial string NewName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DataType { get; set; } = string.Empty;

    // Only used when creating: Firebird cannot change a domain's collation afterwards.
    [ObservableProperty]
    public partial string Collation { get; set; } = string.Empty;

    // An SQL expression; empty for no default.
    [ObservableProperty]
    public partial string DefaultValue { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool NotNull { get; set; }

    // A condition on VALUE; empty for no check.
    [ObservableProperty]
    public partial string Check { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Description { get; set; } = string.Empty;

    partial void OnNewNameChanged(string value) => FormChanged();

    partial void OnDataTypeChanged(string value) => FormChanged();

    partial void OnCollationChanged(string value) => FormChanged();

    partial void OnDefaultValueChanged(string value) => FormChanged();

    partial void OnNotNullChanged(bool value) => FormChanged();

    partial void OnCheckChanged(string value) => FormChanged();

    partial void OnDescriptionChanged(string value) => FormChanged();

    protected override string NewObjectName => Ddl.StoredName(NewName);

    protected override async Task LoadAsync(IDatabaseSession session, string name)
    {
        _loaded = await session.DescribeDomainAsync(name);
        DataType = _loaded.DataType ?? string.Empty;
        Collation = _loaded.Collation ?? string.Empty;
        DefaultValue = _loaded.DefaultValue ?? string.Empty;
        NotNull = _loaded.NotNull;
        Check = _loaded.Check ?? string.Empty;
        Description = _loaded.Description ?? string.Empty;
    }

    protected override void ResetForNew()
    {
        NewName = string.Empty;
        DataType = string.Empty;
        Collation = string.Empty;
        DefaultValue = string.Empty;
        NotNull = false;
        Check = string.Empty;
        Description = string.Empty;
    }

    protected override IReadOnlyList<string> BuildStatements()
    {
        var statements = new List<string>();
        var dataType = DataType.Trim();
        var defaultValue = DefaultValue.Trim();
        var check = Check.Trim();
        if (IsNew)
        {
            if (string.IsNullOrWhiteSpace(NewName) || dataType.Length == 0)
                return statements;

            // The clauses go in the order CREATE DOMAIN expects them.
            var name = NewObjectName;
            var create = $"create domain {Ddl.Quote(name)} as {dataType}";
            if (defaultValue.Length > 0)
                create += $" default {defaultValue}";
            if (NotNull)
                create += " not null";
            if (check.Length > 0)
                create += $" check ({check})";
            if (Collation.Trim() is { Length: > 0 } collation)
                create += $" collate {collation}";
            statements.Add(create);
            if (!string.IsNullOrWhiteSpace(Description))
                statements.Add(Ddl.Comment("domain", name, Description));
            return statements;
        }

        if (_loaded is null || Name is not { } existing)
            return statements;

        var quoted = Ddl.Quote(existing);
        if (dataType != (_loaded.DataType ?? string.Empty) && dataType.Length > 0)
            statements.Add($"alter domain {quoted} type {dataType}");
        if (defaultValue != (_loaded.DefaultValue ?? string.Empty))
            statements.Add(defaultValue.Length == 0 ? $"alter domain {quoted} drop default" : $"alter domain {quoted} set default {defaultValue}");
        if (NotNull != _loaded.NotNull)
            statements.Add($"alter domain {quoted} {(NotNull ? "set" : "drop")} not null");
        // A domain has at most one check: replacing it means dropping the old one first.
        if (check != (_loaded.Check ?? string.Empty))
        {
            if (!string.IsNullOrEmpty(_loaded.Check))
                statements.Add($"alter domain {quoted} drop constraint");
            if (check.Length > 0)
                statements.Add($"alter domain {quoted} add check ({check})");
        }
        if (Description != (_loaded.Description ?? string.Empty))
            statements.Add(Ddl.Comment("domain", existing, Description));
        return statements;
    }
}
