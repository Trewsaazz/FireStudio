using System.Collections;
using System.ComponentModel;
using System.Globalization;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SqlEditor;

// Orders result rows by one column, for the results grid's sort (a ListCollectionView.CustomSort).
// NULL sorts first ascending; numbers by value (in a DECIMAL column, values too wide for
// System.Decimal arrive as text and still sort as numbers); text ignoring case; binary by length,
// then bytes. Rows that tie keep their loaded order, which `order` gives (lower first).
public sealed class ResultComparer(int column, ResultColumnKind kind, ListSortDirection direction, Func<object?[], int> order)
    : IComparer
{
    public int Column => column;

    public ListSortDirection Direction => direction;

    public int Compare(object? x, object? y)
    {
        if (x is not object?[] a || y is not object?[] b)
            return 0;

        var result = CompareValues(a[column], b[column]);
        if (direction == ListSortDirection.Descending)
            result = -result;
        return result != 0 ? result : order(a).CompareTo(order(b));
    }

    private int CompareValues(object? a, object? b)
    {
        if (a is null || b is null)
            return (a is null ? 0 : 1) - (b is null ? 0 : 1);

        if (kind == ResultColumnKind.Decimal)
            return CompareNumbers(a, b);

        return (a, b) switch
        {
            (string s, string t) => StringComparer.OrdinalIgnoreCase.Compare(s, t),
            (byte[] s, byte[] t) => s.Length != t.Length ? s.Length.CompareTo(t.Length) : s.AsSpan().SequenceCompareTo(t),
            (IComparable s, _) when a.GetType() == b.GetType() => s.CompareTo(b),
            _ => StringComparer.OrdinalIgnoreCase.Compare(
                Convert.ToString(a, CultureInfo.InvariantCulture), Convert.ToString(b, CultureInfo.InvariantCulture)),
        };
    }

    private static int CompareNumbers(object a, object b)
    {
        // Exact where both fit in a decimal; otherwise as doubles, which is close enough to order.
        if (TryDecimal(a, out var x) && TryDecimal(b, out var y))
            return x.CompareTo(y);
        return ToDouble(a).CompareTo(ToDouble(b));
    }

    private static bool TryDecimal(object value, out decimal result)
    {
        switch (value)
        {
            case long l:
                result = l;
                return true;
            case decimal d:
                result = d;
                return true;
            case string s:
                return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out result);
            default:
                result = 0;
                return false;
        }
    }

    private static double ToDouble(object value) => value switch
    {
        long l => l,
        decimal d => (double)d,
        double d => d,
        string s when TryParseNumber(s, out var parsed) => parsed,
        _ => 0,
    };

    private static bool TryParseNumber(string text, out double result) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out result);
}
