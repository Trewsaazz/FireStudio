using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using FireStudio.App.Resources;

namespace FireStudio.App.Features.SqlEditor;

public enum ResultDiffKind
{
    Matching,
    Modified,
    Added,
    Removed,
}

public sealed record ResultDiffCell(
    string ColumnName,
    string? LeftValue,
    string? RightValue,
    bool Changed);

public sealed record ResultDiffRow(
    int RowNumber,
    ResultDiffKind Kind,
    IReadOnlyList<ResultDiffCell> Cells,
    string Summary)
{
    public string StatusLabel => Kind switch
    {
        ResultDiffKind.Matching => Strings.ResultCompare_StatusMatch,
        ResultDiffKind.Modified => Strings.ResultCompare_StatusModified,
        ResultDiffKind.Added => Strings.ResultCompare_StatusAdded,
        ResultDiffKind.Removed => Strings.ResultCompare_StatusRemoved,
        _ => string.Empty,
    };
}

public sealed record ResultSetDiffReport(
    string LeftTitle,
    string RightTitle,
    bool SchemaMatches,
    IReadOnlyList<string> LeftColumns,
    IReadOnlyList<string> RightColumns,
    int MatchingRows,
    int ModifiedRows,
    int AddedRows,
    int RemovedRows,
    string? StatsDeltaSummary,
    IReadOnlyList<ResultDiffRow> Rows)
{
    public string SummaryText => string.Format(
        CultureInfo.CurrentCulture,
        Strings.ResultCompare_Summary,
        MatchingRows,
        ModifiedRows,
        AddedRows,
        RemovedRows);
}

public static class ResultSetDiff
{
    public static ResultSetDiffReport Compare(ScriptResultTab left, ScriptResultTab right)
    {
        var leftCols = left.Columns.Select(c => c.Name).ToArray();
        var rightCols = right.Columns.Select(c => c.Name).ToArray();
        var schemaMatches = leftCols.SequenceEqual(rightCols, StringComparer.OrdinalIgnoreCase);

        var leftRows = left.Rows;
        var rightRows = right.Rows;
        var maxRows = Math.Max(leftRows.Count, rightRows.Count);
        var colCount = Math.Max(leftCols.Length, rightCols.Length);

        var diffRows = new List<ResultDiffRow>(maxRows);
        var matching = 0;
        var modified = 0;
        var added = 0;
        var removed = 0;

        for (var r = 0; r < maxRows; r++)
        {
            var hasLeft = r < leftRows.Count;
            var hasRight = r < rightRows.Count;
            var leftRow = hasLeft ? leftRows[r] : null;
            var rightRow = hasRight ? rightRows[r] : null;

            var cells = new List<ResultDiffCell>(colCount);
            var changedCols = new List<string>();
            for (var c = 0; c < colCount; c++)
            {
                var colName = c < leftCols.Length
                    ? leftCols[c]
                    : c < rightCols.Length
                        ? rightCols[c]
                        : $"#{c + 1}";

                var rawLeft = leftRow is not null && c < leftRow.Length ? leftRow[c] : null;
                var rawRight = rightRow is not null && c < rightRow.Length ? rightRow[c] : null;
                var equal = hasLeft && hasRight && ValuesEqual(rawLeft, rawRight) && c < leftCols.Length && c < rightCols.Length;
                if (!equal)
                    changedCols.Add(colName);

                cells.Add(new ResultDiffCell(
                    colName,
                    hasLeft && c < leftCols.Length ? FormatCell(rawLeft) : null,
                    hasRight && c < rightCols.Length ? FormatCell(rawRight) : null,
                    !equal));
            }

            ResultDiffKind kind;
            string summary;
            if (!hasLeft)
            {
                kind = ResultDiffKind.Added;
                added++;
                summary = Strings.ResultCompare_RowOnlyRight;
            }
            else if (!hasRight)
            {
                kind = ResultDiffKind.Removed;
                removed++;
                summary = Strings.ResultCompare_RowOnlyLeft;
            }
            else if (changedCols.Count == 0)
            {
                kind = ResultDiffKind.Matching;
                matching++;
                summary = Strings.ResultCompare_RowIdentical;
            }
            else
            {
                kind = ResultDiffKind.Modified;
                modified++;
                summary = string.Join(", ", changedCols);
            }

            diffRows.Add(new ResultDiffRow(r + 1, kind, cells, summary));
        }

        string? statsDelta = null;
        if (left.ExecutionStats is { } ls && right.ExecutionStats is { } rs)
        {
            statsDelta = string.Format(
                CultureInfo.CurrentCulture,
                Strings.ResultCompare_StatsDelta,
                ls.Elapsed.TotalMilliseconds,
                rs.Elapsed.TotalMilliseconds,
                ls.PageFetches,
                rs.PageFetches,
                ls.TotalNaturalReads,
                rs.TotalNaturalReads);
        }
        else if (left.Elapsed is { } le && right.Elapsed is { } re)
        {
            statsDelta = string.Format(
                CultureInfo.CurrentCulture,
                Strings.ResultCompare_ElapsedDelta,
                le.TotalMilliseconds,
                re.TotalMilliseconds);
        }

        return new ResultSetDiffReport(
            left.Header,
            right.Header,
            schemaMatches,
            leftCols,
            rightCols,
            matching,
            modified,
            added,
            removed,
            statsDelta,
            diffRows);
    }

