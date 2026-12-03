using System.ComponentModel;
using FireStudio.App.Features.SqlEditor;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.SqlEditor;

public sealed class ResultComparerTests
{
    private static List<object?[]> Sort(
        IEnumerable<object?> values, ListSortDirection direction, ResultColumnKind kind = ResultColumnKind.Integer)
    {
        var rows = values.Select((value, i) => new object?[] { value, i }).ToList();
        var order = new Dictionary<object?[], int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < rows.Count; i++)
            order[rows[i]] = i;
        rows.Sort(new ResultComparer(0, kind, direction, row => order[row]).Compare);
        return rows;
    }

    private static object?[] Firsts(List<object?[]> rows) => rows.Select(row => row[0]).ToArray();

    [Fact]
    public void Numbers_SortByValue_NullsFirst()
    {
        Assert.Equal([null, 2L, 10L, 100L], Firsts(Sort([10L, null, 100L, 2L], ListSortDirection.Ascending)));
    }

    [Fact]
    public void Descending_ReversesIt_NullsLast()
    {
        Assert.Equal([100L, 10L, 2L, null], Firsts(Sort([10L, null, 100L, 2L], ListSortDirection.Descending)));
    }

    [Fact]
    public void Text_IgnoresCase()
    {
        Assert.Equal(["apple", "Banana", "cherry"], Firsts(Sort(["cherry", "Banana", "apple"], ListSortDirection.Ascending, ResultColumnKind.Text)));
    }

    [Fact]
    public void WideDecimals_HeldAsText_SortAsNumbers()
    {
        object?[] values = ["123456789012345678901234567890.5", 9.5m, "-123456789012345678901234567890"];

        Assert.Equal(
            ["-123456789012345678901234567890", 9.5m, "123456789012345678901234567890.5"],
            Firsts(Sort(values, ListSortDirection.Ascending, ResultColumnKind.Decimal)));
    }

    [Fact]
    public void DigitsInATextColumn_SortAsText()
    {
        Assert.Equal(["10", "9", "a"], Firsts(Sort(["9", "a", "10"], ListSortDirection.Ascending, ResultColumnKind.Text)));
    }

    [Fact]
    public void DatesAndTimestamps_SortByTime()
    {
        object?[] values = [new DateOnly(2026, 12, 3), new DateOnly(2025, 1, 1), new DateOnly(2026, 1, 1)];

        Assert.Equal(
            [new DateOnly(2025, 1, 1), new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 3)],
            Firsts(Sort(values, ListSortDirection.Ascending)));
    }

    [Fact]
    public void Binary_SortsByLengthThenBytes()
    {
        byte[] small = [1], large = [0, 0], larger = [0, 1];

        Assert.Equal([small, large, larger], Firsts(Sort([larger, small, large], ListSortDirection.Ascending)));
    }

    [Fact]
    public void EqualValues_KeepTheirLoadedOrder()
    {
        var rows = Sort([1L, 1L, 0L, 1L], ListSortDirection.Descending);

        Assert.Equal([0, 1, 3, 2], rows.Select(row => (int)row[1]!));
    }
}
