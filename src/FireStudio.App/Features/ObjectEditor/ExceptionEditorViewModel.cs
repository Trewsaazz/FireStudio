using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.App.Connections;
using FireStudio.Bridge;

namespace FireStudio.App.Features.ObjectEditor;

// Creates an exception or changes its message and description.
public sealed partial class ExceptionEditorViewModel : ObjectEditorViewModel
{
    private ExceptionDefinition? _loaded;

    public ExceptionEditorViewModel(ActiveConnection connection, string databaseName, string? name)
        : base(connection, databaseName, DatabaseObjectType.Exception, name)
    {
    }

    // The name typed for a new exception (ignored once it exists: exceptions cannot be renamed).
    [ObservableProperty]
    public partial string NewName { get; set; } = string.Empty;

    // The text the exception raises; @1, @2… are filled in by EXCEPTION … USING (…).
    [ObservableProperty]
    public partial string Message { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Description { get; set; } = string.Empty;

    partial void OnNewNameChanged(string value) => FormChanged();

    partial void OnMessageChanged(string value) => FormChanged();

    partial void OnDescriptionChanged(string value) => FormChanged();

    protected override string NewObjectName => Ddl.StoredName(NewName);

    protected override async Task LoadAsync(IDatabaseSession session, string name)
    {
        _loaded = await session.DescribeExceptionAsync(name);
        Message = _loaded.Message ?? string.Empty;
        Description = _loaded.Description ?? string.Empty;
    }

    protected override void ResetForNew()
    {
        NewName = string.Empty;
        Message = string.Empty;
        Description = string.Empty;
    }

    protected override IReadOnlyList<string> BuildStatements()
    {
        var statements = new List<string>();
        if (IsNew)
        {
            if (string.IsNullOrWhiteSpace(NewName))
                return statements;

            var name = NewObjectName;
            statements.Add($"create exception {Ddl.Quote(name)} {Ddl.Literal(Message)}");
            if (!string.IsNullOrWhiteSpace(Description))
                statements.Add(Ddl.Comment("exception", name, Description));
            return statements;
        }

        if (_loaded is null || Name is not { } existing)
            return statements;

        if (Message != (_loaded.Message ?? string.Empty))
            statements.Add($"alter exception {Ddl.Quote(existing)} {Ddl.Literal(Message)}");
        if (Description != (_loaded.Description ?? string.Empty))
            statements.Add(Ddl.Comment("exception", existing, Description));
        return statements;
    }
}
