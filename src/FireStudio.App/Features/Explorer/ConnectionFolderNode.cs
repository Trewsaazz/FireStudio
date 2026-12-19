using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace FireStudio.App.Features.Explorer;

/// <summary>
/// A collapsible folder/group of saved connections in the Explorer tree (e.g. Dev, Staging, Prod).
/// </summary>
public sealed partial class ConnectionFolderNode : ExplorerNode
{
    public ConnectionFolderNode(string name)
    {
        Name = name;
        IsExpanded = true;
    }

    public string Name { get; }

    public new ObservableCollection<DatabaseNodeViewModel> Children { get; } = [];

    public int Count => Children.Count;

    public override DatabaseNodeViewModel Database =>
        Children.FirstOrDefault() ?? throw new InvalidOperationException("Connection folder has no children.");

    public void AddDatabase(DatabaseNodeViewModel node)
    {
        Children.Add(node);
        OnPropertyChanged(nameof(Count));
    }
}
