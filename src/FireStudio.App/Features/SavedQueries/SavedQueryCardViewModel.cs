using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Resources;

namespace FireStudio.App.Features.SavedQueries;

public sealed partial class SavedQueryParameterViewModel : ObservableObject
{
    private readonly Action _onCommit;

    public SavedQueryParameterViewModel(SavedQueryParameter model, bool isReadOnly, Action onCommit)
    {
        Name = model.Name;
        DisplayName = ":" + model.Name;
        Description = model.Description;
        TypeHint = model.TypeHint;
        DefaultValue = model.DefaultValue;
        IsReadOnly = isReadOnly;
        _onCommit = onCommit;
    }

    public string Name { get; }
    public string DisplayName { get; }
    public bool IsReadOnly { get; }
    public bool IsEditable => !IsReadOnly;

    [ObservableProperty]
    public partial string Description { get; set; }

    [ObservableProperty]
    public partial string TypeHint { get; set; }

    [ObservableProperty]
    public partial string DefaultValue { get; set; }

    public SavedQueryParameter ToModel() => new(Name, Description.Trim(), TypeHint.Trim(), DefaultValue);

    [RelayCommand]
    private void Commit()
    {
        if (!IsReadOnly)
            _onCommit();
    }
}

public sealed partial class SavedQueryCardViewModel : ObservableObject
{
    private readonly SavedQueriesViewModel _owner;

    public SavedQueryCardViewModel(
        SavedQueriesViewModel owner,
        SavedQueryEntry entry,
        SavedQueryLocalState localState,
        string scopeLabel)
    {
        _owner = owner;
        Entry = entry;
        LocalState = localState;
        ScopeLabel = scopeLabel;

        var query = entry.Query;
        Title = query.Title;
        Description = query.Description;
        Folder = query.Folder;
        EditableSql = query.Sql;
        IsPinned = entry.Source == SavedQuerySourceKind.Local
            ? query.IsPinned
            : localState.PinnedOverride ?? query.IsPinned;
        Tags = new ObservableCollection<string>(query.Tags);
        Parameters = new ObservableCollection<SavedQueryParameterViewModel>(
            query.Parameters.Select(p => new SavedQueryParameterViewModel(p, entry.IsReadOnly, CommitParameters)));
    }

    public SavedQueryEntry Entry { get; }

    public SavedQueryLocalState LocalState { get; }

    public string QueryKey => Entry.QueryKey;

    public SavedQuerySourceKind Source => Entry.Source;

    public SavedQuerySafetyKind Safety => Entry.Safety;

    public bool IsReadOnly => Entry.IsReadOnly;

    public bool IsEditable => !Entry.IsReadOnly;

    public bool CanDelete => !Entry.IsReadOnly;

    public bool CanMultiDbRun => Entry.Safety == SavedQuerySafetyKind.ReadOnly;

    public bool ShowSafetyBadge => Entry.Safety != SavedQuerySafetyKind.ReadOnly;

    public bool IsDestructive => Entry.Safety == SavedQuerySafetyKind.Destructive;

    public string SafetyLabel => Entry.Safety switch
    {
        SavedQuerySafetyKind.Write => Strings.SavedQueries_SafetyWrite,
        SavedQuerySafetyKind.Destructive => Strings.SavedQueries_SafetyDestructive,
        _ => string.Empty,
    };

    public string SourceLabel => Entry.Source switch
    {
        SavedQuerySourceKind.BuiltIn => Strings.SavedQueries_SourceStarterPack,
        SavedQuerySourceKind.SharedFolder => Entry.LibraryName ?? Strings.SavedQueries_SourceShared,
        _ => Strings.SavedQueries_SourceLocal,
    };

    public string ScopeLabel { get; }

    public string Folder { get; }

    public bool HasFolder => !string.IsNullOrEmpty(Folder);

    public ObservableCollection<string> Tags { get; }

    public bool HasTags => Tags.Count > 0;

    public ObservableCollection<SavedQueryParameterViewModel> Parameters { get; }

    public bool HasParameters => Parameters.Count > 0;

    public bool HasRevisions => (LocalState.Revisions?.Count ?? 0) > 0;

    public string UsageSummary
    {
        get
        {
            if (LocalState.RunCount <= 0)
                return string.Empty;
            var last = LocalState.LastRunUtc?.ToLocalTime().ToString("d", CultureInfo.CurrentCulture) ?? "";
            return string.Format(CultureInfo.CurrentCulture, Strings.SavedQueries_UsageSummary, LocalState.RunCount, last);
        }
    }

