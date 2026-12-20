using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Resources;

namespace FireStudio.App.Features.SqlEditor;

public sealed record SqlTabCompareItem(string Id, string Title, string Text);

public sealed partial class SqlTextCompareViewModel : ObservableObject
{
    private readonly Action<string> _copyText;

    public SqlTextCompareViewModel(IReadOnlyList<SqlTabCompareItem> items, Action<string> copyText)
    {
        Items = items;
        _copyText = copyText;
        LeftItem = items.Count > 0 ? items[0] : null;
        RightItem = items.Count > 1 ? items[1] : LeftItem;
        RefreshDiff();
    }

    public IReadOnlyList<SqlTabCompareItem> Items { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SwapCommand), nameof(CopyUnifiedDiffCommand))]
    public partial SqlTabCompareItem? LeftItem { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SwapCommand), nameof(CopyUnifiedDiffCommand))]
    public partial SqlTabCompareItem? RightItem { get; set; }

    [ObservableProperty]
    public partial bool ShowOnlyDifferences { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<TextDiffLine> DiffLines { get; private set; } = [];

    [ObservableProperty]
    public partial string DiffSummary { get; private set; } = string.Empty;

    partial void OnLeftItemChanged(SqlTabCompareItem? value) => RefreshDiff();

    partial void OnRightItemChanged(SqlTabCompareItem? value) => RefreshDiff();

    partial void OnShowOnlyDifferencesChanged(bool value) => RefreshDiff();

    private bool CanSwap() => LeftItem is not null && RightItem is not null;

    [RelayCommand(CanExecute = nameof(CanSwap))]
    private void Swap() => (LeftItem, RightItem) = (RightItem, LeftItem);

    [RelayCommand(CanExecute = nameof(CanSwap))]
    private void CopyUnifiedDiff()
    {
        var sb = new StringBuilder();
        sb.Append("--- ").AppendLine(LeftItem?.Title ?? string.Empty);
        sb.Append("+++ ").AppendLine(RightItem?.Title ?? string.Empty);
        foreach (var line in DiffLines)
            sb.Append(line.Prefix).Append(' ').AppendLine(line.Text);
        _copyText(sb.ToString());
    }

    private void RefreshDiff()
    {
        if (LeftItem is null || RightItem is null)
        {
            DiffLines = [];
            DiffSummary = string.Empty;
            return;
        }

        var all = TextLineDiff.Compare(LeftItem.Text, RightItem.Text);
        var (added, removed, unchanged) = TextLineDiff.Summarize(all);
        DiffSummary = string.Format(CultureInfo.CurrentCulture, Strings.SqlCompare_SummaryFormat, added, removed, unchanged);
        DiffLines = ShowOnlyDifferences
            ? all.Where(l => l.Kind != TextDiffKind.Unchanged).ToList()
            : all;
    }
}
