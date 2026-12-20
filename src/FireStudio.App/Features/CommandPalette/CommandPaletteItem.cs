using FireStudio.Bridge;

namespace FireStudio.App.Features.CommandPalette;

public enum CommandPaletteMode
{
    All,
    Objects,
}

public enum CommandPaletteGroup
{
    Commands,
    SavedQueries,
    Objects,
    Connections,
    Recent,
}

public enum CommandPaletteIcon
{
    Command,
    SavedQuery,
    Object,
    DatabaseConnected,
    DatabaseSaved,
    Recent,
}

/// <summary>
/// One selectable entry displayed in the command palette results list.
/// </summary>
public sealed class CommandPaletteItem
{
    public required CommandPaletteGroup Group { get; init; }

    public required string GroupLabel { get; init; }

    public required string Title { get; init; }

    public string Subtitle { get; init; } = string.Empty;

    public string ShortcutText { get; init; } = string.Empty;

    public required CommandPaletteIcon Icon { get; init; }

    // Named Type so Theming/Controls/ObjectIcons.xaml binds directly via {Binding Type}.
    public DatabaseObjectType? Type { get; init; }

    public required Action Execute { get; init; }
}
