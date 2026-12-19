using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.ObjectEditor;

public sealed partial class ObjectHistoryViewModel : ObservableObject
{
    private readonly string _databaseKey;
    private readonly DatabaseObjectType _objectType;
    private readonly string _objectName;
    private readonly string _currentDdl;
    private readonly ObjectVersionHistoryStore _store;
    private readonly Action<string> _copyText;
    private readonly Action<string> _openInSqlTab;

    public ObjectHistoryViewModel(
        string databaseKey,
        string databaseName,
        DatabaseObjectType objectType,
        string objectName,
        string currentDdl,
        ObjectVersionHistoryStore store,
        Action<string> copyText,
        Action<string> openInSqlTab)
    {
        _databaseKey = databaseKey;
        DatabaseName = databaseName;
        _objectType = objectType;
        _objectName = objectName;
        _currentDdl = currentDdl;
        _store = store;
        _copyText = copyText;
        _openInSqlTab = openInSqlTab;

        Snapshots = new ObservableCollection<ObjectVersionSnapshot>(_store.List(_databaseKey, _objectType, _objectName));
        SelectedSnapshot = Snapshots.FirstOrDefault();
        RefreshDiff();
    }

    public string DatabaseName { get; }

    public string HeaderTitle => string.Format(
        CultureInfo.CurrentCulture,
        Strings.ObjectHistory_DialogTitle,
        _objectName,
        DatabaseName);

    public ObservableCollection<ObjectVersionSnapshot> Snapshots { get; }

    public bool HasSnapshots => Snapshots.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(CopySnapshotCommand), nameof(RestoreToSqlTabCommand))]
    public partial ObjectVersionSnapshot? SelectedSnapshot { get; set; }

    public bool HasSelection => SelectedSnapshot is not null;

    [ObservableProperty]
    public partial bool ShowOnlyDifferences { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<TextDiffLine> DiffLines { get; private set; } = [];

    [ObservableProperty]
    public partial string DiffSummary { get; private set; } = string.Empty;

    partial void OnSelectedSnapshotChanged(ObjectVersionSnapshot? value) => RefreshDiff();

    partial void OnShowOnlyDifferencesChanged(bool value) => RefreshDiff();

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void CopySnapshot()
    {
        if (SelectedSnapshot is { } snapshot)
            _copyText(snapshot.DdlScript);
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void RestoreToSqlTab()
    {
        if (SelectedSnapshot is { } snapshot)
            _openInSqlTab(snapshot.DdlScript);
    }

    [RelayCommand(CanExecute = nameof(HasSnapshots))]
    private void ClearHistory()
    {
        _store.Clear(_databaseKey, _objectType, _objectName);
        Snapshots.Clear();
        SelectedSnapshot = null;
        OnPropertyChanged(nameof(HasSnapshots));
        ClearHistoryCommand.NotifyCanExecuteChanged();
        RefreshDiff();
    }

    private void RefreshDiff()
    {
        if (SelectedSnapshot is null)
        {
            DiffLines = [];
            DiffSummary = Strings.ObjectHistory_NoSnapshots;
            return;
        }

        var all = TextLineDiff.Compare(SelectedSnapshot.DdlScript, _currentDdl);
        var (added, removed, unchanged) = TextLineDiff.Summarize(all);
        DiffSummary = string.Format(CultureInfo.CurrentCulture, Strings.SqlCompare_SummaryFormat, added, removed, unchanged);
        DiffLines = ShowOnlyDifferences
            ? all.Where(l => l.Kind != TextDiffKind.Unchanged).ToList()
            : all;
    }
}
