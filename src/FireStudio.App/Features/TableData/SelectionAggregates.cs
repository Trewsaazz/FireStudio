using System.Globalization;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.TableData;

public readonly record struct GridCellPosition(int RowIndex, int ColumnIndex);

/// <summary>
/// Computes live selection aggregates and in-grid find matches over loaded TableData rows.
/// </summary>
public static class SelectionAggregates
{
    public static string? Summarize(IEnumerable<(object? Value, ResultColumnKind Kind)> cells)
    {
        var selectedCount = 0;
        var numericCount = 0;
        var useDouble = false;
        decimal exactSum = 0;
        decimal exactMin = 0;
        decimal exactMax = 0;
        double approxSum = 0;
        double approxMin = 0;
        double approxMax = 0;

        foreach (var (value, kind) in cells)
        {
            selectedCount++;
            if (!TryAsNumber(value, kind, out var exact, out var approx))
                continue;

            if (numericCount == 0)
            {
                if (exact is { } d)
                {
                    exactSum = d;
                    exactMin = d;
                    exactMax = d;
                }
                else
                {
                    useDouble = true;
                    approxSum = approx;
                    approxMin = approx;
                    approxMax = approx;
                }
            }
            else if (!useDouble && exact is { } d)
            {
                try
                {
                    exactSum += d;
                    if (d < exactMin) exactMin = d;
                    if (d > exactMax) exactMax = d;
                }
                catch (OverflowException)
                {
                    useDouble = true;
                    approxSum = (double)exactSum + approx;
                    approxMin = Math.Min((double)exactMin, approx);
                    approxMax = Math.Max((double)exactMax, approx);
                }
            }
            else
            {
                if (!useDouble)
                {
                    useDouble = true;
                    approxSum = (double)exactSum;
                    approxMin = (double)exactMin;
                    approxMax = (double)exactMax;
                }

                approxSum += approx;
                if (approx < approxMin) approxMin = approx;
                if (approx > approxMax) approxMax = approx;
            }

            numericCount++;
        }

        if (selectedCount <= 1)
            return null;

        if (numericCount == 0)
            return string.Format(CultureInfo.CurrentCulture, Strings.TableData_AggregateCount, selectedCount);

        var culture = CultureInfo.CurrentCulture;
        string sumText;
        string avgText;
        string minText;
        string maxText;

        if (!useDouble)
        {
            var avg = exactSum / numericCount;
            sumText = FormatDecimal(exactSum, culture);
            avgText = FormatDecimal(avg, culture);
            minText = FormatDecimal(exactMin, culture);
            maxText = FormatDecimal(exactMax, culture);
        }
        else
        {
            var avg = approxSum / numericCount;
            sumText = FormatDouble(approxSum, culture);
            avgText = FormatDouble(avg, culture);
            minText = FormatDouble(approxMin, culture);
            maxText = FormatDouble(approxMax, culture);
        }

        return string.Format(culture, Strings.TableData_AggregateNumeric, selectedCount, sumText, avgText, minText, maxText);
    }

    public static IReadOnlyList<GridCellPosition> FindMatches(IReadOnlyList<TableRow> rows, int columnCount, string? query)
    {
        if (string.IsNullOrWhiteSpace(query) || rows.Count == 0 || columnCount <= 0)
            return [];

        var needle = query.Trim();
        var matches = new List<GridCellPosition>();
        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            for (var c = 0; c < columnCount; c++)
            {
                if (ValueFormatter.Format(row[c]).Contains(needle, StringComparison.OrdinalIgnoreCase))
                    matches.Add(new GridCellPosition(r, c));
            }
        }

        return matches;
    }

    private static bool TryAsNumber(object? value, ResultColumnKind kind, out decimal? exact, out double approx)
    {
        switch (value)
        {
            case long l:
                exact = l;
                approx = l;
                return true;
            case decimal d:
                exact = d;
                approx = (double)d;
                return true;
            case double dbl when double.IsFinite(dbl):
                approx = dbl;
                exact = TryConvertDecimal(dbl);
                return true;
            case string s when kind == ResultColumnKind.Decimal && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed):
                exact = parsed;
                approx = (double)parsed;
                return true;
            default:
                exact = null;
                approx = 0;
                return false;
        }
    }

    private static decimal? TryConvertDecimal(double value)
    {
        if (value is < -7.9228162514264338E+28 or > 7.9228162514264338E+28)
            return null;

        try
        {
            var converted = (decimal)value;
            return (double)converted == value ? converted : null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private static string FormatDecimal(decimal value, CultureInfo culture) =>
        value.ToString("#,##0.####", culture);

    private static string FormatDouble(double value, CultureInfo culture) =>
        Math.Abs(value) >= 1e12 || (value != 0 && Math.Abs(value) < 1e-4)
            ? value.ToString("G6", culture)
            : value.ToString("#,##0.####", culture);
}
