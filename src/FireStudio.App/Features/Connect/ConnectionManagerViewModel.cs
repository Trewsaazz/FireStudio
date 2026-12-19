using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Resources;
using FireStudio.App.Shell;

namespace FireStudio.App.Features.Connect;

public enum ProfileFilter { All, Favorites, Connected }

public sealed record ConnectionProfileItem(SavedConnection Profile, ActiveConnection? ActiveConnection, string LastUsed)
{
    public bool IsConnected => ActiveConnection is not null;
    public string Name => Profile.Name;
    public string Folder => string.IsNullOrWhiteSpace(Profile.Folder) ? Strings.Connect_Ungrouped : Profile.Folder;
    public string Location => Profile.IsLocal ? Strings.Explorer_Local : $"{Profile.Host}:{Profile.Port}";
    public string Detail => $"{Location} · {Profile.Database}";
    public string Environment => Profile.IsProduction ? Strings.Connect_EnvironmentProduction : Profile.Environment switch
    {
        ConnectionEnvironment.Development => Strings.Connect_EnvironmentDevelopment,
        ConnectionEnvironment.Testing => Strings.Connect_EnvironmentTesting,
        ConnectionEnvironment.Staging => Strings.Connect_EnvironmentStaging,
        ConnectionEnvironment.Production => Strings.Connect_EnvironmentProduction,
        _ => Strings.Connect_EnvironmentUnspecified,
    };
    public string Status => ActiveConnection?.Session.Details.ServerVersion ?? Strings.Explorer_NotConnected;
    public string? ColorTag => Profile.EffectiveColorTag;
}

// The manager edits drafts; the shared coordinator remains the owner of the actual connect workflow.
public sealed partial class ConnectionManagerViewModel : ObservableObject, IDisposable
{
    private readonly SavedConnections _saved;
    private readonly ConnectionManager _connections;
    private readonly RecentConnections _recent;
    private readonly ConnectionCoordinator _coordinator;
    private readonly IDatabaseConnector _connector;
    private readonly ICredentialProtector _protector;
    private readonly IDialogService _dialogs;
    private Guid? _editingId;
    private ActiveConnection? _unsavedOpen;
    private bool _refreshing;

    public ConnectionManagerViewModel(SavedConnections saved, ConnectionManager connections, RecentConnections recent,
        ConnectionCoordinator coordinator, IDatabaseConnector connector, ICredentialProtector protector, IDialogService dialogs)
    {
        _saved = saved;
        _connections = connections;
        _recent = recent;
        _coordinator = coordinator;
        _connector = connector;
        _protector = protector;
        _dialogs = dialogs;
        SetEditor(_saved.Items.OrderByDescending(c => c.IsFavorite).ThenByDescending(c => LastUsedOf(c)?.LastUsed).FirstOrDefault());
        _saved.Added += OnProfilesChanged;
        _saved.Removed += OnProfilesChanged;
        _saved.Updated += OnProfilesChanged;
        _connections.Added += OnConnectionsChanged;
        _connections.Removed += OnConnectionsChanged;
        RefreshProfiles();
    }

    public IReadOnlyList<Choice<ProfileFilter>> Filters { get; } =
    [
        new(ProfileFilter.All, Strings.Connect_AllProfiles),
        new(ProfileFilter.Favorites, Strings.Connect_Favorites),
        new(ProfileFilter.Connected, Strings.Connect_ConnectedProfiles),
    ];

