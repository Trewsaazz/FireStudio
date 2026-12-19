using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Resources;
using FireStudio.App.Shell;

namespace FireStudio.App.Features.SavedQueries;

public enum SavedQueryNavKind
{
    All,
    Pinned,
    Unfiled,
    Folder,
    SharedLibrary,
    StarterPack,
}

public sealed record SavedQueryNavItem(
    SavedQueryNavKind Kind,
    string Label,
    string Folder = "",
    Guid? LibraryId = null,
    bool IsOffline = false,
    int Count = 0)
{
    public string DisplayLabel => Count > 0 ? $"{Label} ({Count})" : Label;
}

public sealed record SavedQueryScopeFilterOption(Guid? ConnectionId, bool GlobalOnly, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class SavedQueriesViewModel : DocumentViewModel, IDisposable
{
    public const string DocumentId = "saved-queries";

    private readonly SavedQueryStore _store;
    private readonly SavedQueryLocalStateStore _localState;
    private readonly SavedConnections _savedConnections;
    private readonly ConnectionManager _connections;
    private readonly IDialogService _dialogs;
    private readonly Action<Action> _dispatch;
    private readonly List<SharedQueryLibrary> _sharedLibraries = [];
    private readonly List<SharedLibraryWatcher> _watchers = [];
    private readonly List<SavedQueryEntry> _allEntries = [];

    public SavedQueriesViewModel(
        SavedQueryStore store,
        SavedQueryLocalStateStore localState,
        SavedConnections savedConnections,
        ConnectionManager connections,
        IDialogService dialogs,
        Action<Action>? dispatch = null)
        : base(DocumentId, Strings.SavedQueries_Title)
    {
        _store = store;
        _localState = localState;
        _savedConnections = savedConnections;
        _connections = connections;
        _dialogs = dialogs;
        _dispatch = dispatch ?? (action =>
        {
            var d = Application.Current?.Dispatcher;
            if (d is null || d.CheckAccess())
                action();
            else
                d.BeginInvoke(action);
        });

        _store.Changed += (_, _) => RebuildAll();
        _localState.Changed += (_, _) => RefreshView();
        _savedConnections.Updated += (_, _) => RebuildScopeOptions();
        _connections.Added += (_, _) => RebuildScopeOptions();
        _connections.Removed += (_, _) => RebuildScopeOptions();

        RebuildScopeOptions();
        SyncSharedLibraries();
        RebuildAll();
    }

    public override DocumentIcon Icon => DocumentIcon.Sql;

    public ObservableCollection<SavedQueryNavItem> NavItems { get; } = [];

    public ObservableCollection<SavedQueryCardViewModel> Cards { get; } = [];

    public ObservableCollection<SavedQueryScopeFilterOption> ScopeOptions { get; } = [];

    public IReadOnlyList<Choice<SavedQuerySortMode>> SortOptions { get; } =
    [
        new(SavedQuerySortMode.Title, Strings.SavedQueries_SortTitle),
        new(SavedQuerySortMode.RecentlyUsed, Strings.SavedQueries_SortRecentlyUsed),
        new(SavedQuerySortMode.MostUsed, Strings.SavedQueries_SortMostUsed),
        new(SavedQuerySortMode.RecentlyUpdated, Strings.SavedQueries_SortRecentlyUpdated),
    ];

    [ObservableProperty]
    public partial SavedQueryNavItem? SelectedNav { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial SavedQueryScopeFilterOption? SelectedScopeFilter { get; set; }

    [ObservableProperty]
    public partial SavedQuerySortMode SortMode { get; set; } = SavedQuerySortMode.Title;

    [ObservableProperty]
    public partial string NewFolderName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasOfflineLibraries { get; private set; }

    [ObservableProperty]
    public partial string OfflineSummary { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    public bool IsEmpty => Cards.Count == 0;

    public string EmptyText => string.IsNullOrWhiteSpace(SearchText)
        ? Strings.SavedQueries_Empty
        : Strings.SavedQueries_NoMatches;

    public bool CanManageSelectedFolder => SelectedNav?.Kind == SavedQueryNavKind.Folder;

    public event EventHandler<SavedQueryEntry>? OpenInEditorRequested;
    public event EventHandler<SavedQueryEntry>? RunRequested;
    public event EventHandler<SavedQueryEntry>? MultiDbRunRequested;

    partial void OnSelectedNavChanged(SavedQueryNavItem? value)
    {
        OnPropertyChanged(nameof(CanManageSelectedFolder));
        RenameFolderCommand.NotifyCanExecuteChanged();
        DeleteFolderCommand.NotifyCanExecuteChanged();
        RefreshView();
    }

    partial void OnSearchTextChanged(string value) => RefreshView();
    partial void OnSelectedScopeFilterChanged(SavedQueryScopeFilterOption? value) => RefreshView();
    partial void OnSortModeChanged(SavedQuerySortMode value) => RefreshView();

    public IReadOnlyList<SavedQueryEntry> GetSearchableEntries()
    {
        // Include local, shared, and starter pack for Command Palette discovery.
        return _allEntries.Concat(BuiltInStarterQueries.All).ToList();
    }

    [RelayCommand]
    private void NewQuery()
    {
        var now = DateTimeOffset.UtcNow;
        var folder = SelectedNav?.Kind == SavedQueryNavKind.Folder ? SelectedNav.Folder : string.Empty;
        var created = _store.Add(new SavedQuery
        {
            Id = Guid.NewGuid(),
            Title = Strings.SavedQueries_DefaultNewTitle,
            Description = string.Empty,
            Sql = "select 1 from rdb$database;",
            Folder = folder,
            Tags = [],
            Parameters = [],
            ConnectionId = null,
            IsPinned = false,
            CreatedUtc = now,
            UpdatedUtc = now,
        });
        StatusMessage = null;
        if (SelectedNav?.Kind is SavedQueryNavKind.StarterPack)
            SelectedNav = NavItems.FirstOrDefault(n => n.Kind == SavedQueryNavKind.All);
        FocusQuery(created.Id);
    }

    [RelayCommand]
    private void CreateFolder()
    {
        var folder = SavedQueryClassifier.NormalizeFolder(NewFolderName);
        if (string.IsNullOrEmpty(folder))
            return;

        NewFolderName = string.Empty;
        // Create an empty starter query in the folder if none exists yet so the folder persists cleanly.
        if (!_store.Queries.Any(q => string.Equals(q.Folder, folder, StringComparison.OrdinalIgnoreCase)))
        {
            var now = DateTimeOffset.UtcNow;
            _store.Add(new SavedQuery
            {
                Id = Guid.NewGuid(),
                Title = Strings.SavedQueries_DefaultNewTitle,
                Sql = "select 1 from rdb$database;",
                Folder = folder,
                CreatedUtc = now,
                UpdatedUtc = now,
            });
        }
        SelectedNav = NavItems.FirstOrDefault(n => n.Kind == SavedQueryNavKind.Folder && string.Equals(n.Folder, folder, StringComparison.OrdinalIgnoreCase));
    }

    [RelayCommand(CanExecute = nameof(CanManageSelectedFolder))]
    private void RenameFolder()
    {
        if (SelectedNav is not { Kind: SavedQueryNavKind.Folder } nav)
            return;

        var target = SavedQueryClassifier.NormalizeFolder(NewFolderName);
        if (string.IsNullOrEmpty(target) || string.Equals(target, nav.Folder, StringComparison.OrdinalIgnoreCase))
            return;

        NewFolderName = string.Empty;
        _store.RenameFolder(nav.Folder, target);
        SelectedNav = NavItems.FirstOrDefault(n => n.Kind == SavedQueryNavKind.Folder && string.Equals(n.Folder, target, StringComparison.OrdinalIgnoreCase));
    }

    [RelayCommand(CanExecute = nameof(CanManageSelectedFolder))]
    private void DeleteFolder()
    {
        if (SelectedNav is not { Kind: SavedQueryNavKind.Folder } nav)
            return;

        var message = string.Format(CultureInfo.CurrentCulture, Strings.SavedQueries_DeleteFolderConfirm, nav.Folder);
        if (!_dialogs.Confirm(Strings.SavedQueries_DeleteFolderTitle, message))
            return;

        _store.DeleteFolder(nav.Folder);
        SelectedNav = NavItems.FirstOrDefault(n => n.Kind == SavedQueryNavKind.All);
    }

    [RelayCommand]
    private void ManageSharedLibraries()
    {
        var vm = new SharedLibrariesDialogViewModel(_store.SharedLibraries, _dialogs);
        if (!_dialogs.ShowSharedLibraries(vm))
            return;

        var updated = vm.BuildConfigs();
        foreach (var existing in _store.SharedLibraries.ToList())
        {
            if (!updated.Any(u => u.Id == existing.Id))
                _store.RemoveSharedLibrary(existing.Id);
        }

        foreach (var cfg in updated)
        {
            if (_store.SharedLibraries.Any(e => e.Id == cfg.Id))
                _store.UpdateSharedLibrary(cfg);
            else
                _store.AddSharedLibrary(cfg);
        }

        SyncSharedLibraries();
        RebuildAll();
    }

    [RelayCommand]
    private void RetryOfflineLibraries()
    {
        foreach (var lib in _sharedLibraries)
            lib.Reload();
        foreach (var watcher in _watchers)
            watcher.Restart();
        RebuildAll();
    }

    [RelayCommand]
    private void ImportBundle()
    {
        var path = _dialogs.PickFileToOpen(Strings.SavedQueries_ImportTitle, Strings.SavedQueries_BundleFilter);
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            var incoming = path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                ? QueryBundleSerializer.ImportZip(path)
                : QueryBundleSerializer.ImportJson(path);

            if (incoming.Count == 0)
            {
                StatusMessage = Strings.SavedQueries_ImportEmpty;
                return;
            }

            var policy = BundleDuplicatePolicy.Skip;
            var hasDuplicates = incoming.Any(q => _store.Queries.Any(e =>
                e.Id == q.Id
                || (string.Equals(e.Title, q.Title, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(e.Folder, q.Folder, StringComparison.OrdinalIgnoreCase))));

            if (hasDuplicates)
            {
                var choice = _dialogs.Choose(
                    Strings.SavedQueries_DuplicatePolicyTitle,
                    Strings.SavedQueries_DuplicatePolicyMessage,
                    new DialogChoice(Strings.SavedQueries_DuplicateSkip, DialogChoiceKind.Primary),
                    new DialogChoice(Strings.SavedQueries_DuplicateKeepBoth),
                    new DialogChoice(Strings.SavedQueries_DuplicateOverwrite));

                if (choice is null)
                    return;

                policy = choice switch
                {
                    1 => BundleDuplicatePolicy.KeepBoth,
                    2 => BundleDuplicatePolicy.Overwrite,
                    _ => BundleDuplicatePolicy.Skip,
                };
            }

            var result = QueryBundleSerializer.ApplyImport(_store, incoming, policy);
            StatusMessage = string.Format(CultureInfo.CurrentCulture, Strings.SavedQueries_ImportSummary, result.Added, result.Updated, result.Skipped);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
        {
            StatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void ExportBundle()
    {
        var toExport = Cards
            .Where(c => c.Source != SavedQuerySourceKind.BuiltIn)
            .Select(c => c.Entry.Query)
            .ToList();

        if (toExport.Count == 0)
        {
            StatusMessage = Strings.SavedQueries_ExportEmpty;
            return;
        }

        var path = _dialogs.PickFileToSave(Strings.SavedQueries_ExportTitle, "saved-queries.json", Strings.SavedQueries_BundleFilter);
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                QueryBundleSerializer.ExportZip(path, toExport);
            else
                QueryBundleSerializer.ExportJson(path, toExport);

            StatusMessage = string.Format(CultureInfo.CurrentCulture, Strings.SavedQueries_ExportSummary, toExport.Count);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            StatusMessage = ex.Message;
        }
    }

    public void FocusQuery(Guid id)
    {
        var card = Cards.FirstOrDefault(c => c.Entry.Query.Id == id);
        if (card is null)
        {
            SelectedNav = NavItems.FirstOrDefault(n => n.Kind == SavedQueryNavKind.All);
            SearchText = string.Empty;
            RefreshView();
        }
    }

    internal void UpdateQuery(SavedQueryEntry entry, SavedQuery updated)
    {
        if (entry.Source == SavedQuerySourceKind.Local)
        {
            _store.Update(updated);
            return;
        }

        if (entry.Source == SavedQuerySourceKind.SharedFolder && entry.LibraryId is { } libId)
        {
            var lib = _sharedLibraries.FirstOrDefault(l => l.Config.Id == libId);
            if (lib is null)
                return;

            lib.Save(entry, updated, () => ResolveSharedConflict(updated.Title), out var reloadedExternal);
            if (reloadedExternal)
                StatusMessage = Strings.SavedQueries_ReloadedExternal;
            RebuildAll();
        }
    }

    internal void UpdateQuerySql(SavedQueryEntry entry, string newSql)
    {
        _localState.RecordRevision(entry.QueryKey, entry.Query.Title, entry.Query.Sql, DateTimeOffset.UtcNow);
        var updated = entry.Query with
        {
            Sql = newSql,
            Parameters = SavedQueryClassifier.ReconcileParameters(newSql, entry.Query.Parameters),
            UpdatedUtc = DateTimeOffset.UtcNow,
        };
        UpdateQuery(entry, updated);
    }

    internal void TogglePin(SavedQueryEntry entry, bool pinned)
    {
        if (entry.Source == SavedQuerySourceKind.Local)
            _store.Update(entry.Query with { IsPinned = pinned, UpdatedUtc = DateTimeOffset.UtcNow });
        else
            _localState.SetPinnedOverride(entry.QueryKey, pinned);
    }

    internal void DuplicateEntry(SavedQueryEntry entry)
    {
        var now = DateTimeOffset.UtcNow;
        var copy = entry.Query with
        {
            Id = Guid.NewGuid(),
            Title = entry.Query.Title + Strings.SavedQueries_CopySuffix,
            IsPinned = false,
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        _store.Add(copy);
        if (SelectedNav?.Kind == SavedQueryNavKind.StarterPack)
            SelectedNav = NavItems.FirstOrDefault(n => n.Kind == SavedQueryNavKind.All);
    }

    internal void DeleteEntry(SavedQueryEntry entry)
    {
        if (entry.IsReadOnly)
            return;

        var message = string.Format(CultureInfo.CurrentCulture, Strings.SavedQueries_DeleteConfirm, entry.Query.Title);
        if (!_dialogs.Confirm(Strings.SavedQueries_DeleteTitle, message))
            return;

        if (entry.Source == SavedQuerySourceKind.Local)
        {
            _store.Remove(entry.Query.Id);
            _localState.Remove(entry.QueryKey);
        }
        else if (entry.Source == SavedQuerySourceKind.SharedFolder && entry.LibraryId is { } libId)
        {
            var lib = _sharedLibraries.FirstOrDefault(l => l.Config.Id == libId);
            lib?.Delete(entry);
            _localState.Remove(entry.QueryKey);
            RebuildAll();
        }
    }

    internal void ShowRevisions(SavedQueryEntry entry)
    {
        var state = _localState.Get(entry.QueryKey);
        if (state.Revisions is not { Count: > 0 } revisions)
            return;

        if (_dialogs.ShowQueryRevisions(entry.Query.Title, entry.Query.Sql, revisions) is { } chosen)
            UpdateQuerySql(entry, chosen.Sql);
    }

    internal void CopyEntrySql(SavedQueryEntry entry) => _dialogs.CopyText(entry.Query.Sql);

    internal void RunEntry(SavedQueryEntry entry) => RunRequested?.Invoke(this, entry);

    internal void OpenEntryInEditor(SavedQueryEntry entry) => OpenInEditorRequested?.Invoke(this, entry);

    internal void MultiDbRunEntry(SavedQueryEntry entry) => MultiDbRunRequested?.Invoke(this, entry);

    private SharedConflictResolution ResolveSharedConflict(string title)
    {
        var message = string.Format(CultureInfo.CurrentCulture, Strings.SavedQueries_ConflictMessage, title);
        var chosen = _dialogs.Choose(
            Strings.SavedQueries_ConflictTitle,
            message,
            new DialogChoice(Strings.SavedQueries_ConflictReload, DialogChoiceKind.Primary),
            new DialogChoice(Strings.SavedQueries_ConflictSaveCopy),
            new DialogChoice(Strings.SavedQueries_ConflictOverwrite, DialogChoiceKind.Danger));

        return chosen switch
        {
            1 => SharedConflictResolution.SaveAsCopy,
            2 => SharedConflictResolution.Overwrite,
            _ => SharedConflictResolution.ReloadExternal,
        };
    }

    private void SyncSharedLibraries()
    {
        foreach (var watcher in _watchers)
            watcher.Dispose();
        _watchers.Clear();
        _sharedLibraries.Clear();

        foreach (var config in _store.SharedLibraries)
        {
            var lib = new SharedQueryLibrary(config);
            lib.Reload();
            _sharedLibraries.Add(lib);
            _watchers.Add(new SharedLibraryWatcher(lib, _dispatch, () =>
            {
                lib.Reload();
                RebuildAll();
            }));
        }
    }

    private void RebuildAll()
    {
        _allEntries.Clear();
        foreach (var q in _store.Queries)
        {
            _allEntries.Add(new SavedQueryEntry(
                QueryKey: $"local:{q.Id:N}",
                Query: q,
                Source: SavedQuerySourceKind.Local,
                IsReadOnly: false,
                Safety: SavedQueryClassifier.Classify(q.Sql)));
        }

        var offline = new List<string>();
        foreach (var lib in _sharedLibraries)
        {
            if (lib.IsOffline)
                offline.Add(lib.Config.Name);
            else
                _allEntries.AddRange(lib.Entries);
        }

        HasOfflineLibraries = offline.Count > 0;
        OfflineSummary = offline.Count > 0
            ? string.Format(CultureInfo.CurrentCulture, Strings.SavedQueries_OfflineBanner, string.Join(", ", offline))
            : string.Empty;

        RebuildNav();
        RefreshView();
    }

    private void RebuildNav()
    {
        var prevKind = SelectedNav?.Kind ?? SavedQueryNavKind.All;
        var prevFolder = SelectedNav?.Folder ?? string.Empty;
        var prevLib = SelectedNav?.LibraryId;

        NavItems.Clear();
        var pinnedCount = _allEntries.Count(e => IsEffectivelyPinned(e));
        var unfiledCount = _allEntries.Count(e => string.IsNullOrEmpty(e.Query.Folder));

        NavItems.Add(new SavedQueryNavItem(SavedQueryNavKind.All, Strings.SavedQueries_NavAll, Count: _allEntries.Count));
        NavItems.Add(new SavedQueryNavItem(SavedQueryNavKind.Pinned, Strings.SavedQueries_NavPinned, Count: pinnedCount));
        NavItems.Add(new SavedQueryNavItem(SavedQueryNavKind.Unfiled, Strings.SavedQueries_NavUnfiled, Count: unfiledCount));

        var folders = _allEntries
            .Select(e => e.Query.Folder)
            .Where(f => !string.IsNullOrEmpty(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);

        foreach (var folder in folders)
        {
            var count = _allEntries.Count(e =>
                string.Equals(e.Query.Folder, folder, StringComparison.OrdinalIgnoreCase)
                || e.Query.Folder.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase));
            NavItems.Add(new SavedQueryNavItem(SavedQueryNavKind.Folder, folder, Folder: folder, Count: count));
        }

        foreach (var lib in _sharedLibraries)
            NavItems.Add(new SavedQueryNavItem(SavedQueryNavKind.SharedLibrary, lib.Config.Name, LibraryId: lib.Config.Id, IsOffline: lib.IsOffline, Count: lib.Entries.Count));

        NavItems.Add(new SavedQueryNavItem(SavedQueryNavKind.StarterPack, Strings.SavedQueries_NavStarterPack, Count: BuiltInStarterQueries.All.Count));

        SelectedNav = NavItems.FirstOrDefault(n =>
            n.Kind == prevKind
            && string.Equals(n.Folder, prevFolder, StringComparison.OrdinalIgnoreCase)
            && n.LibraryId == prevLib)
            ?? NavItems.FirstOrDefault();
    }

    private void RebuildScopeOptions()
    {
        var prevConn = SelectedScopeFilter?.ConnectionId;
        var prevGlobalOnly = SelectedScopeFilter?.GlobalOnly ?? false;

        ScopeOptions.Clear();
        ScopeOptions.Add(new SavedQueryScopeFilterOption(null, false, Strings.SavedQueries_ScopeAll));
        ScopeOptions.Add(new SavedQueryScopeFilterOption(null, true, Strings.SavedQueries_ScopeGlobal));

        foreach (var saved in _savedConnections.Items.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
            ScopeOptions.Add(new SavedQueryScopeFilterOption(saved.Id, false, saved.Name));

        SelectedScopeFilter = ScopeOptions.FirstOrDefault(o => o.ConnectionId == prevConn && o.GlobalOnly == prevGlobalOnly)
            ?? ScopeOptions.FirstOrDefault();
    }

    private void RefreshView()
    {
        var nav = SelectedNav ?? NavItems.FirstOrDefault();
        IEnumerable<SavedQueryEntry> source = nav?.Kind == SavedQueryNavKind.StarterPack
            ? BuiltInStarterQueries.All
            : _allEntries;

        source = nav?.Kind switch
        {
            SavedQueryNavKind.Pinned => source.Where(IsEffectivelyPinned),
            SavedQueryNavKind.Unfiled => source.Where(e => string.IsNullOrEmpty(e.Query.Folder)),
            SavedQueryNavKind.Folder => source.Where(e =>
                string.Equals(e.Query.Folder, nav.Folder, StringComparison.OrdinalIgnoreCase)
                || e.Query.Folder.StartsWith(nav.Folder + "/", StringComparison.OrdinalIgnoreCase)),
            SavedQueryNavKind.SharedLibrary => source.Where(e => e.LibraryId == nav.LibraryId),
            _ => source,
        };

        if (SelectedScopeFilter is { GlobalOnly: true })
            source = source.Where(e => e.Query.ConnectionId is null);
        else if (SelectedScopeFilter is { ConnectionId: { } connId })
            source = source.Where(e => e.Query.ConnectionId == connId);

        var search = SearchText.Trim();
        if (search.Length > 0)
        {
            source = source.Where(e =>
                e.Query.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                || e.Query.Description.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                || e.Query.Sql.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                || e.Query.Tags.Any(t => t.Contains(search, StringComparison.CurrentCultureIgnoreCase)));
        }

        var items = source
            .Select(e => (Entry: e, Local: _localState.Get(e.QueryKey), Pinned: IsEffectivelyPinned(e)))
            .ToList();

        var ordered = SortMode switch
        {
            SavedQuerySortMode.RecentlyUsed => items
                .OrderByDescending(x => x.Pinned)
                .ThenByDescending(x => x.Local.LastRunUtc ?? DateTimeOffset.MinValue)
                .ThenBy(x => x.Entry.Query.Title, StringComparer.CurrentCultureIgnoreCase),
            SavedQuerySortMode.MostUsed => items
                .OrderByDescending(x => x.Pinned)
                .ThenByDescending(x => x.Local.RunCount)
                .ThenBy(x => x.Entry.Query.Title, StringComparer.CurrentCultureIgnoreCase),
            SavedQuerySortMode.RecentlyUpdated => items
                .OrderByDescending(x => x.Pinned)
                .ThenByDescending(x => x.Entry.Query.UpdatedUtc)
                .ThenBy(x => x.Entry.Query.Title, StringComparer.CurrentCultureIgnoreCase),
            _ => items
                .OrderByDescending(x => x.Pinned)
                .ThenBy(x => x.Entry.Query.Title, StringComparer.CurrentCultureIgnoreCase),
        };

        Cards.Clear();
        foreach (var (entry, local, _) in ordered)
            Cards.Add(new SavedQueryCardViewModel(this, entry, local, ScopeLabelOf(entry.Query.ConnectionId)));

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }

    private bool IsEffectivelyPinned(SavedQueryEntry entry) =>
        entry.Source == SavedQuerySourceKind.Local
            ? entry.Query.IsPinned
            : _localState.Get(entry.QueryKey).PinnedOverride ?? entry.Query.IsPinned;

    private string ScopeLabelOf(Guid? connectionId)
    {
        if (connectionId is null)
            return Strings.SavedQueries_ScopeGlobal;
        return _savedConnections.Find(connectionId.Value)?.Name ?? Strings.SavedQueries_ScopeMissingConnection;
    }

    public void Dispose()
    {
        foreach (var watcher in _watchers)
            watcher.Dispose();
        _watchers.Clear();
    }
}
