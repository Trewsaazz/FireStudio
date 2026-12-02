using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Dependencies;

// The object whose dependencies the panel shows.
public sealed record DependencySubject(ActiveConnection Connection, string DatabaseName, DatabaseObjectType Type, string Name, string Parent);

// Dependencies panel: what the object selected in the explorer uses, and what uses it. Opening an
// entry shows that object's dependencies instead, and Back returns.
public sealed partial class DependenciesViewModel : ToolViewModel
{
    private readonly Stack<DependencySubject> _back = [];

    // Counts loads, so a slow one that finishes after a newer one started is ignored.
    private int _load;

    // What the explorer selected while the panel was hidden; shown when it opens.
    private DependencySubject? _pending;

    public DependenciesViewModel(ConnectionManager connections)
        : base("dependencies", Strings.Dependencies_Title, ToolLocation.Bottom)
    {
        connections.Removed += (_, connection) => Forget(connection);
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsVisible) && IsVisible)
                OnShown();
        };
    }

    public ObservableCollection<DependencyRow> Uses { get; } = [];

    public ObservableCollection<DependencyRow> UsedBy { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSubject), nameof(Header), nameof(Caption))]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    public partial DependencySubject? Subject { get; private set; }

    public bool HasSubject => Subject is not null;

    // The object's name, with the table of a trigger or index: "ORDERS_BI (ORDERS)".
    public string Header => Subject is null ? string.Empty : DependencyRow.NameWithParent(Subject.Name, Subject.Parent);

    // "Table · employee.fdb".
    public string Caption => Subject is null
        ? string.Empty
        : string.Format(CultureInfo.CurrentCulture, Strings.Editor_Caption,
            CultureInfo.CurrentCulture.TextInfo.ToTitleCase(ObjectEditorViewModel.KindName(Subject.Type)), Subject.DatabaseName);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLists))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLists))]
    public partial string? ErrorMessage { get; private set; }

    // Whether the two lists are shown: there is an object, read without error.
    public bool ShowsLists => HasSubject && ErrorMessage is null;

    public bool UsesNothing => ShowsLists && !IsLoading && Uses.Count == 0;

    public bool UsedByNothing => ShowsLists && !IsLoading && UsedBy.Count == 0;

    // "Uses (3)".
    public string UsesTitle => string.Format(CultureInfo.CurrentCulture, Strings.Dependencies_Uses, Uses.Count);

    public string UsedByTitle => string.Format(CultureInfo.CurrentCulture, Strings.Dependencies_UsedBy, UsedBy.Count);

    public bool CanGoBack => _back.Count > 0;

    // Follows the explorer: shows the selected object now if the panel is open, or once it opens.
    // A new object from the explorer starts a new history.
    public Task FollowAsync(DependencySubject subject)
    {
        if (subject == Subject)
            return Task.CompletedTask;
        if (!IsVisible)
        {
            _pending = subject;
            return Task.CompletedTask;
        }
        return ShowAsync(subject);
    }

    // Shows an object's dependencies, as asked from the explorer's menu.
    public Task ShowAsync(DependencySubject subject)
    {
        _pending = null;
        _back.Clear();
        OnPropertyChanged(nameof(CanGoBack));
        GoBackCommand.NotifyCanExecuteChanged();
        return LoadAsync(subject);
    }

    // Opening the panel shows what the explorer selected while it was hidden.
    private void OnShown()
    {
        if (_pending is { } pending)
            _ = ShowAsync(pending);
    }

    // Shows the dependencies of an entry in either list, remembering this object for Back.
    [RelayCommand]
    private async Task OpenAsync(DependencyRow? row)
    {
        if (row is null || Subject is not { } current)
            return;
        _back.Push(current);
        OnPropertyChanged(nameof(CanGoBack));
        GoBackCommand.NotifyCanExecuteChanged();
        await LoadAsync(current with { Type = row.Type, Name = row.Name, Parent = row.Parent });
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private async Task GoBackAsync()
    {
        if (!_back.TryPop(out var previous))
            return;
        OnPropertyChanged(nameof(CanGoBack));
        GoBackCommand.NotifyCanExecuteChanged();
        await LoadAsync(previous);
    }

    [RelayCommand(CanExecute = nameof(HasSubject))]
    private Task RefreshAsync() => Subject is { } subject ? LoadAsync(subject) : Task.CompletedTask;

    private async Task LoadAsync(DependencySubject subject)
    {
        var load = ++_load;
        Subject = subject;
        ErrorMessage = null;
        IsLoading = true;
        Uses.Clear();
        UsedBy.Clear();
        ListsChanged();
        try
        {
            var dependencies = await subject.Connection.Session.GetDependenciesAsync(subject.Type, subject.Name);
            if (load != _load)
                return;
            foreach (var dependency in dependencies.Uses)
                Uses.Add(new DependencyRow(dependency, usedBy: false));
            foreach (var dependency in dependencies.UsedBy)
                UsedBy.Add(new DependencyRow(dependency, usedBy: true));
        }
        catch (CoreException ex)
        {
            if (load == _load)
                ErrorMessage = ex.Message;
        }
        finally
        {
            if (load == _load)
            {
                IsLoading = false;
                ListsChanged();
            }
        }
    }

    private void ListsChanged()
    {
        OnPropertyChanged(nameof(UsesTitle));
        OnPropertyChanged(nameof(UsedByTitle));
        OnPropertyChanged(nameof(UsesNothing));
        OnPropertyChanged(nameof(UsedByNothing));
    }

    // Clears the panel when the database it shows is disconnected.
    private void Forget(ActiveConnection connection)
    {
        if (_pending?.Connection == connection)
            _pending = null;
        if (Subject?.Connection != connection)
            return;

        _load++;
        _back.Clear();
        Subject = null;
        ErrorMessage = null;
        IsLoading = false;
        Uses.Clear();
        UsedBy.Clear();
        OnPropertyChanged(nameof(CanGoBack));
        GoBackCommand.NotifyCanExecuteChanged();
        ListsChanged();
    }
}

