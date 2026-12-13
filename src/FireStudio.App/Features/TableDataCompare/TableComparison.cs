using System.Globalization;
using FireStudio.App.Connections;
using FireStudio.App.Features.TableData;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.TableDataCompare;

internal sealed record ComparisonTable(TableDefinition Definition, IReadOnlyList<ResultColumn> Columns);

internal sealed record ComparisonColumn(string Name, ResultColumnKind Kind, string TypeName)
{
    public bool IsExactDecimal => Kind == ResultColumnKind.Decimal;
}

internal sealed record ComparisonShape(
    IReadOnlyList<ComparisonColumn> Columns, IReadOnlyList<string> DefaultKey, IReadOnlyList<string> Omissions,
    IReadOnlyList<ResultColumn> LeftMetadata, IReadOnlyList<ResultColumn> RightMetadata);

internal enum RowDifferenceKind { LeftOnly, RightOnly, Changed }

internal sealed record RowDifference(RowDifferenceKind Kind, object?[]? Left, object?[]? Right);

internal sealed record TableComparisonResult(
    IReadOnlyList<RowDifference> Differences, int LeftOnly, int RightOnly, int Changed, int Equal);

internal sealed class TableComparisonException(string message) : Exception(message);

internal static class TableComparison
{
    private const int BatchSize = 128;
    private const int MaxRowsPerSide = 100_000;
    private const long MaxScanBytes = 128L * 1024 * 1024;

    public static bool SupportsTable(DatabaseObjectInfo table) => table.Type == DatabaseObjectType.Table && !table.IsSystem
        && table.Flags?.Contains("global temporary") != true && table.Flags?.Contains("external") != true;

    public static async Task<ComparisonTable> DescribeAsync(IDatabaseSession session, string table, CancellationToken token)
    {
        var definition = await session.DescribeTableAsync(table, token).ConfigureAwait(false);
        var metadata = await session.ExecuteAsync(MetadataSql(table), cancellationToken: token).ConfigureAwait(false);
        return new(definition, metadata.Columns);
    }

    public static ComparisonShape MatchColumns(ComparisonTable left, ComparisonTable right)
    {
        var leftColumns = left.Columns.ToDictionary(column => column.Name, StringComparer.Ordinal);
        var rightColumns = right.Columns.ToDictionary(column => column.Name, StringComparer.Ordinal);
        var leftNames = left.Definition.Columns.Select(column => column.Name).ToHashSet(StringComparer.Ordinal);
        var rightNames = right.Definition.Columns.Select(column => column.Name).ToHashSet(StringComparer.Ordinal);
        var computed = left.Definition.Columns.Concat(right.Definition.Columns)
            .Where(column => !string.IsNullOrEmpty(column.ComputedBy)).Select(column => column.Name).ToHashSet(StringComparer.Ordinal);
        var columns = new List<ComparisonColumn>();
        var omissions = new List<string>();
        foreach (var name in left.Definition.Columns.Select(column => column.Name)
                     .Concat(right.Definition.Columns.Select(column => column.Name)).Distinct(StringComparer.Ordinal))
        {
            if (!leftNames.Contains(name) || !rightNames.Contains(name))
                omissions.Add(Format(leftNames.Contains(name) ? Strings.DataCompare_ColumnLeftOnly : Strings.DataCompare_ColumnRightOnly, name));
            else if (computed.Contains(name) || !leftColumns.TryGetValue(name, out var a) || !rightColumns.TryGetValue(name, out var b)
                     || !Supported(a) || !Supported(b))
                omissions.Add(Format(Strings.DataCompare_ColumnUnsupported, name));
            else if (a.Kind != b.Kind || (IsTimeZone(a) || IsTimeZone(b)) && a.TypeName != b.TypeName)
                omissions.Add(Format(Strings.DataCompare_ColumnIncompatible, name, a.TypeName, b.TypeName));
            else
                columns.Add(new(name, a.Kind, a.TypeName));
        }

        var defaultKey = left.Definition.PrimaryKey;
        if (defaultKey.Count != right.Definition.PrimaryKey.Count
            || !defaultKey.All(name => right.Definition.PrimaryKey.Contains(name, StringComparer.Ordinal)
                                       && columns.Any(column => column.Name == name)))
            defaultKey = [];

        return new(columns, defaultKey, omissions, left.Columns, right.Columns);
    }

    private static bool Supported(ResultColumn column) =>
        column.Kind != ResultColumnKind.Unknown && !column.TypeName.StartsWith("BLOB", StringComparison.Ordinal);

    private static bool IsTimeZone(ResultColumn column) => column.TypeName.EndsWith("WITH TIME ZONE", StringComparison.Ordinal);

