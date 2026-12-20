using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Resources;
using FireStudio.App.Shell;

namespace FireStudio.App.Features.FindInTabs;

/// <summary>
/// Bottom tool panel for searching and replacing across all open SQL and PSQL document tabs.
/// </summary>
public sealed partial class FindInTabsViewModel : ToolViewModel
{
    private readonly Func<IEnumerable<DocumentViewModel>> _getDocuments;
    private readonly Action<DocumentViewModel> _activateDocument;
    private readonly IDialogService? _dialogs;

    public FindInTabsViewModel(
        Func<IEnumerable<DocumentViewModel>> getDocuments,
        Action<DocumentViewModel> activateDocument,
        IDialogService? dialogs = null)
        : base("find-in-tabs", Strings.FindInTabs_Title, ToolLocation.Bottom)
    {
        _getDocuments = getDocuments;
        _activateDocument = activateDocument;
        _dialogs = dialogs;
    }

    public ObservableCollection<FindInTabsMatch> Matches { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReplaceSelectedCommand), nameof(ReplaceAllCommand))]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ReplaceText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool MatchCase { get; set; }

    [ObservableProperty]
    public partial bool WholeWord { get; set; }

    [ObservableProperty]
    public partial bool UseRegex { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReplaceSelectedCommand))]
    public partial FindInTabsMatch? SelectedMatch { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    public bool HasMatches => Matches.Count > 0;

    public event EventHandler? FocusSearchRequested;

    partial void OnSearchTextChanged(string value) => Search();
    partial void OnMatchCaseChanged(bool value) => Search();
    partial void OnWholeWordChanged(bool value) => Search();
    partial void OnUseRegexChanged(bool value) => Search();

    public void OpenAndFocus(string? initialQuery = null)
    {
        if (!string.IsNullOrEmpty(initialQuery))
            SearchText = initialQuery;
        Show();
        Search();
        FocusSearchRequested?.Invoke(this, EventArgs.Empty);
    }

    public void RefreshIfActive()
    {
        if (IsVisible && !string.IsNullOrEmpty(SearchText))
            Search();
    }

    [RelayCommand]
    private void FindAll() => Search();

    [RelayCommand]
    private void NavigateMatch(FindInTabsMatch? match)
    {
        var target = match ?? SelectedMatch;
        if (target is null)
            return;

        _activateDocument(target.Target.Document);
        target.Target.RevealSpan?.Invoke(target.Offset, target.Length);
    }

    private bool CanReplaceSelected() => SelectedMatch is { IsReadOnly: false } && !string.IsNullOrEmpty(SearchText);

    [RelayCommand(CanExecute = nameof(CanReplaceSelected))]
    private void ReplaceSelected()
    {
        if (SelectedMatch is not { IsReadOnly: false } match || string.IsNullOrEmpty(SearchText))
            return;

        var previousIndex = Matches.IndexOf(match);
        var options = CurrentOptions();
        try
        {
            if (!FindInTabsEngine.ReplaceSingle(match, SearchText, ReplaceText, options))
                return;
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        {
            ErrorMessage = ex.Message;
            return;
        }

        Search();
        if (Matches.Count > 0 && previousIndex >= 0)
            SelectedMatch = Matches[Math.Min(previousIndex, Matches.Count - 1)];
    }

    private bool CanReplaceAll() => !string.IsNullOrEmpty(SearchText) && Matches.Any(m => !m.IsReadOnly);

    [RelayCommand(CanExecute = nameof(CanReplaceAll))]
    private void ReplaceAll()
    {
        if (string.IsNullOrEmpty(SearchText))
            return;

        var editableMatches = Matches.Where(m => !m.IsReadOnly).ToList();
        if (editableMatches.Count == 0)
            return;

        var editableTabs = editableMatches.Select(m => m.Target.Document).Distinct().Count();
        if (_dialogs is not null)
        {
            var prompt = string.Format(CultureInfo.CurrentCulture, Strings.FindInTabs_ReplaceAllConfirm, editableMatches.Count, editableTabs);
            if (!_dialogs.Confirm(Strings.FindInTabs_ReplaceAllTitle, prompt))
                return;
        }

        var targets = FindInTabsEngine.ExtractTargets(_getDocuments());
        FindInTabsReplaceSummary summary;
        try
        {
            summary = FindInTabsEngine.ReplaceAll(targets, SearchText, ReplaceText, CurrentOptions());
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        {
            ErrorMessage = ex.Message;
            return;
        }

        Search();
        StatusText = summary.ReadOnlyTabsSkipped > 0
            ? string.Format(CultureInfo.CurrentCulture, Strings.FindInTabs_ReplacedSummarySkipped,
                summary.TotalReplacements, summary.TabsModified, summary.ReadOnlyTabsSkipped)
            : string.Format(CultureInfo.CurrentCulture, Strings.FindInTabs_ReplacedSummary,
                summary.TotalReplacements, summary.TabsModified);
    }

    private FindInTabsOptions CurrentOptions() => new(MatchCase, WholeWord, UseRegex);

    private void Search()
    {
        ErrorMessage = null;
        Matches.Clear();

        if (string.IsNullOrEmpty(SearchText))
        {
            StatusText = string.Empty;
            OnPropertyChanged(nameof(HasMatches));
            ReplaceSelectedCommand.NotifyCanExecuteChanged();
            ReplaceAllCommand.NotifyCanExecuteChanged();
            return;
        }

        try
        {
            var targets = FindInTabsEngine.ExtractTargets(_getDocuments());
            var found = FindInTabsEngine.Search(targets, SearchText, CurrentOptions(), out var truncated);
            foreach (var match in found)
                Matches.Add(match);

            var tabCount = found.Select(m => m.Target.Document).Distinct().Count();
            StatusText = found.Count == 0
                ? Strings.FindInTabs_NoMatches
                : string.Format(
                    CultureInfo.CurrentCulture,
                    truncated ? Strings.FindInTabs_MatchesTruncated : Strings.FindInTabs_MatchesSummary,
                    found.Count,
                    tabCount);
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        {
            ErrorMessage = ex.Message;
            StatusText = string.Empty;
        }

        OnPropertyChanged(nameof(HasMatches));
        ReplaceSelectedCommand.NotifyCanExecuteChanged();
        ReplaceAllCommand.NotifyCanExecuteChanged();
    }
}
