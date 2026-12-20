using FireStudio.App.Features.SavedQueries;

namespace FireStudio.App.Features.Explorer;

/// <summary>
/// A saved query pinned under a database's Favourites folder in the Explorer tree.
/// </summary>
public sealed class FavouriteQueryNode(DatabaseNodeViewModel database, SavedQueryEntry entry) : ExplorerNode
{
    public override DatabaseNodeViewModel Database { get; } = database;

    public SavedQueryEntry Entry { get; } = entry;

    public string QueryKey => Entry.QueryKey;

    public string Title => Entry.Query.Title;

    public string? Description => string.IsNullOrWhiteSpace(Entry.Query.Description) ? null : Entry.Query.Description;
}
