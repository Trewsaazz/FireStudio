using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Resources;
using FireStudio.App.Shell;

namespace FireStudio.App.Features.History;

// The Query History panel (View > Query History, Ctrl+Alt+H): the statements run, newest first,
// narrowed by a search and, optionally, to the active SQL tab's database. A double-click (or Enter)
// inserts one into the active tab; Open in New Tab gives it a tab of its own on its database.
public sealed partial class QueryHistoryViewModel : ToolViewModel
{
    public QueryHistoryViewModel(QueryHistory history)
        : base("history", Strings.History_Title, ToolLocation.Bottom)
    {
        History = history;
        IsVisible = false;
        history.Entries.CollectionChanged += (_, _) => Refresh();
        Refresh();
    }

    public QueryHistory History { get; }

    public ObservableCollection<QueryHistoryEntry> Shown { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ThisDatabaseOnly { get; set; }

    // The active SQL tab's database (set by the shell); null when no SQL tab is active.
    [ObservableProperty]
    public partial SqlEditorTarget? CurrentTarget { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InsertCommand), nameof(OpenCommand), nameof(CopyCommand), nameof(SaveToLibraryCommand))]
    public partial QueryHistoryEntry? SelectedEntry { get; set; }

    public bool IsEmpty => Shown.Count == 0;

    public string EmptyText => History.Entries.Count == 0 ? Strings.History_Empty : Strings.History_NoMatches;

    partial void OnSearchTextChanged(string value) => Refresh();

    partial void OnThisDatabaseOnlyChanged(bool value) => Refresh();

    partial void OnCurrentTargetChanged(SqlEditorTarget? value)
    {
        if (ThisDatabaseOnly)
            Refresh();
    }

    // Raised to put an entry's SQL into the active SQL tab, or into a new tab on its database.
    public event EventHandler<QueryHistoryEntry>? InsertRequested;

    public event EventHandler<QueryHistoryEntry>? OpenRequested;

    public event EventHandler<QueryHistoryEntry>? SaveToLibraryRequested;

    // Raised to put an entry's SQL on the clipboard (the view does it).
    public event EventHandler<string>? CopyRequested;

    private bool HasEntry(QueryHistoryEntry? entry) => (entry ?? SelectedEntry) is not null;

    [RelayCommand(CanExecute = nameof(HasEntry))]
    private void Insert(QueryHistoryEntry? entry)
    {
        if ((entry ?? SelectedEntry) is { } chosen)
            InsertRequested?.Invoke(this, chosen);
    }

    [RelayCommand(CanExecute = nameof(HasEntry))]
    private void Open(QueryHistoryEntry? entry)
    {
        if ((entry ?? SelectedEntry) is { } chosen)
            OpenRequested?.Invoke(this, chosen);
    }

    [RelayCommand(CanExecute = nameof(HasEntry))]
    private void Copy(QueryHistoryEntry? entry)
    {
        if ((entry ?? SelectedEntry) is { } chosen)
            CopyRequested?.Invoke(this, chosen.Sql);
    }

    [RelayCommand(CanExecute = nameof(HasEntry))]
    private void SaveToLibrary(QueryHistoryEntry? entry)
    {
        if ((entry ?? SelectedEntry) is { } chosen)
            SaveToLibraryRequested?.Invoke(this, chosen);
    }

    private void Refresh()
    {
        var search = SearchText.Trim();
        var target = ThisDatabaseOnly ? CurrentTarget : null;
        Shown.Clear();
        foreach (var entry in History.Entries)
        {
            if (search.Length > 0 && !entry.Sql.Contains(search, StringComparison.CurrentCultureIgnoreCase))
                continue;
            if (target is not null && (entry.Target is not { } entryTarget || !entryTarget.IsSameDatabase(target)))
                continue;
            Shown.Add(entry);
        }
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }
}
