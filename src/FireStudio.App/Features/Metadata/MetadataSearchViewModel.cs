using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Metadata;

public sealed partial class MetadataSearchViewModel(string databaseName, CheckerConnection checker,
    Func<MetadataMatchData, CancellationToken, Task<bool>> reveal) : ObservableObject, IDisposable
{
    private const int ResultLimit = 500;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _request;
    private CancellationTokenSource? _reveal;

    public event EventHandler? CloseRequested;

    public string Title { get; } = string.Format(CultureInfo.CurrentCulture, Strings.MetadataSearch_DatabaseTitle, databaseName);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand), nameof(RevealCommand))]
    public partial bool IsConnected { get; private set; } = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand))]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<MetadataSearchRow> Results { get; private set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RevealCommand))]
    public partial MetadataSearchRow? SelectedMatch { get; set; }

    [ObservableProperty]
    public partial string? Status { get; private set; }

    [ObservableProperty]
    public partial string? Error { get; private set; }

    partial void OnSearchTextChanged(string value)
    {
        if (!IsConnected)
            return;
        _request?.Cancel();
        ClearResults();
        Status = null;
    }

    partial void OnSelectedMatchChanged(MetadataSearchRow? value) => _reveal?.Cancel();

    private bool CanSearch() => IsConnected && !string.IsNullOrWhiteSpace(SearchText);

    [RelayCommand(CanExecute = nameof(CanSearch), AllowConcurrentExecutions = true)]
    private async Task SearchAsync()
    {
        if (!CanSearch())
            return;

        _request?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _request = request;
        ClearResults();
        Status = Strings.MetadataSearch_Searching;
        try
        {
            var result = await checker.SearchMetadataAsync(SearchText.Trim(), ResultLimit, request.Token);
            request.Token.ThrowIfCancellationRequested();
            Results = result.Matches.Select(match => new MetadataSearchRow(match)).ToArray();
            Status = result.HasMore
                ? string.Format(CultureInfo.CurrentCulture, Strings.MetadataSearch_Limited, Results.Count)
                : Results.Count == 0 ? Strings.MetadataSearch_Empty : null;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is CoreException || request.IsCancellationRequested && ex is ObjectDisposedException)
        {
            if (!request.IsCancellationRequested)
            {
                Error = ex.Message;
                Status = null;
            }
        }
        finally
        {
            if (ReferenceEquals(_request, request))
                _request = null;
        }
    }

    private bool CanReveal() => IsConnected && SelectedMatch is not null;

    [RelayCommand(CanExecute = nameof(CanReveal))]
    private async Task RevealAsync()
    {
        if (!IsConnected || SelectedMatch is not { } selected)
            return;

        Error = null;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _reveal = request;
        try
        {
            var found = await reveal(selected.Match, request.Token);
            if (request.IsCancellationRequested)
                return;
            if (found)
                CloseRequested?.Invoke(this, EventArgs.Empty);
            else
                Error = string.Format(CultureInfo.CurrentCulture, Strings.MetadataSearch_Missing, selected.Match.Name);
        }
        finally
        {
            _reveal = null;
        }
    }

    internal void Disconnect()
    {
        _lifetime.Cancel();
        IsConnected = false;
        ClearResults();
        Status = Strings.MetadataSearch_Disconnected;
    }

    private void ClearResults()
    {
        Results = [];
        SelectedMatch = null;
        Error = null;
    }

    public void Dispose()
    {
        IsConnected = false;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}

public sealed class MetadataSearchRow(MetadataMatchData match)
{
    internal MetadataMatchData Match { get; } = match;

    public string Name => DependencyRow.NameWithParent(Match.Name, Match.Parent);

    public string Kind => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(ObjectEditorViewModel.KindName(Match.Type));

    public string Excerpt => Match.Excerpt;

    public string Field => string.IsNullOrEmpty(Match.Member) ? FieldName : $"{FieldName} · {Match.Member}";

    private string FieldName => Match.Field switch
    {
        MetadataField.Name => Strings.MetadataSearch_Name,
        MetadataField.Description => Strings.MetadataSearch_Description,
        MetadataField.Definition => Strings.MetadataSearch_Definition,
        MetadataField.Column => Strings.MetadataSearch_Column,
        MetadataField.DefaultValue => Strings.MetadataSearch_DefaultValue,
        MetadataField.Expression => Strings.MetadataSearch_Expression,
        MetadataField.Constraint => Strings.MetadataSearch_Constraint,
        MetadataField.Parameter => Strings.MetadataSearch_Parameter,
        _ => Match.Field.ToString(),
    };
}