    public static Task<TableComparisonResult> CompareAsync(
        IDatabaseSession left, IDatabaseSession right, string leftTable, string rightTable,
        ComparisonShape shape, IReadOnlyList<string> matchKey, CancellationToken token,
        int maxRows = MaxRowsPerSide, long maxBytes = MaxScanBytes) =>
        Task.Run(async () =>
        {
            var columns = shape.Columns;
            var indexes = columns.Select((column, index) => (column.Name, index)).ToDictionary(x => x.Name, x => x.index);
            if (matchKey.Count == 0 || !matchKey.All(indexes.ContainsKey))
                throw new TableComparisonException(Strings.DataCompare_ChooseKey);

            var keyIndexes = matchKey.Select(name => indexes[name]).ToArray();
            var budget = new ScanBudget(maxRows, maxBytes);
            using var leftAttachment = await left.OpenAnotherAsync(token).ConfigureAwait(false);
            using var leftSnapshot = await leftAttachment.BeginReadOnlySnapshotAsync(token).ConfigureAwait(false);
            using var rightAttachment = ReferenceEquals(left, right) ? null : await right.OpenAnotherAsync(token).ConfigureAwait(false);
            using var rightSnapshot = rightAttachment is null ? null : await rightAttachment.BeginReadOnlySnapshotAsync(token).ConfigureAwait(false);

            var leftRows = await ReadAsync(leftSnapshot, leftTable, columns, shape.LeftMetadata, keyIndexes, Strings.DataCompare_Left, budget, token).ConfigureAwait(false);
            var rightRows = await ReadAsync(rightSnapshot ?? leftSnapshot, rightTable, columns, shape.RightMetadata, keyIndexes, Strings.DataCompare_Right, budget, token).ConfigureAwait(false);
            return CompareRows(leftRows, rightRows, columns, token);
        }, token);

