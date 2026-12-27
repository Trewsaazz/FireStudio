using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.DatabaseDesigner;

public sealed partial class RelationshipPair(string targetColumn) : ObservableObject
{
    public string TargetColumn { get; } = targetColumn;

    [ObservableProperty]
    public partial string? SourceColumn { get; set; }
}

public sealed partial class DatabaseDesignerViewModel(ActiveConnection connection, string databaseName,
    IDialogService dialogs, Action<string?> openTable)
    : DocumentViewModel(ContentIdFor(connection), string.Format(CultureInfo.CurrentCulture, Strings.Designer_Tab, databaseName)),
        IDatabaseDocument, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private bool _disposed;

    public static string ContentIdFor(ActiveConnection connection) => $"database.designer:{connection.Id}";
    public ActiveConnection Connection => connection;
    public override DocumentIcon Icon => DocumentIcon.QueryBuilder;
    public bool HasChanges => false;
    public event EventHandler? LayoutChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleTables), nameof(Summary), nameof(Targets))]
    public partial SchemaDiagram? Diagram { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleTables))]
    public partial string Search { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Relationships), nameof(SourceColumns))]
    [NotifyCanExecuteChangedFor(nameof(EditTableCommand), nameof(ApplyRelationshipCommand))]
    public partial DiagramTable? SelectedTable { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveRelationshipCommand))]
    public partial DiagramRelationship? SelectedRelationship { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewSql))]
    [NotifyCanExecuteChangedFor(nameof(ApplyRelationshipCommand))]
    public partial string ConstraintName { get; set; } = "";

    [ObservableProperty]
    public partial DiagramTable? Target { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<RelationshipPair> Pairs { get; private set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand), nameof(ApplyRelationshipCommand), nameof(RemoveRelationshipCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string? Error { get; private set; }

    public IReadOnlyList<DiagramTable> VisibleTables => Diagram?.Tables
        .Where(table => table.Name.Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray() ?? [];
    public IReadOnlyList<DiagramTable> Targets => Diagram?.Tables.Where(table => table.PrimaryKey.Count > 0).ToArray() ?? [];
    public IReadOnlyList<string> SourceColumns => SelectedTable?.Columns.Select(column => column.Name).ToArray() ?? [];

    public IReadOnlyList<DiagramRelationship> Relationships => SelectedTable is { } table
        ? Diagram?.Relationships.Where(edge => edge.Source == table || edge.Target == table).ToArray() ?? [] : [];

    public string Summary => Diagram is { } diagram
        ? string.Format(CultureInfo.CurrentCulture, Strings.Designer_Summary, diagram.Tables.Count, diagram.Relationships.Count)
        : "";

    public string? PreviewSql => SelectedTable is { } from && Target is { } to
        ? SchemaDiagram.AddForeignKey(from, to, ConstraintName, Pairs.Select(pair => pair.SourceColumn).ToArray())
        : null;

    partial void OnSelectedTableChanged(DiagramTable? oldValue, DiagramTable? newValue)
    {
        oldValue?.IsSelected = false;
        newValue?.IsSelected = true;
        SelectedRelationship = null;
        RebuildPairs();
    }

    partial void OnTargetChanged(DiagramTable? value) => RebuildPairs();

    private void RebuildPairs()
    {
        foreach (var pair in Pairs)
            pair.PropertyChanged -= OnPairChanged;
        Pairs = Target?.PrimaryKey.Select(column => new RelationshipPair(column)
        {
            SourceColumn = SourceColumns.Contains(column, StringComparer.Ordinal) ? column : null
        }).ToArray() ?? [];
        foreach (var pair in Pairs)
            pair.PropertyChanged += OnPairChanged;
        OnPairChanged(this, new PropertyChangedEventArgs(null));
    }

    private void OnPairChanged(object? sender, PropertyChangedEventArgs args)
    {
        OnPropertyChanged(nameof(PreviewSql));
        ApplyRelationshipCommand.NotifyCanExecuteChanged();
    }

    private bool CanRefresh() => !IsBusy && !_disposed;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync() => await RunAsync(ReadAsync);

    private async Task ReadAsync(CancellationToken token)
    {
        var outline = await connection.Session.GetSchemaOutlineAsync(token);
        token.ThrowIfCancellationRequested();
        var previous = Diagram?.Tables.ToDictionary(table => table.Name, StringComparer.Ordinal);
        var selected = SelectedTable?.Name;
        var diagram = new SchemaDiagram(outline);
        foreach (var table in diagram.Tables)
        {
            if (previous?.TryGetValue(table.Name, out var old) == true)
                (table.X, table.Y) = (old.X, old.Y);
        }
        Diagram = diagram;
        SelectedTable = diagram.Tables.FirstOrDefault(table => table.Name == selected);
        Target = null;
    }

    [RelayCommand]
    private void Arrange()
    {
        Diagram?.Arrange();
        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void NewTable() => openTable(null);
    private bool CanEditTable() => SelectedTable is not null;

    [RelayCommand(CanExecute = nameof(CanEditTable))]
    private void EditTable()
    {
        if (SelectedTable is { } table)
            openTable(table.Name);
    }

    private bool CanApplyRelationship() => !IsBusy && PreviewSql is not null;

    [RelayCommand(CanExecute = nameof(CanApplyRelationship))]
    private async Task ApplyRelationshipAsync()
    {
        if (PreviewSql is { } sql && (!connection.IsProduction ||
            dialogs.Confirm(Strings.Designer_Apply, Strings.Designer_Production)))
            await ChangeSchemaAsync(sql);
    }

    private bool CanRemoveRelationship() => !IsBusy && SelectedRelationship is not null;

    [RelayCommand(CanExecute = nameof(CanRemoveRelationship))]
    private async Task RemoveRelationshipAsync()
    {
        if (SelectedRelationship is { } link
            && dialogs.Confirm(Strings.Designer_Remove,
                string.Format(CultureInfo.CurrentCulture, Strings.Designer_ConfirmRemove, link.Name, link.Source.Name))
            && (!connection.IsProduction || dialogs.Confirm(Strings.Designer_Remove, Strings.Designer_ProductionRemove)))
            await ChangeSchemaAsync($"alter table {Ddl.Quote(link.Source.Name)} drop constraint {Ddl.Quote(link.Name)}");
    }

    private Task ChangeSchemaAsync(string sql) => RunAsync(async token =>
    {
        using (var transaction = await connection.Session.BeginTransactionAsync(token))
        {
            await transaction.ExecuteAsync(sql, cancellationToken: token);
            await transaction.CommitAsync();
        }
        connection.NotifySchemaChanged(DatabaseObjectType.Table);
        ConstraintName = "";
        await ReadAsync(token);
    });

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (IsBusy || _disposed)
            return;
        IsBusy = true;
        Error = null;
        try { await action(_lifetime.Token); }
        catch (OperationCanceledException) when (_disposed) { }
        catch (CoreException error) { Error = error.Message; }
        finally
        {
            IsBusy = false;
            if (_disposed)
                _lifetime.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _lifetime.Cancel();
        if (!IsBusy)
            _lifetime.Dispose();
    }
}
