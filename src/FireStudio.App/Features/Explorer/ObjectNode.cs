using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Features.TableDataCompare;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Explorer;

// One database object in the tree.
public sealed partial class ObjectNode(DatabaseNodeViewModel database, DatabaseObjectInfo info) : ExplorerNode
{
    public override DatabaseNodeViewModel Database { get; } = database;

    public DatabaseObjectInfo Info { get; } = info;

    public string Name => Info.Name;

    public DatabaseObjectType Type => Info.Type;

    // The owning table for triggers and indices, shown next to the name.
    public string Parent => Info.Parent;

    public bool HasParent => !string.IsNullOrEmpty(Info.Parent);

    public bool IsInactive => Info.Flags.Contains("inactive");

    // Flags such as "unique" or "legacy UDF", shown after the name.
    public string FlagsText => Info.Flags.Count == 0 ? string.Empty : $"({string.Join(", ", Info.Flags)})";

    // Objects of a type with an editor can be opened in it.
    public bool CanEdit => ObjectEditors.Supports(Info.Type);

    public bool CanExtractMetadata => !Info.IsSystem && !(Info.Type == DatabaseObjectType.Index && Info.Flags.Contains("constraint"));

    // Functions and packages can be viewed in the read-only PSQL source viewer (and debugged).
    public bool CanViewSource => Info.Type is DatabaseObjectType.Function or DatabaseObjectType.Package;

    // Tables and views have rows to show in a data grid.
    public bool HasData => Info.Type is DatabaseObjectType.Table or DatabaseObjectType.View;
    public bool CanCompareData => TableComparison.SupportsTable(Info);

    public bool CanGenerateSelect => HasData;
    public bool CanGenerateDml => Info.Type == DatabaseObjectType.Table;
    public bool CanGenerateExecute => Info.Type == DatabaseObjectType.Procedure;
    public bool CanGenerateSql => CanGenerateSelect || CanGenerateExecute;

    // Tooltip: the description, if the object has one.
    public string? Description => string.IsNullOrEmpty(Info.Description) ? null : Info.Description;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleFavouriteHeader))]
    public partial bool IsPinnedFavourite { get; set; }

    public string ToggleFavouriteHeader => IsPinnedFavourite
        ? Strings.Explorer_RemoveFromFavourites
        : Strings.Explorer_PinToFavourites;
}
