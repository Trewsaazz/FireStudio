using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.App.Connections;
using FireStudio.Bridge;

namespace FireStudio.App.Features.ObjectEditor;

// Creates a generator (sequence) or changes its current value, increment and description.
public sealed partial class GeneratorEditorViewModel : ObjectEditorViewModel
{
    private GeneratorDefinition? _loaded;

    public GeneratorEditorViewModel(ActiveConnection connection, string databaseName, string? name)
        : base(connection, databaseName, DatabaseObjectType.Generator, name)
    {
    }

    // The name typed for a new generator (ignored once it exists: generators cannot be renamed).
    [ObservableProperty]
    public partial string NewName { get; set; } = string.Empty;

    // The value it hands out next is CurrentValue + Increment.
    [ObservableProperty]
    public partial long CurrentValue { get; set; }

    [ObservableProperty]
    public partial long Increment { get; set; } = 1;

    [ObservableProperty]
    public partial string Description { get; set; } = string.Empty;

    partial void OnNewNameChanged(string value) => FormChanged();

    partial void OnCurrentValueChanged(long value) => FormChanged();

    partial void OnIncrementChanged(long value) => FormChanged();

    partial void OnDescriptionChanged(string value) => FormChanged();

    protected override string NewObjectName => Ddl.StoredName(NewName);

    protected override async Task LoadAsync(IDatabaseSession session, string name)
    {
        _loaded = await session.DescribeGeneratorAsync(name);
        CurrentValue = _loaded.CurrentValue;
        Increment = _loaded.Increment;
        Description = _loaded.Description ?? string.Empty;
    }

    protected override void ResetForNew()
    {
        NewName = string.Empty;
        CurrentValue = 0;
        Increment = 1;
        Description = string.Empty;
    }

    protected override IReadOnlyList<string> BuildStatements()
    {
        var statements = new List<string>();
        if (IsNew)
        {
            if (string.IsNullOrWhiteSpace(NewName))
                return statements;

            // Since Firebird 4 a new sequence's first NEXT VALUE is START WITH itself, so its current
            // value is START WITH - INCREMENT; start one increment above the value the form shows.
            var name = NewObjectName;
            statements.Add(string.Create(CultureInfo.InvariantCulture,
                $"create sequence {Ddl.Quote(name)} start with {CurrentValue + Increment} increment by {Increment}"));
            if (!string.IsNullOrWhiteSpace(Description))
                statements.Add(Ddl.Comment("sequence", name, Description));
            return statements;
        }

        if (_loaded is null || Name is not { } existing)
            return statements;

        if (Increment != _loaded.Increment)
            statements.Add(string.Create(CultureInfo.InvariantCulture, $"alter sequence {Ddl.Quote(existing)} increment by {Increment}"));
        // SET GENERATOR sets the current value itself, with no dependency on START WITH semantics.
        if (CurrentValue != _loaded.CurrentValue)
            statements.Add(string.Create(CultureInfo.InvariantCulture, $"set generator {Ddl.Quote(existing)} to {CurrentValue}"));
        if (Description != (_loaded.Description ?? string.Empty))
            statements.Add(Ddl.Comment("sequence", existing, Description));
        return statements;
    }
}
