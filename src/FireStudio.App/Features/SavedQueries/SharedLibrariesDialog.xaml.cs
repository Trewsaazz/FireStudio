using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Resources;
using FireStudio.App.Shell;

namespace FireStudio.App.Features.SavedQueries;

public sealed partial class SharedLibraryItemViewModel : ObservableObject
{
    public SharedLibraryItemViewModel(SharedLibraryConfig config)
    {
        Id = config.Id;
        Name = config.Name;
        FolderPath = config.FolderPath;
        IsReadOnly = config.IsReadOnly;
    }

    public Guid Id { get; }

    [ObservableProperty]
    public partial string Name { get; set; }

    public string FolderPath { get; }

    [ObservableProperty]
    public partial bool IsReadOnly { get; set; }

    public SharedLibraryConfig ToConfig() => new(Id, string.IsNullOrWhiteSpace(Name) ? Path.GetFileName(FolderPath) : Name.Trim(), FolderPath, IsReadOnly);
}

public sealed partial class SharedLibrariesDialogViewModel : ObservableObject
{
    private readonly IDialogService _dialogs;

    public SharedLibrariesDialogViewModel(IReadOnlyList<SharedLibraryConfig> existing, IDialogService dialogs)
    {
        _dialogs = dialogs;
        foreach (var item in existing)
            Libraries.Add(new SharedLibraryItemViewModel(item));
    }

    public ObservableCollection<SharedLibraryItemViewModel> Libraries { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveLibraryCommand))]
    public partial SharedLibraryItemViewModel? SelectedLibrary { get; set; }

    public bool IsEmpty => Libraries.Count == 0;

    [RelayCommand]
    private void AddLibrary()
    {
        var folder = _dialogs.PickFolder(Strings.SavedQueries_PickSharedFolder);
        if (string.IsNullOrWhiteSpace(folder))
            return;

        if (Libraries.Any(l => string.Equals(l.FolderPath, folder, StringComparison.OrdinalIgnoreCase)))
            return;

        var name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(name))
            name = folder;

        var item = new SharedLibraryItemViewModel(new SharedLibraryConfig(Guid.NewGuid(), name, folder));
        Libraries.Add(item);
        SelectedLibrary = item;
        OnPropertyChanged(nameof(IsEmpty));
    }

    private bool CanRemoveLibrary() => SelectedLibrary is not null;

    [RelayCommand(CanExecute = nameof(CanRemoveLibrary))]
    private void RemoveLibrary()
    {
        if (SelectedLibrary is null)
            return;
        Libraries.Remove(SelectedLibrary);
        SelectedLibrary = Libraries.FirstOrDefault();
        OnPropertyChanged(nameof(IsEmpty));
    }

    public IReadOnlyList<SharedLibraryConfig> BuildConfigs() =>
        Libraries.Select(l => l.ToConfig()).ToList();
}

public partial class SharedLibrariesDialog : Window
{
    public SharedLibrariesDialog(SharedLibrariesDialogViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private void OnOkClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