    public string SqlPreview
    {
        get
        {
            var lines = Entry.Query.Sql
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Split('\n');
            if (lines.Length <= 5)
                return Entry.Query.Sql;
            return string.Join(Environment.NewLine, lines.Take(5)) + Environment.NewLine + "…";
        }
    }

    [ObservableProperty]
    public partial string Title { get; set; }

    [ObservableProperty]
    public partial string Description { get; set; }

    [ObservableProperty]
    public partial string NewTagText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsPinned { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpandSqlButtonText))]
    public partial bool IsSqlExpanded { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveSqlCommand), nameof(RevertSqlCommand))]
    public partial string EditableSql { get; set; }

    public string ExpandSqlButtonText => IsSqlExpanded
        ? Strings.SavedQueries_HideSql
        : IsEditable
            ? Strings.SavedQueries_EditSql
            : Strings.SavedQueries_ViewSql;

    public string PinToolTip => IsPinned ? Strings.SavedQueries_Unpin : Strings.SavedQueries_Pin;

    private bool HasSqlChanges => IsEditable && !string.Equals(EditableSql, Entry.Query.Sql, StringComparison.Ordinal);

    [RelayCommand]
    private void CommitTitle()
    {
        if (IsReadOnly)
        {
            Title = Entry.Query.Title;
            return;
        }

        var trimmed = Title.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            Title = Entry.Query.Title;
            return;
        }

        Title = trimmed;
        if (!string.Equals(trimmed, Entry.Query.Title, StringComparison.Ordinal))
            _owner.UpdateQuery(Entry, Entry.Query with { Title = trimmed, UpdatedUtc = DateTimeOffset.UtcNow });
    }

    [RelayCommand]
    private void RevertTitle() => Title = Entry.Query.Title;

    [RelayCommand]
    private void CommitDescription()
    {
        if (IsReadOnly)
        {
            Description = Entry.Query.Description;
            return;
        }

        var trimmed = Description.Trim();
        Description = trimmed;
        if (!string.Equals(trimmed, Entry.Query.Description, StringComparison.Ordinal))
            _owner.UpdateQuery(Entry, Entry.Query with { Description = trimmed, UpdatedUtc = DateTimeOffset.UtcNow });
    }

    [RelayCommand]
    private void AddTag()
    {
        if (IsReadOnly)
            return;

        var tag = NewTagText.Trim();
        if (string.IsNullOrEmpty(tag))
            return;

        NewTagText = string.Empty;
        if (Tags.Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)))
            return;

        var updatedTags = SavedQueryClassifier.NormalizeTags(Tags.Append(tag));
        _owner.UpdateQuery(Entry, Entry.Query with { Tags = updatedTags, UpdatedUtc = DateTimeOffset.UtcNow });
    }

    [RelayCommand]
    private void RemoveTag(string? tag)
    {
        if (IsReadOnly || string.IsNullOrEmpty(tag))
            return;

        var updatedTags = Tags.Where(t => !string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)).ToList();
        _owner.UpdateQuery(Entry, Entry.Query with { Tags = updatedTags, UpdatedUtc = DateTimeOffset.UtcNow });
    }

    private void CommitParameters()
    {
        if (IsReadOnly)
            return;

        var models = Parameters.Select(p => p.ToModel()).ToList();
        _owner.UpdateQuery(Entry, Entry.Query with { Parameters = models, UpdatedUtc = DateTimeOffset.UtcNow });
    }

    [RelayCommand]
    private void ToggleSqlExpanded() => IsSqlExpanded = !IsSqlExpanded;

    [RelayCommand(CanExecute = nameof(HasSqlChanges))]
    private void SaveSql()
    {
        if (IsReadOnly)
            return;

        _owner.UpdateQuerySql(Entry, EditableSql);
    }

    [RelayCommand(CanExecute = nameof(HasSqlChanges))]
    private void RevertSql() => EditableSql = Entry.Query.Sql;

    [RelayCommand]
    private void Run() => _owner.RunEntry(Entry);

    [RelayCommand]
    private void OpenInEditor() => _owner.OpenEntryInEditor(Entry);

    [RelayCommand(CanExecute = nameof(CanMultiDbRun))]
    private void MultiDbRun() => _owner.MultiDbRunEntry(Entry);

    [RelayCommand]
    private void CopySql() => _owner.CopyEntrySql(Entry);

    [RelayCommand]
    private void Duplicate() => _owner.DuplicateEntry(Entry);

    [RelayCommand]
    private void TogglePin() => _owner.TogglePin(Entry, !IsPinned);

    [RelayCommand(CanExecute = nameof(HasRevisions))]
    private void ShowRevisions() => _owner.ShowRevisions(Entry);

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void Delete() => _owner.DeleteEntry(Entry);
}