    private static async Task<Dictionary<RowKey, object?[]>> ReadAsync(IDatabaseTransaction snapshot, string table,
        IReadOnlyList<ComparisonColumn> columns, IReadOnlyList<ResultColumn> plannedMetadata,
        int[] keyIndexes, string side, ScanBudget budget, CancellationToken token)
    {
        var names = columns.Select(column => TableQuery.Quote(column.Name)).ToArray();
        var select = Select(table, names);
        // Validate the uncast metadata on the same snapshot used for the scan. Casting an exact
        // numeric result to text avoids System.Decimal rounding in the bridge.
        var metadata = await snapshot.ExecuteAsync(MetadataSql(table), cancellationToken: token).ConfigureAwait(false);
        if (!metadata.Columns.Select(ColumnSignature).SequenceEqual(plannedMetadata.Select(ColumnSignature)))
            throw new TableComparisonException(Format(Strings.DataCompare_ColumnChanged, table));
        if (columns.Any(column => column.IsExactDecimal))
            select = Select(table, columns.Select((column, i) => column.IsExactDecimal
                ? $"cast({names[i]} as varchar(100) character set ascii) as {names[i]}" : names[i]));

        using var cursor = await snapshot.OpenQueryAsync(select, BatchSize, token).ConfigureAwait(false);
        ValidateProjection(cursor.First, table, columns);
        var rows = new Dictionary<RowKey, object?[]>();
        var batch = cursor.First.Rows;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            foreach (var row in batch)
            {
                budget.Add(row, rows.Count, side);
                var key = new object[keyIndexes.Length];
                for (var i = 0; i < key.Length; i++)
                {
                    var index = keyIndexes[i];
                    var value = row[index] ?? throw new TableComparisonException(Format(Strings.DataCompare_NullKey, side));
                    key[i] = columns[index].IsExactDecimal ? NormalizeNumber((string)value) : value;
                }
                if (!rows.TryAdd(new(key), row))
                    throw new TableComparisonException(Format(Strings.DataCompare_DuplicateKey, side));
            }
            if (cursor.IsFinished)
                return rows;
            batch = await cursor.FetchAsync(BatchSize, token).ConfigureAwait(false);
        }
    }

    private static (string Name, ResultColumnKind Kind, string Type, int Charset) ColumnSignature(ResultColumn column) =>
        (column.Name, column.Kind, column.TypeName, column.CharacterSetId);

    private static void ValidateProjection(QueryResultData result, string table, IReadOnlyList<ComparisonColumn> expected)
    {
        if (result.Columns.Count != expected.Count)
            throw new TableComparisonException(Format(Strings.DataCompare_ColumnChanged, table));
        for (var i = 0; i < expected.Count; i++)
        {
            var column = result.Columns[i];
            var planned = expected[i];
            var kind = planned.IsExactDecimal ? ResultColumnKind.Text : planned.Kind;
            if (column.Name != planned.Name || column.Kind != kind || !Supported(column)
                || (IsTimeZone(column) || planned.TypeName.EndsWith("WITH TIME ZONE", StringComparison.Ordinal))
                   && column.TypeName != planned.TypeName)
                throw new TableComparisonException(Format(Strings.DataCompare_ColumnChanged, table));
        }
    }

    private static TableComparisonResult CompareRows(Dictionary<RowKey, object?[]> left, Dictionary<RowKey, object?[]> right,
        IReadOnlyList<ComparisonColumn> columns, CancellationToken token)
    {
        var differences = new List<RowDifference>();
        var leftOnly = 0;
        var changed = 0;
        var equal = 0;
        foreach (var (key, a) in left)
        {
            token.ThrowIfCancellationRequested();
            if (!right.Remove(key, out var b))
            {
                differences.Add(new(RowDifferenceKind.LeftOnly, a, null));
                leftOnly++;
                continue;
            }

            var column = 0;
            while (column < columns.Count && ValuesEqual(a[column], b[column], columns[column]))
                column++;
            if (column == columns.Count)
                equal++;
            else
            {
                differences.Add(new(RowDifferenceKind.Changed, a, b));
                changed++;
            }
        }
        foreach (var row in right.Values)
        {
            token.ThrowIfCancellationRequested();
            differences.Add(new(RowDifferenceKind.RightOnly, null, row));
        }
        return new(differences, leftOnly, right.Count, changed, equal);
    }

    public static bool ValuesEqual(object? left, object? right, ComparisonColumn column) =>
        EqualValue(left, right) || column.IsExactDecimal && left is string a && right is string b
            && NormalizeNumber(a) == NormalizeNumber(b);

    private static bool EqualValue(object? left, object? right) => left is byte[] bytes && right is byte[] other
        ? bytes.AsSpan().SequenceEqual(other) : Equals(left, right);

    // Firebird can render equivalent DECFLOAT values with different scales or exponents.
    // Normalize their coefficient and exponent without passing through a machine number.
    private static string NormalizeNumber(string value)
    {
        var text = value.AsSpan().Trim();
        var negative = text.StartsWith("-", StringComparison.Ordinal);
        if (negative || text.StartsWith("+", StringComparison.Ordinal))
            text = text[1..];
        if (text.IsEmpty || !char.IsAsciiDigit(text[0]))
            return value;

        var exponentOffset = text.IndexOfAny('e', 'E');
        var exponent = 0;
        if (exponentOffset >= 0)
        {
            exponent = int.Parse(text[(exponentOffset + 1)..], CultureInfo.InvariantCulture);
            text = text[..exponentOffset];
        }
        var dot = text.IndexOf('.');
        var digits = text.ToString();
        if (dot >= 0)
        {
            exponent -= text.Length - dot - 1;
            digits = digits.Remove(dot, 1);
        }
        digits = digits.TrimStart('0');
        if (digits.Length == 0)
            return "0";

        var coefficient = digits.TrimEnd('0');
        exponent += digits.Length - coefficient.Length;
        return string.Create(CultureInfo.InvariantCulture, $"{(negative ? "-" : "")}{coefficient}e{exponent}");
    }

    private static string Select(string table, IEnumerable<string> fields) =>
        $"select {string.Join(", ", fields)} from {TableQuery.Quote(table)}";

    private static string MetadataSql(string table) => $"select * from {TableQuery.Quote(table)} where 1 = 0";

    private static string Format(string template, params object[] values) =>
        string.Format(CultureInfo.CurrentCulture, template, values);

    private sealed class RowKey(object[] values) : IEquatable<RowKey>
    {
        private readonly object[] _values = values;

        public bool Equals(RowKey? other)
        {
            if (other is null || _values.Length != other._values.Length)
                return false;
            for (var i = 0; i < _values.Length; i++)
            {
                if (!EqualValue(_values[i], other._values[i]))
                    return false;
            }
            return true;
        }

        public override bool Equals(object? obj) => obj is RowKey other && Equals(other);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            foreach (var value in _values)
            {
                if (value is byte[] bytes)
                    hash.AddBytes(bytes);
                else
                    hash.Add(value);
            }
            return hash.ToHashCode();
        }
    }

    private sealed class ScanBudget(int maxRows, long maxBytes)
    {
        private long _used;

        public void Add(object?[] row, int rowsOnSide, string side)
        {
            if (rowsOnSide >= maxRows)
                throw new TableComparisonException(Format(Strings.DataCompare_RowLimit, side, maxRows));

            // Conservatively account for row/key arrays, dictionary entries, boxed values and
            // possible normalized key strings, in addition to the variable-sized payloads.
            _used += 256 + 56L * row.Length;
            foreach (var value in row)
                _used += value switch { string text => 4L * text.Length, byte[] bytes => bytes.Length, _ => 0 };
            if (_used > maxBytes)
                throw new TableComparisonException(Format(Strings.DataCompare_MemoryLimit, ValueFormatter.FormatSize(maxBytes, CultureInfo.CurrentCulture)));
        }
    }
}