// One entry in either list: the object, and how the dependency arises.
public sealed class DependencyRow(DependencyInfo info, bool usedBy)
{
    public DependencyInfo Info { get; } = info;

    public DatabaseObjectType Type => Info.Type;

    public string Name => Info.Name;

    public string Parent => Info.Parent ?? string.Empty;

    public string DisplayName => NameWithParent(Name, Parent);

    // How it depends, in the panel's terms: "foreign key FK_ORDERS_COUNTRY (CODE)", "uses AMOUNT, ID".
    public string Detail { get; } = Describe(info, usedBy);

    public static string NameWithParent(string name, string? parent) =>
        string.IsNullOrEmpty(parent) ? name : $"{name} ({parent})";

    // usedBy: the row's object depends on the panel's; otherwise the panel's object depends on it.
    public static string Describe(DependencyInfo info, bool usedBy)
    {
        var parts = info.Parts is { Count: > 0 } list ? string.Join(", ", list) : null;
        var uses = parts is null
            ? null
            : string.Format(CultureInfo.CurrentCulture,
                info.Type == DatabaseObjectType.Package ? Strings.Dependencies_Calls : Strings.Dependencies_UsesParts, parts);

        string Format(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

        string? kind = info.Kind switch
        {
            DependencyKind.ForeignKey => parts is null ? Format(Strings.Dependencies_ForeignKey, info.Via)
                : Format(Strings.Dependencies_ForeignKeyColumns, info.Via, parts),
            DependencyKind.Column => Format(Strings.Dependencies_Column, info.Via),
            DependencyKind.CheckConstraint => Format(Strings.Dependencies_Check, info.Via),
            DependencyKind.ComputedColumn => Format(Strings.Dependencies_Computed, info.Via),
            DependencyKind.Trigger => usedBy ? Strings.Dependencies_TriggerOnIt : Strings.Dependencies_ItsTable,
            DependencyKind.Index => usedBy ? Strings.Dependencies_IndexOnIt : Strings.Dependencies_ItsTable,
            _ => null,
        };

        // Foreign keys name their columns already; the rest add the columns they use.
        if (info.Kind == DependencyKind.ForeignKey)
            return kind!;
        if (kind is null)
            return uses ?? string.Empty;
        return uses is null ? kind : $"{kind} · {uses}";
    }
}
