using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SchemaCompare;

public sealed record CompareConnectionItem(ActiveConnection Connection, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record CompareSqlRequest(SqlEditorTarget Target, string Sql);

public sealed partial class CompareDiffRow : ObservableObject
{
    private readonly Action<CompareDiffRow> _onInclusionChanged;

    public CompareDiffRow(SchemaDiffItem item, bool isIncluded, Action<CompareDiffRow> onInclusionChanged)
    {
        Item = item;
        _onInclusionChanged = onInclusionChanged;
        IsIncluded = isIncluded;
    }

    public SchemaDiffItem Item { get; }

    public DatabaseObjectType Type => Item.Type;

    public string Name => Item.Name;

    public string Parent => Item.Parent;

    public bool HasParent => !string.IsNullOrEmpty(Parent);

    public SchemaDiffKind Kind => Item.Kind;

    public string Summary => Item.Summary;

    public bool HasWarnings => Item.Warnings.Count > 0;

    public string WarningText => string.Join(Environment.NewLine, Item.Warnings);

    public bool CanInclude => Item.Kind != SchemaDiffKind.Identical;

    public string KindBadge => Item.Kind switch
    {
        SchemaDiffKind.Added => Strings.Compare_BadgeAdded,
        SchemaDiffKind.Modified => Strings.Compare_BadgeModified,
        SchemaDiffKind.Removed => Strings.Compare_BadgeRemoved,
        _ => Strings.Compare_BadgeIdentical,
    };

    [ObservableProperty]
    public partial bool IsIncluded { get; set; }

    partial void OnIsIncludedChanged(bool value) => _onInclusionChanged(this);
}

public sealed partial class DatabaseCompareViewModel : DocumentViewModel, IDisposable
{
    private readonly ConnectionManager _connections;
    private readonly IDialogService _dialogs;
    private CancellationTokenSource? _compareCts;
    private DatabaseSchemaSnapshot? _sourceSnapshot;
    private DatabaseSchemaSnapshot? _targetSnapshot;
    private SchemaDiffResult? _lastDiff;
    private bool _suppressRegenerate;

    public DatabaseCompareViewModel(
        ConnectionManager connections,
        IDialogService dialogs,
        int number,
        ActiveConnection? initialSource = null,
        ActiveConnection? initialTarget = null)
        : base($"compare:{number}", string.Format(CultureInfo.CurrentCulture, Strings.Compare_TabTitle, number))
    {
        _connections = connections;
        _dialogs = dialogs;

        foreach (var active in _connections.Connections)
            Connections.Add(CreateItem(active));

        _connections.Added += OnConnectionAdded;
        _connections.Removed += OnConnectionRemoved;

        SourceConnection = initialSource is not null
            ? Connections.FirstOrDefault(c => c.Connection == initialSource)
            : Connections.FirstOrDefault();
        TargetConnection = initialTarget is not null
            ? Connections.FirstOrDefault(c => c.Connection == initialTarget)
            : Connections.FirstOrDefault(c => c != SourceConnection);

        if (Connections.Count < 2)
            StatusText = Strings.Compare_NeedTwoConnections;
    }

    public override DocumentIcon Icon => DocumentIcon.Compare;

    public ObservableCollection<CompareConnectionItem> Connections { get; } = [];

    public ObservableCollection<CompareDiffRow> Items { get; } = [];

    public ObservableCollection<CompareDiffRow> FilteredItems { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CompareCommand), nameof(SwapCommand), nameof(OpenInSqlEditorCommand))]
    public partial CompareConnectionItem? SourceConnection { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CompareCommand), nameof(SwapCommand), nameof(OpenInSqlEditorCommand))]
    public partial CompareConnectionItem? TargetConnection { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CompareCommand), nameof(CancelCommand))]
    public partial bool IsComparing { get; private set; }

    [ObservableProperty]
    public partial string? StatusText { get; private set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    [ObservableProperty]
    public partial string SummaryText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool IncludeDrops { get; set; } = true;

    [ObservableProperty]
    public partial bool IgnoreDescriptions { get; set; }

    [ObservableProperty]
    public partial bool IgnoreColumnPositions { get; set; }

    [ObservableProperty]
    public partial bool IgnoreWhitespaceInSource { get; set; }

    [ObservableProperty]
    public partial bool ShowIdentical { get; set; }

    [ObservableProperty]
    public partial string FilterText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedItem), nameof(SelectedSourceDdl), nameof(SelectedTargetDdl), nameof(SelectedDetails), nameof(SelectedWarnings), nameof(HasSelectedDetails), nameof(HasSelectedWarnings))]
    public partial CompareDiffRow? SelectedItem { get; set; }

    public bool HasSelectedItem => SelectedItem is not null;

    public string SelectedSourceDdl => SelectedItem?.Item.SourceDdl ?? string.Empty;

    public string SelectedTargetDdl => SelectedItem?.Item.TargetDdl ?? string.Empty;

    public IReadOnlyList<string> SelectedDetails => SelectedItem?.Item.Details ?? [];

    public IReadOnlyList<string> SelectedWarnings => SelectedItem?.Item.Warnings ?? [];

    public bool HasSelectedDetails => SelectedDetails.Count > 0;

    public bool HasSelectedWarnings => SelectedWarnings.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSyncScript))]
    [NotifyCanExecuteChangedFor(nameof(SaveScriptCommand), nameof(OpenInSqlEditorCommand))]
    public partial string SyncScript { get; private set; } = string.Empty;

    public bool HasSyncScript => !string.IsNullOrEmpty(SyncScript);

    [ObservableProperty]
    public partial int SyncStatementCount { get; private set; }

    public string StatementCountText =>
        string.Format(CultureInfo.CurrentCulture, Strings.Compare_StatementCount, SyncStatementCount);

    partial void OnSyncStatementCountChanged(int value) => OnPropertyChanged(nameof(StatementCountText));

    [ObservableProperty]
    public partial IReadOnlyList<string> Warnings { get; private set; } = [];

    [ObservableProperty]
    public partial double EditorFontSize { get; set; } = 13;

    public event EventHandler<CompareSqlRequest>? SqlRequested;

    partial void OnIncludeDropsChanged(bool value) => RediffInMemory();

    partial void OnIgnoreDescriptionsChanged(bool value) => RediffInMemory();

    partial void OnIgnoreColumnPositionsChanged(bool value) => RediffInMemory();

    partial void OnIgnoreWhitespaceInSourceChanged(bool value) => RediffInMemory();

    partial void OnShowIdenticalChanged(bool value) => ApplyFilter();

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    private bool CanCompare() =>
        !IsComparing
        && SourceConnection is not null
        && TargetConnection is not null
        && SourceConnection.Connection != TargetConnection.Connection;

    private bool CanSwap() => SourceConnection is not null || TargetConnection is not null;

    private bool CanCancel() => IsComparing;

    private bool CanExportScript() => !string.IsNullOrEmpty(SyncScript);

    private bool CanOpenInSqlEditor() => !string.IsNullOrEmpty(SyncScript) && TargetConnection is not null;

    [RelayCommand(CanExecute = nameof(CanSwap))]
    private void Swap() => (SourceConnection, TargetConnection) = (TargetConnection, SourceConnection);

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _compareCts?.Cancel();

    [RelayCommand(CanExecute = nameof(CanCompare))]
    private async Task CompareAsync()
    {
        if (SourceConnection is not { } source || TargetConnection is not { } target)
            return;

        _compareCts?.Cancel();
        _compareCts?.Dispose();
        var cts = new CancellationTokenSource();
        _compareCts = cts;

        IsComparing = true;
        ErrorMessage = null;
        var progress = new Progress<string>(text =>
        {
            if (_compareCts == cts)
                StatusText = text;
        });

        try
        {
            var sourceTask = DatabaseSchemaLoader.LoadAsync(source.Connection.Session, source.DisplayName, progress, cts.Token);
            var targetTask = DatabaseSchemaLoader.LoadAsync(target.Connection.Session, target.DisplayName, progress, cts.Token);
            await Task.WhenAll(sourceTask, targetTask);

            cts.Token.ThrowIfCancellationRequested();
            _sourceSnapshot = sourceTask.Result;
            _targetSnapshot = targetTask.Result;
            BuildDiff(resetSelection: true);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            StatusText = Strings.Compare_Cancelled;
        }
        catch (CoreException ex)
        {
            StatusText = null;
            ErrorMessage = ex.Message;
        }
        finally
        {
            if (_compareCts == cts)
            {
                _compareCts = null;
                IsComparing = false;
            }
            cts.Dispose();
        }
    }

    [RelayCommand]
    private void SelectAll() => SetAllFiltered(true);

    [RelayCommand]
    private void SelectNone() => SetAllFiltered(false);

    private void SetAllFiltered(bool included)
    {
        _suppressRegenerate = true;
        try
        {
            foreach (var row in FilteredItems)
            {
                if (row.CanInclude)
                    row.IsIncluded = included;
            }
        }
        finally
        {
            _suppressRegenerate = false;
        }
        RegenerateScript();
    }

    public void CopyScript(Action<string> copy)
    {
        if (string.IsNullOrEmpty(SyncScript))
            return;
        try
        {
            copy(SyncScript);
            ErrorMessage = null;
            StatusText = Strings.Compare_Copied;
        }
        catch (ExternalException)
        {
            StatusText = null;
            ErrorMessage = Strings.Compare_CopyFailed;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExportScript))]
    private async Task SaveScriptAsync()
    {
        if (string.IsNullOrEmpty(SyncScript)
            || _dialogs.PickFileToSave(Strings.Compare_SaveTitle, "sync-schema.sql", Strings.SqlEditor_FileFilter) is not { } path)
            return;

        var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".firestudio-{Guid.NewGuid():N}.tmp");
        ErrorMessage = null;
        try
        {
            await File.WriteAllTextAsync(temporary, SyncScript);
            File.Move(temporary, path, overwrite: true);
            StatusText = Strings.Compare_Saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenInSqlEditor))]
    private void OpenInSqlEditor()
    {
        if (TargetConnection is not { } target || string.IsNullOrEmpty(SyncScript))
            return;
        SqlRequested?.Invoke(this, new CompareSqlRequest(SqlEditorTarget.Of(target.Connection, target.DisplayName), SyncScript));
    }

    private void RediffInMemory()
    {
        if (_sourceSnapshot is null || _targetSnapshot is null)
            return;
        BuildDiff(resetSelection: false);
    }

    private void BuildDiff(bool resetSelection)
    {
        if (_sourceSnapshot is null || _targetSnapshot is null)
            return;

        var previousKey = SelectedItem?.Item.Key;
        var previousIncluded = resetSelection
            ? null
            : Items.ToDictionary(r => r.Item.Key, r => r.IsIncluded);

        var options = new SchemaCompareOptions(IncludeDrops, IgnoreDescriptions, IgnoreColumnPositions, IgnoreWhitespaceInSource);
        _lastDiff = SchemaComparer.Compare(_sourceSnapshot, _targetSnapshot, options);

        _suppressRegenerate = true;
        try
        {
            Items.Clear();
            foreach (var item in _lastDiff.Items)
            {
                var included = item.Kind != SchemaDiffKind.Identical
                    && (previousIncluded is not null && previousIncluded.TryGetValue(item.Key, out var wasIncluded)
                        ? wasIncluded && (IncludeDrops || item.Kind != SchemaDiffKind.Removed)
                        : (IncludeDrops || item.Kind != SchemaDiffKind.Removed));
                Items.Add(new CompareDiffRow(item, included, _ => OnRowInclusionChanged()));
            }
        }
        finally
        {
            _suppressRegenerate = false;
        }

        SummaryText = _lastDiff.WarningCount > 0
            ? string.Format(CultureInfo.CurrentCulture, Strings.Compare_SummaryWithWarnings,
                _lastDiff.AddedCount, _lastDiff.ModifiedCount, _lastDiff.RemovedCount, _lastDiff.IdenticalCount, _lastDiff.WarningCount)
            : string.Format(CultureInfo.CurrentCulture, Strings.Compare_Summary,
                _lastDiff.AddedCount, _lastDiff.ModifiedCount, _lastDiff.RemovedCount, _lastDiff.IdenticalCount);

        ApplyFilter();
        if (previousKey is { } key)
            SelectedItem = FilteredItems.FirstOrDefault(r => r.Item.Key == key) ?? FilteredItems.FirstOrDefault();
        else
            SelectedItem = FilteredItems.FirstOrDefault();

        RegenerateScript();
        StatusText = _lastDiff.AddedCount == 0 && _lastDiff.ModifiedCount == 0 && _lastDiff.RemovedCount == 0
            ? Strings.Compare_NoDifferences
            : null;
    }

    private void OnRowInclusionChanged()
    {
        if (!_suppressRegenerate)
            RegenerateScript();
    }

    private void ApplyFilter()
    {
        var previousKey = SelectedItem?.Item.Key;
        var needle = FilterText.Trim();
        FilteredItems.Clear();
        foreach (var row in Items)
        {
            if (!ShowIdentical && row.Kind == SchemaDiffKind.Identical)
                continue;
            if (needle.Length > 0
                && !row.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !row.Parent.Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !row.Type.ToString().Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !row.Summary.Contains(needle, StringComparison.OrdinalIgnoreCase))
                continue;
            FilteredItems.Add(row);
        }

        if (previousKey is { } key)
            SelectedItem = FilteredItems.FirstOrDefault(r => r.Item.Key == key) ?? FilteredItems.FirstOrDefault();
        else
            SelectedItem = FilteredItems.FirstOrDefault();
    }

    private void RegenerateScript()
    {
        if (_lastDiff is null)
        {
            SyncScript = string.Empty;
            SyncStatementCount = 0;
            Warnings = [];
            return;
        }

        var included = Items.Where(r => r.IsIncluded && r.CanInclude).Select(r => r.Item.Key).ToHashSet();
        var result = SyncScriptGenerator.Generate(_lastDiff, included);
        SyncScript = result.Script;
        SyncStatementCount = result.StatementCount;
        Warnings = result.Warnings;
    }

    private void OnConnectionAdded(object? sender, ActiveConnection active)
    {
        var item = CreateItem(active);
        Connections.Add(item);
        if (SourceConnection is null)
            SourceConnection = item;
        else if (TargetConnection is null && item != SourceConnection)
            TargetConnection = item;
        if (Connections.Count >= 2 && StatusText == Strings.Compare_NeedTwoConnections)
            StatusText = null;
    }

    private void OnConnectionRemoved(object? sender, ActiveConnection active)
    {
        var existing = Connections.FirstOrDefault(c => c.Connection == active);
        if (existing is null)
            return;

        if (SourceConnection == existing || TargetConnection == existing)
            _compareCts?.Cancel();

        Connections.Remove(existing);
        if (SourceConnection == existing)
            SourceConnection = Connections.FirstOrDefault();
        if (TargetConnection == existing)
            TargetConnection = Connections.FirstOrDefault(c => c != SourceConnection);
    }

    private static CompareConnectionItem CreateItem(ActiveConnection active) =>
        new(active, DatabaseNames.FromPath(active.Session.Settings.Database));

    public void Dispose()
    {
        _connections.Added -= OnConnectionAdded;
        _connections.Removed -= OnConnectionRemoved;
        _compareCts?.Cancel();
        _compareCts?.Dispose();
        _compareCts = null;
    }
}
