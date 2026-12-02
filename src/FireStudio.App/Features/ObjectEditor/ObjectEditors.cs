using FireStudio.App.Connections;
using FireStudio.Bridge;

namespace FireStudio.App.Features.ObjectEditor;

// Which object types have an editor, and how to make one.
public static class ObjectEditors
{
    public static bool Supports(DatabaseObjectType type) => type is DatabaseObjectType.Generator;

    // An editor for an existing object (name) or a new one (name null).
    public static ObjectEditorViewModel Create(ActiveConnection connection, string databaseName, DatabaseObjectType type, string? name) =>
        type switch
        {
            DatabaseObjectType.Generator => new GeneratorEditorViewModel(connection, databaseName, name),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "No editor for this object type."),
        };
}