    private static bool ValuesEqual(object? a, object? b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if (a is null || b is null)
            return false;
        if (a is byte[] ba && b is byte[] bb)
            return ba.AsSpan().SequenceEqual(bb);
        return Equals(a, b) || string.Equals(FormatCell(a), FormatCell(b), StringComparison.Ordinal);
    }

    private static string FormatCell(object? value) => value switch
    {
        null => "NULL",
        byte[] bytes => $"BLOB ({bytes.Length} B)",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };
}

public sealed partial class ResultSetCompareViewModel : ObservableObject
{
    private ResultSetDiffReport? _report;

    public ResultSetCompareViewModel(
        IReadOnlyList<ScriptResultTab> tabs,
        ScriptResultTab? left = null,
        ScriptResultTab? right = null)
    {
        Tabs = tabs;
        LeftTab = left ?? tabs.FirstOrDefault();
        RightTab = right ?? tabs.Skip(1).FirstOrDefault() ?? LeftTab;
        Recompute();
    }

    public IReadOnlyList<ScriptResultTab> Tabs { get; }

    [ObservableProperty]
    public partial ScriptResultTab? LeftTab { get; set; }

    [ObservableProperty]
    public partial ScriptResultTab? RightTab { get; set; }

    [ObservableProperty]
    public partial bool ShowDifferencesOnly { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<ResultDiffRow> VisibleRows { get; private set; } = [];

    [ObservableProperty]
    public partial ResultDiffRow? SelectedRow { get; set; }

    public string SummaryText => _report?.SummaryText ?? string.Empty;

    public string? StatsDeltaSummary => _report?.StatsDeltaSummary;

    public bool SchemaMismatch => _report is { SchemaMatches: false };

    partial void OnLeftTabChanged(ScriptResultTab? value) => Recompute();

    partial void OnRightTabChanged(ScriptResultTab? value) => Recompute();

    partial void OnShowDifferencesOnlyChanged(bool value) => ApplyFilter();

    private void Recompute()
    {
        if (LeftTab is null || RightTab is null)
        {
            _report = null;
            VisibleRows = [];
            SelectedRow = null;
        }
        else
        {
            _report = ResultSetDiff.Compare(LeftTab, RightTab);
            ApplyFilter();
        }

        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(StatsDeltaSummary));
        OnPropertyChanged(nameof(SchemaMismatch));
    }

    private void ApplyFilter()
    {
        if (_report is null)
        {
            VisibleRows = [];
            SelectedRow = null;
            return;
        }

        VisibleRows = ShowDifferencesOnly
            ? _report.Rows.Where(r => r.Kind != ResultDiffKind.Matching).ToArray()
            : _report.Rows;
        SelectedRow = VisibleRows.FirstOrDefault();
    }
}
