using System.Globalization;
using FireStudio.App.Connections;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.ObjectEditor;

// Which object types have an editor, and how to make one.
public static class ObjectEditors
{
    public static bool Supports(DatabaseObjectType type) => type is DatabaseObjectType.Generator or DatabaseObjectType.Exception or DatabaseObjectType.Domain
        or DatabaseObjectType.Index or DatabaseObjectType.View or DatabaseObjectType.Table
        or DatabaseObjectType.Procedure or DatabaseObjectType.Function or DatabaseObjectType.Package or DatabaseObjectType.Trigger;

    // An editor for an existing object (name) or a new one (name null).
    public static ObjectEditorViewModel Create(ActiveConnection connection, string databaseName, DatabaseObjectType type, string? name) =>
        type switch
        {
            DatabaseObjectType.Generator => new GeneratorEditorViewModel(connection, databaseName, name),
            DatabaseObjectType.Exception => new ExceptionEditorViewModel(connection, databaseName, name),
            DatabaseObjectType.Domain => new DomainEditorViewModel(connection, databaseName, name),
            DatabaseObjectType.Index => new IndexEditorViewModel(connection, databaseName, name),
            DatabaseObjectType.View => new ViewEditorViewModel(connection, databaseName, name),
            DatabaseObjectType.Table => new TableEditorViewModel(connection, databaseName, name),
            DatabaseObjectType.Procedure => new ProcedureEditorViewModel(connection, databaseName, name),
            DatabaseObjectType.Function => new FunctionEditorViewModel(connection, databaseName, name),
            DatabaseObjectType.Package => new PackageEditorViewModel(connection, databaseName, name),
            DatabaseObjectType.Trigger => new TriggerEditorViewModel(connection, databaseName, name),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "No editor for this object type."),
        };

    // DROP for an object of a type with an editor.
    public static string DropStatement(DatabaseObjectType type, string name)
    {
        var keyword = type switch
        {
            DatabaseObjectType.Table => "table",
            DatabaseObjectType.View => "view",
            DatabaseObjectType.Index => "index",
            DatabaseObjectType.Domain => "domain",
            DatabaseObjectType.Exception => "exception",
            DatabaseObjectType.Generator => "sequence",
            DatabaseObjectType.Procedure => "procedure",
            DatabaseObjectType.Function => "function",
            DatabaseObjectType.Package => "package",
            DatabaseObjectType.Trigger => "trigger",
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Cannot drop this object type."),
        };
        return $"drop {keyword} {Ddl.Quote(name)}";
    }

    // Drops an object in its own transaction. Throws CoreException when Firebird refuses (for
    // example, because another object depends on it).
    public static async Task DropAsync(ActiveConnection connection, DatabaseObjectType type, string name)
    {
        using var transaction = await connection.Session.BeginTransactionAsync();
        await transaction.ExecuteAsync(DropStatement(type, name));
        await transaction.CommitAsync();
    }

    // The question asked before dropping: a table also loses its rows.
    public static string DropPrompt(DatabaseObjectType type, string name) => type == DatabaseObjectType.Table
        ? string.Format(CultureInfo.CurrentCulture, Strings.Drop_TablePrompt, name)
        : string.Format(CultureInfo.CurrentCulture, Strings.Drop_Prompt, ObjectEditorViewModel.KindName(type), name);
}
