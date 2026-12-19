using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Features.SavedQueries;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.CommandPalette;

/// <summary>
/// View model for the Ctrl+K command palette and Ctrl+P quick open overlay.
/// </summary>
public sealed partial class CommandPaletteViewModel : ObservableObject
{
    private const int MaxDisplayedItems = 60;
    private const int MaxItemsPerGroupWithQuery = 20;

    private readonly CommandRegistry _commands;
    private readonly ExplorerViewModel _explorer;
    private readonly SavedConnections _saved;
    private readonly RecentConnections _recent;
    private readonly CommandPaletteObjectIndex _index;
    private readonly Action<DatabaseNodeViewModel, DatabaseObjectType, string> _openObject;
    private readonly Action<DatabaseNodeViewModel> _focusDatabase;
    private readonly Action<SavedConnection> _openSaved;
    private readonly Action<RecentConnection> _openRecent;
    private readonly Func<IReadOnlyList<SavedQueryEntry>>? _savedQueriesProvider;
    private readonly Action<SavedQueryEntry>? _openSavedQuery;
    private CancellationTokenSource? _loadCts;

    public CommandPaletteViewModel(
        CommandRegistry commands,
        ConnectionManager connections,
        ExplorerViewModel explorer,
        SavedConnections saved,
        RecentConnections recent,
        Action<DatabaseNodeViewModel, DatabaseObjectType, string> openObject,
        Action<DatabaseNodeViewModel> focusDatabase,
        Action<SavedConnection> openSaved,
        Action<RecentConnection> openRecent,
        Func<IReadOnlyList<SavedQueryEntry>>? savedQueriesProvider = null,
        Action<SavedQueryEntry>? openSavedQuery = null)
    {
        _commands = commands;
        _explorer = explorer;
        _saved = saved;
        _recent = recent;
        _index = new CommandPaletteObjectIndex(connections);
        _openObject = openObject;
        _focusDatabase = focusDatabase;
        _openSaved = openSaved;
        _openRecent = openRecent;
        _savedQueriesProvider = savedQueriesProvider;
        _openSavedQuery = openSavedQuery;

        Results.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasResults));
            OnPropertyChanged(nameof(EmptyMessage));
        };
    }

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlaceholderText), nameof(EmptyMessage))]
    public partial CommandPaletteMode Mode { get; private set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyMessage))]
    public partial bool IsLoadingObjects { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExecuteSelectedCommand))]
    public partial CommandPaletteItem? SelectedItem { get; set; }

    public ObservableCollection<CommandPaletteItem> Results { get; } = [];

    public bool HasResults => Results.Count > 0;

    public string PlaceholderText => Mode == CommandPaletteMode.Objects
        ? Strings.CommandPalette_PlaceholderObjects
        : Strings.CommandPalette_PlaceholderAll;

    public string EmptyMessage
    {
        get
        {
            if (HasResults)
                return string.Empty;
            if (IsLoadingObjects)
                return Strings.CommandPalette_LoadingObjects;

            var (scope, _) = ParseScope(SearchText);
            if (scope == CommandPaletteMode.Objects && !_explorer.Databases.Any(d => d.IsConnected))
                return Strings.CommandPalette_EmptyNoConnections;

            return Strings.CommandPalette_Empty;
        }
    }

    public void Open(CommandPaletteMode mode)
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var token = _loadCts.Token;

        Mode = mode;
        SearchText = string.Empty;
        IsOpen = true;

        var databases = _explorer.Databases.Where(d => d.IsConnected).ToList();
        RebuildResults();

        if (databases.Count > 0)
            _ = LoadObjectsAsync(databases, token);
    }

    [RelayCommand]
    private void Close()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        IsLoadingObjects = false;
        IsOpen = false;
    }

    public void MoveSelection(int delta)
    {
        if (Results.Count == 0)
        {
            SelectedItem = null;
            return;
        }

        var currentIndex = SelectedItem is null ? -1 : Results.IndexOf(SelectedItem);
        if (currentIndex < 0)
        {
            SelectedItem = delta >= 0 ? Results[0] : Results[^1];
            return;
        }

        var nextIndex = Math.Abs(delta) == 1
            ? (currentIndex + delta + Results.Count) % Results.Count
            : Math.Clamp(currentIndex + delta, 0, Results.Count - 1);
        SelectedItem = Results[nextIndex];
    }

    private bool CanExecuteSelected() => SelectedItem is not null;

    [RelayCommand(CanExecute = nameof(CanExecuteSelected))]
    private void ExecuteSelected()
    {
        if (SelectedItem is { } item)
            ExecuteItem(item);
    }

    [RelayCommand]
    private void ExecuteItem(CommandPaletteItem? item)
    {
        if (item is null)
            return;

        Close();
        item.Execute();
    }

    partial void OnSearchTextChanged(string value) => RebuildResults();

    private async Task LoadObjectsAsync(IReadOnlyList<DatabaseNodeViewModel> databases, CancellationToken token)
    {
        IsLoadingObjects = true;
        try
        {
            await _index.EnsureLoadedAsync(databases, () =>
            {
                if (IsOpen && !token.IsCancellationRequested)
                    RebuildResults();
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            if (!token.IsCancellationRequested)
                IsLoadingObjects = false;
        }
    }

    private (CommandPaletteMode? Scope, string Query) ParseScope(string raw)
    {
        var trimmed = raw.TrimStart();
        if (trimmed.StartsWith('>'))
            return (null, trimmed[1..].Trim());
        if (trimmed.StartsWith('@'))
            return (CommandPaletteMode.Objects, trimmed[1..].Trim());
        return (Mode, trimmed.Trim());
    }

    private void RebuildResults()
    {
        var trimmed = SearchText.TrimStart();
        var commandsOnly = trimmed.StartsWith('>');
        var (scope, query) = ParseScope(SearchText);
        var objectsOnly = scope == CommandPaletteMode.Objects && !commandsOnly;
        var hasQuery = query.Length > 0;

        var selected = SelectedItem;
        var grouped = new List<(CommandPaletteItem Item, int Score)>();

        if (!objectsOnly)
        {
            grouped.AddRange(BuildCommandItems(query, hasQuery ? MaxItemsPerGroupWithQuery : 12));
            grouped.AddRange(BuildSavedQueryItems(query, hasQuery ? MaxItemsPerGroupWithQuery : 8));
        }

        if (!commandsOnly)
            grouped.AddRange(BuildObjectItems(query, hasQuery ? MaxItemsPerGroupWithQuery : 15));

        if (!commandsOnly && !objectsOnly)
        {
            grouped.AddRange(BuildConnectionItems(query, hasQuery ? MaxItemsPerGroupWithQuery : 10));
            grouped.AddRange(BuildRecentItems(query, hasQuery ? MaxItemsPerGroupWithQuery : 8));
        }

        Results.Clear();
        foreach (var entry in grouped.Take(MaxDisplayedItems))
            Results.Add(entry.Item);

        SelectedItem = selected is not null && Results.Contains(selected)
            ? selected
            : Results.FirstOrDefault();

        OnPropertyChanged(nameof(EmptyMessage));
    }

    private IEnumerable<(CommandPaletteItem Item, int Score)> BuildCommandItems(string query, int limit)
    {
        var matches = new List<(CommandPaletteItem Item, int Score)>();
        foreach (var command in _commands.All)
        {
            if (command.Id is "shell.commandPalette" or "shell.quickOpen" || !command.CanExecute(null))
                continue;

            var title = Keymaps.StripAccessKey(command.Text);
            if (FuzzyMatcher.Score(query, title, command.Id) is not { } score)
                continue;

            matches.Add((new CommandPaletteItem
            {
                Group = CommandPaletteGroup.Commands,
                GroupLabel = Strings.CommandPalette_GroupCommands,
                Title = title,
                ShortcutText = command.GestureText,
                Icon = CommandPaletteIcon.Command,
                Execute = () =>
                {
                    if (command.CanExecute(null))
                        command.Execute(null);
                },
            }, score));
        }

        return matches
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Item.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(limit);
    }

    private IEnumerable<(CommandPaletteItem Item, int Score)> BuildSavedQueryItems(string query, int limit)
    {
        if (_savedQueriesProvider is null || _openSavedQuery is null)
            return [];

        var matches = new List<(CommandPaletteItem Item, int Score)>();
        foreach (var entry in _savedQueriesProvider())
        {
            var subtitle = string.IsNullOrWhiteSpace(entry.Query.Description)
                ? string.Join(", ", entry.Query.Tags)
                : entry.Query.Description;
            if (FuzzyMatcher.Score(query, entry.Query.Title, subtitle) is not { } score)
                continue;

            matches.Add((new CommandPaletteItem
            {
                Group = CommandPaletteGroup.SavedQueries,
                GroupLabel = Strings.CommandPalette_GroupSavedQueries,
                Title = entry.Query.Title,
                Subtitle = subtitle,
                Icon = CommandPaletteIcon.SavedQuery,
                Execute = () => _openSavedQuery(entry),
            }, score));
        }

        return matches
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Item.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(limit);
    }

    private IEnumerable<(CommandPaletteItem Item, int Score)> BuildObjectItems(string query, int limit)
    {
        var matches = new List<(CommandPaletteItem Item, int Score)>();
        var textInfo = CultureInfo.CurrentCulture.TextInfo;

        foreach (var obj in _index.GetCached(_explorer.Databases))
        {
            var kind = textInfo.ToTitleCase(ObjectEditorViewModel.KindName(obj.Type));
            var subtitle = $"{kind} · {obj.Database.Name}";
            if (FuzzyMatcher.Score(query, obj.Name, subtitle) is not { } score)
                continue;

            matches.Add((new CommandPaletteItem
            {
                Group = CommandPaletteGroup.Objects,
                GroupLabel = Strings.CommandPalette_GroupObjects,
                Title = obj.Name,
                Subtitle = subtitle,
                Icon = CommandPaletteIcon.Object,
                Type = obj.Type,
                Execute = () => _openObject(obj.Database, obj.Type, obj.Name),
            }, score));
        }

        return matches
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Item.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(limit);
    }

    private IEnumerable<(CommandPaletteItem Item, int Score)> BuildConnectionItems(string query, int limit)
    {
        var matches = new List<(CommandPaletteItem Item, int Score)>();
        foreach (var saved in _saved.Items)
        {
            var node = _explorer.Databases.FirstOrDefault(d => d.Saved?.Id == saved.Id);
            var isConnected = node?.IsConnected == true;
            var location = saved.IsLocal
                ? Strings.Explorer_Local
                : string.Create(CultureInfo.InvariantCulture, $"{saved.Host}:{saved.Port}");
            var status = isConnected ? Strings.CommandPalette_Connected : Strings.CommandPalette_Saved;
            var subtitle = $"{location} · {status}";

            if (FuzzyMatcher.Score(query, saved.Name, subtitle) is not { } score)
                continue;

            matches.Add((new CommandPaletteItem
            {
                Group = CommandPaletteGroup.Connections,
                GroupLabel = Strings.CommandPalette_GroupConnections,
                Title = saved.Name,
                Subtitle = subtitle,
                Icon = isConnected ? CommandPaletteIcon.DatabaseConnected : CommandPaletteIcon.DatabaseSaved,
                Execute = () =>
                {
                    if (isConnected && node is not null)
                        _focusDatabase(node);
                    else
                        _openSaved(saved);
                },
            }, score));
        }

        return matches
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Item.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(limit);
    }

    private IEnumerable<(CommandPaletteItem Item, int Score)> BuildRecentItems(string query, int limit)
    {
        var matches = new List<(CommandPaletteItem Item, int Score)>();
        foreach (var recent in _recent.Items)
        {
            if (IsDuplicateOfSaved(recent))
                continue;

            if (FuzzyMatcher.Score(query, recent.Name, recent.Location) is not { } score)
                continue;

            matches.Add((new CommandPaletteItem
            {
                Group = CommandPaletteGroup.Recent,
                GroupLabel = Strings.CommandPalette_GroupRecent,
                Title = recent.Name,
                Subtitle = recent.Location,
                Icon = CommandPaletteIcon.Recent,
                Execute = () => _openRecent(recent),
            }, score));
        }

        return matches
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Item.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(limit);
    }

    private bool IsDuplicateOfSaved(RecentConnection recent) =>
        _saved.Items.Any(saved =>
            recent.SavedConnectionId == saved.Id
            || (saved.IsLocal == recent.IsLocal
                && string.Equals(saved.Host, recent.Host, StringComparison.OrdinalIgnoreCase)
                && saved.Port == recent.Port
                && string.Equals(saved.Database, recent.Database, StringComparison.OrdinalIgnoreCase)));
}
