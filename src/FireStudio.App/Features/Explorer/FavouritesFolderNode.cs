using FireStudio.App.Resources;

namespace FireStudio.App.Features.Explorer;

/// <summary>
/// "Favourites" folder pinned at the top of a connected database in the Explorer tree.
/// </summary>
public sealed class FavouritesFolderNode : ExplorerNode
{
    public FavouritesFolderNode(DatabaseNodeViewModel database)
    {
        Database = database;
        IsExpanded = true;
        Children.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CountText));
    }

    public override DatabaseNodeViewModel Database { get; }

    public string Title => Strings.Explorer_Favourites;

    public string CountText => Children.Count > 0 ? $"({Children.Count})" : string.Empty;
}