    [ObservableProperty]
    public partial string Search { get; set; } = string.Empty;
    [ObservableProperty]
    public partial ProfileFilter Filter { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProfiles))]
    public partial IReadOnlyList<ConnectionProfileItem> Profiles { get; private set; } = [];
    [ObservableProperty]
    public partial ConnectionProfileItem? SelectedProfile { get; set; }
    [ObservableProperty]
    public partial ConnectDialogViewModel Editor { get; private set; } = null!;
    [ObservableProperty]
    public partial bool HasUnsavedChanges { get; private set; }
    [ObservableProperty]
    public partial string? Notice { get; private set; }

    public ActiveConnection? LastConnection { get; private set; }
    public bool HasProfiles => Profiles.Count > 0;
    public bool CanNavigate => Editor is not null && !Editor.IsBusy;
    public bool IsConnected => Active is not null;
    public bool CanEdit => CanNavigate && !IsConnected;
    public string ProfileCount => string.Format(CultureInfo.CurrentCulture, Strings.Connect_ProfileCount, _saved.Items.Count);
    public string ActiveCount => string.Format(CultureInfo.CurrentCulture, Strings.Connect_ActiveCount, _connections.Connections.Count);
    public string FavoriteAction => CurrentProfile?.IsFavorite == true ? Strings.Connect_Unfavorite : Strings.Connect_Favorite;
    public string ProfileTitle => string.IsNullOrWhiteSpace(Editor.ConnectionName) ? Strings.Connect_NewConnection : Editor.ConnectionName;
    public string? ActiveSummary => Active is { } active ? string.Format(CultureInfo.CurrentCulture, Strings.Connect_ActiveDetails,
        active.Session.Details.ServerVersion, active.Session.Details.OdsMajor, active.Session.Details.OdsMinor, active.Session.Details.SqlDialect) : null;
    private SavedConnection? CurrentProfile => _editingId is { } id ? _saved.Find(id) : null;
    private ActiveConnection? Active => _editingId is { } id ? _connections.FindBySavedConnection(id)
        : _unsavedOpen is { } open && _connections.Connections.Contains(open) ? open : null;

    partial void OnSearchChanged(string value) => RefreshProfiles();
    partial void OnFilterChanged(ProfileFilter value) => RefreshProfiles();

    partial void OnSelectedProfileChanged(ConnectionProfileItem? oldValue, ConnectionProfileItem? newValue)
    {
        if (_refreshing || newValue is null || newValue.Profile.Id == _editingId)
            return;
        if (CanNavigate && ConfirmDiscard())
            SetEditor(newValue.Profile);
        else
        {
            _refreshing = true;
            SelectedProfile = oldValue;
            _refreshing = false;
        }
    }

    private RecentConnection? LastUsedOf(SavedConnection profile) =>
        _recent.Items.FirstOrDefault(c => c.SavedConnectionId == profile.Id);

    private void RefreshProfiles()
    {
        if (Editor is null)
            return;
        _refreshing = true;
        try
        {
            var search = Search.Trim();
            Profiles = _saved.Items.Select(profile => new ConnectionProfileItem(profile,
                    _connections.FindBySavedConnection(profile.Id),
                    LastUsedOf(profile) is { } recent ? $"{Strings.Connect_LastUsed} · {recent.LastUsed.LocalDateTime.ToString("g", CultureInfo.CurrentCulture)}" : Strings.Connect_NeverUsed))
                .Where(item => Filter != ProfileFilter.Favorites || item.Profile.IsFavorite)
                .Where(item => Filter != ProfileFilter.Connected || item.IsConnected)
                .Where(item => search.Length == 0 || new[] { item.Name, item.Detail, item.Folder, item.Environment,
                    item.Profile.User, item.Profile.Ssh?.Host }.Any(value => value?.Contains(search, StringComparison.OrdinalIgnoreCase) == true))
                .OrderByDescending(item => item.Profile.IsFavorite)
                .ThenBy(item => item.Folder, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            SelectedProfile = Profiles.FirstOrDefault(item => item.Profile.Id == _editingId);
        }
        finally { _refreshing = false; }
        NotifyState();
    }

    private void SetEditor(SavedConnection? profile, bool isSaved = true)
    {
        if (Editor is not null)
            Editor.PropertyChanged -= OnEditorChanged;
        _editingId = isSaved ? profile?.Id : null;
        _unsavedOpen = null;
        var editor = new ConnectDialogViewModel(_connector, _protector) { SaveConnection = true };
        if (profile is not null)
            editor.LoadFrom(profile, isSaved);
        Editor = editor;
        editor.PropertyChanged += OnEditorChanged;
        HasUnsavedChanges = false;
        Notice = null;
        RefreshProfiles();
    }

    private void OnEditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ConnectDialogViewModel.ConnectionName) or nameof(ConnectDialogViewModel.IsLocal)
            or nameof(ConnectDialogViewModel.Host) or nameof(ConnectDialogViewModel.Port) or nameof(ConnectDialogViewModel.Database)
            or nameof(ConnectDialogViewModel.User) or nameof(ConnectDialogViewModel.Password) or nameof(ConnectDialogViewModel.Role)
            or nameof(ConnectDialogViewModel.Charset) or nameof(ConnectDialogViewModel.IsReadOnly) or nameof(ConnectDialogViewModel.IsProduction)
            or nameof(ConnectDialogViewModel.SaveConnection) or nameof(ConnectDialogViewModel.RememberPassword) or nameof(ConnectDialogViewModel.Folder)
            or nameof(ConnectDialogViewModel.SelectedColor) or nameof(ConnectDialogViewModel.Environment) or nameof(ConnectDialogViewModel.IsFavorite)
            or nameof(ConnectDialogViewModel.WireEncryption) or nameof(ConnectDialogViewModel.AuthClient) or nameof(ConnectDialogViewModel.ConnectionTimeoutSeconds)
            or nameof(ConnectDialogViewModel.SshEnabled) or nameof(ConnectDialogViewModel.SshHost) or nameof(ConnectDialogViewModel.SshPort)
            or nameof(ConnectDialogViewModel.SshUser) or nameof(ConnectDialogViewModel.SshKeyFile) or nameof(ConnectDialogViewModel.SshSecret)
            or nameof(ConnectDialogViewModel.SshFingerprint) or nameof(ConnectDialogViewModel.RememberSshSecret))
            HasUnsavedChanges = true;
        NotifyState();
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(CanNavigate));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(ProfileCount));
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(FavoriteAction));
        OnPropertyChanged(nameof(ProfileTitle));
        OnPropertyChanged(nameof(ActiveSummary));
        NewProfileCommand.NotifyCanExecuteChanged();
        SaveProfileCommand.NotifyCanExecuteChanged();
        ConnectCommand.NotifyCanExecuteChanged();
        DisconnectCommand.NotifyCanExecuteChanged();
        DuplicateCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
        ToggleFavoriteCommand.NotifyCanExecuteChanged();
        ImportCommand.NotifyCanExecuteChanged();
        ExportCommand.NotifyCanExecuteChanged();
    }

    private void OnProfilesChanged(object? sender, SavedConnection item) => RefreshProfiles();
    private void OnConnectionsChanged(object? sender, ActiveConnection item) => RefreshProfiles();

    internal bool ConfirmDiscard() => !HasUnsavedChanges || _dialogs.Confirm(Strings.Connect_Manager, Strings.Connect_DiscardProfileChanges);

    [RelayCommand(CanExecute = nameof(CanNavigate))]
    private void NewProfile()
    {
        if (ConfirmDiscard())
            SetEditor(null);
    }

    private bool CanSaveProfile() => CanEdit && !string.IsNullOrWhiteSpace(Editor.Database);

    [RelayCommand(CanExecute = nameof(CanSaveProfile))]
    private void SaveProfile()
    {
        if (!Editor.ValidateProfile())
            return;
        var profile = Editor.BuildProfile();
        try
        {
            if (_saved.Find(profile.Id) is null)
                _saved.Add(profile);
            else
                _saved.Update(profile);
            _editingId = profile.Id;
            Editor.MarkSaved(profile);
            HasUnsavedChanges = false;
            Notice = Strings.Connect_ProfileSaved;
            RefreshProfiles();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Editor.ErrorMessage = ex.Message; }
    }

    [RelayCommand(CanExecute = nameof(CanSaveProfile))]
    private async Task ConnectAsync()
    {
        var editor = Editor;
        await editor.ConnectCommand.ExecuteAsync(null);
        if (editor.Session is { } session)
        {
            try { AcceptConnection(session, editor.CreateSavedConnection() ?? CurrentProfile); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { editor.ErrorMessage = ex.Message; }
        }
    }

    internal void AcceptConnection(IDatabaseSession session, SavedConnection? profile)
    {
        LastConnection = _coordinator.Adopt(session, profile);
        if (profile is not null)
        {
            _editingId = profile.Id;
            Editor.MarkSaved(profile);
        }
        else
        {
            _unsavedOpen = LastConnection;
        }
        HasUnsavedChanges = false;
        Notice = Strings.Connect_ProfileConnected;
        RefreshProfiles();
    }

    private bool CanDisconnect() => CanNavigate && IsConnected;

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private async Task DisconnectAsync()
    {
        if (Active is not { } active)
            return;
        if (_connections.ConfirmDisconnect is { } confirm && !await confirm(active))
            return;
        _connections.Disconnect(active);
        if (LastConnection == active)
            LastConnection = null;
        _unsavedOpen = null;
        RefreshProfiles();
    }

    private bool HasSavedProfile() => CanNavigate && CurrentProfile is not null;

    [RelayCommand(CanExecute = nameof(HasSavedProfile))]
    private void Duplicate()
    {
        if (CurrentProfile is not { } profile || !ConfirmDiscard())
            return;
        var name = string.Format(CultureInfo.CurrentCulture, Strings.Connect_DuplicateName, profile.Name);
        var unique = name;
        for (var i = 2; _saved.Items.Any(c => c.Name.Equals(unique, StringComparison.OrdinalIgnoreCase)); i++)
            unique = $"{name} ({i})";
        SetEditor(profile with { Name = unique, ProtectedPassword = null, IsFavorite = false,
            Ssh = profile.Ssh is { } ssh ? ssh with { ProtectedSecret = null } : null }, isSaved: false);
        HasUnsavedChanges = true;
    }

    [RelayCommand(CanExecute = nameof(HasSavedProfile))]
    private void Remove()
    {
        if (CurrentProfile is not { } profile || !_dialogs.Confirm(Strings.Connect_RemoveProfile,
            string.Format(CultureInfo.CurrentCulture, Strings.Connect_RemoveProfilePrompt, profile.Name)))
            return;
        try { _saved.Remove(profile); SetEditor(null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Editor.ErrorMessage = ex.Message; }
    }

    [RelayCommand(CanExecute = nameof(HasSavedProfile))]
    private void ToggleFavorite()
    {
        if (CurrentProfile is not { } profile)
            return;
        var dirty = HasUnsavedChanges;
        var updated = profile with { IsFavorite = !profile.IsFavorite };
        try
        {
            _saved.Update(updated);
            Editor.IsFavorite = updated.IsFavorite;
            HasUnsavedChanges = dirty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Editor.ErrorMessage = ex.Message; }
    }

    [RelayCommand(CanExecute = nameof(CanNavigate))]
    private void Import()
    {
        var path = _dialogs.PickFileToOpen(Strings.Command_ImportConnections, "JSON (*.json)|*.json");
        if (path is null)
            return;
        try
        {
            var summary = SavedConnectionsTransfer.ImportFromFile(path, _saved);
            Notice = string.Format(CultureInfo.CurrentCulture, Strings.Connections_Imported, summary.Added, summary.Skipped, summary.Renamed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { Notice = ex.Message; }
    }

    [RelayCommand(CanExecute = nameof(CanNavigate))]
    private void Export()
    {
        var path = _dialogs.PickFileToSave(Strings.Command_ExportConnections, "firestudio-connections.json", "JSON (*.json)|*.json");
        if (path is null)
            return;
        try
        {
            SavedConnectionsTransfer.ExportToFile(path, _saved.Items);
            Notice = string.Format(CultureInfo.CurrentCulture, Strings.Connections_Exported, _saved.Items.Count, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Notice = ex.Message; }
    }

    public void Dispose()
    {
        _saved.Added -= OnProfilesChanged;
        _saved.Removed -= OnProfilesChanged;
        _saved.Updated -= OnProfilesChanged;
        _connections.Added -= OnConnectionsChanged;
        _connections.Removed -= OnConnectionsChanged;
        Editor.PropertyChanged -= OnEditorChanged;
    }
}
