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
    private const int BatchSize = 512;
    private const int DefaultMaxRowsPerSide = int.MaxValue;
    private const long DefaultMaxRetainedBytes = 1024L * 1024 * 1024;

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

    private static bool CanStreamSorted(IReadOnlyList<ComparisonColumn> columns, int[] keyIndexes)
    {
        foreach (var index in keyIndexes)
        {
            var col = columns[index];
            var sortable = col.Kind switch
            {
                ResultColumnKind.Integer or ResultColumnKind.Boolean or ResultColumnKind.Date or ResultColumnKind.Time => true,
                ResultColumnKind.Timestamp => !col.TypeName.EndsWith("WITH TIME ZONE", StringComparison.Ordinal),
                _ => false,
            };
            if (!sortable)
                return false;
        }
        return true;
    }

    public static Task<TableComparisonResult> CompareAsync(
        IDatabaseSession left, IDatabaseSession right, string leftTable, string rightTable,
        ComparisonShape shape, IReadOnlyList<string> matchKey, CancellationToken token,
        int maxRows = DefaultMaxRowsPerSide, long maxBytes = DefaultMaxRetainedBytes) =>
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

            var effectiveRight = rightSnapshot ?? leftSnapshot;
            if (CanStreamSorted(columns, keyIndexes))
                return await StreamSortedAsync(leftSnapshot, effectiveRight, leftTable, rightTable, columns, shape, keyIndexes, budget, token).ConfigureAwait(false);

            var leftRows = await ReadHashAsync(leftSnapshot, leftTable, columns, shape.LeftMetadata, keyIndexes, Strings.DataCompare_Left, budget, token).ConfigureAwait(false);
            return await CompareStreamingRightHashAsync(effectiveRight, rightTable, columns, shape.RightMetadata, keyIndexes, leftRows, budget, token).ConfigureAwait(false);
        }, token);

    private static async Task<TableComparisonResult> StreamSortedAsync(
        IDatabaseTransaction leftSnapshot, IDatabaseTransaction rightSnapshot,
        string leftTable, string rightTable, IReadOnlyList<ComparisonColumn> columns,
        ComparisonShape shape, int[] keyIndexes, ScanBudget budget, CancellationToken token)
    {
        var orderBy = string.Join(", ", keyIndexes.Select(i => $"{TableQuery.Quote(columns[i].Name)} ASC"));
        await using var leftStream = await RowStream.OpenAsync(leftSnapshot, leftTable, columns, shape.LeftMetadata, keyIndexes, Strings.DataCompare_Left, orderBy, budget, token).ConfigureAwait(false);
        await using var rightStream = await RowStream.OpenAsync(rightSnapshot, rightTable, columns, shape.RightMetadata, keyIndexes, Strings.DataCompare_Right, orderBy, budget, token).ConfigureAwait(false);

        var differences = new List<RowDifference>();
        var leftOnly = 0;
        var rightOnly = 0;
        var changed = 0;
        var equal = 0;

        var hasLeft = await leftStream.MoveNextAsync(token).ConfigureAwait(false);
        bool hasRight;
        try
        {
            hasRight = await rightStream.MoveNextAsync(token).ConfigureAwait(false);
        }
        catch (TableComparisonException) when (hasLeft)
        {
            // Preserve Left-before-Right error precedence (e.g. duplicate key on Left vs NULL key on Right).
            while (await leftStream.MoveNextAsync(token).ConfigureAwait(false)) { }
            throw;
        }

        while (hasLeft && hasRight)
        {
            token.ThrowIfCancellationRequested();
            var cmp = CompareKeys(leftStream.CurrentKey!, rightStream.CurrentKey!);
            if (cmp < 0)
            {
                budget.Retain(leftStream.CurrentRow!);
                differences.Add(new(RowDifferenceKind.LeftOnly, leftStream.CurrentRow, null));
                leftOnly++;
                hasLeft = await leftStream.MoveNextAsync(token).ConfigureAwait(false);
            }
            else if (cmp > 0)
            {
                budget.Retain(rightStream.CurrentRow!);
                differences.Add(new(RowDifferenceKind.RightOnly, null, rightStream.CurrentRow));
                rightOnly++;
                hasRight = await rightStream.MoveNextAsync(token).ConfigureAwait(false);
            }
            else
            {
                var leftRow = leftStream.CurrentRow!;
                var rightRow = rightStream.CurrentRow!;
                if (RowsEqual(leftRow, rightRow, columns))
                {
                    equal++;
                }
                else
                {
                    budget.Retain(leftRow);
                    budget.Retain(rightRow);
                    differences.Add(new(RowDifferenceKind.Changed, leftRow, rightRow));
                    changed++;
                }

                hasLeft = await leftStream.MoveNextAsync(token).ConfigureAwait(false);
                hasRight = await rightStream.MoveNextAsync(token).ConfigureAwait(false);
            }
        }

        while (hasLeft)
        {
            token.ThrowIfCancellationRequested();
            budget.Retain(leftStream.CurrentRow!);
            differences.Add(new(RowDifferenceKind.LeftOnly, leftStream.CurrentRow, null));
            leftOnly++;
            hasLeft = await leftStream.MoveNextAsync(token).ConfigureAwait(false);
        }

        while (hasRight)
        {
            token.ThrowIfCancellationRequested();
            budget.Retain(rightStream.CurrentRow!);
            differences.Add(new(RowDifferenceKind.RightOnly, null, rightStream.CurrentRow));
            rightOnly++;
            hasRight = await rightStream.MoveNextAsync(token).ConfigureAwait(false);
        }

        return new(differences, leftOnly, rightOnly, changed, equal);
    }

    private static async Task<Dictionary<RowKey, object?[]>> ReadHashAsync(
        IDatabaseTransaction snapshot, string table,
        IReadOnlyList<ComparisonColumn> columns, IReadOnlyList<ResultColumn> plannedMetadata,
        int[] keyIndexes, string side, ScanBudget budget, CancellationToken token)
    {
        var select = await PrepareValidatedSelectAsync(snapshot, table, columns, plannedMetadata, orderBy: null, token).ConfigureAwait(false);
        using var cursor = await snapshot.OpenQueryAsync(select, BatchSize, token).ConfigureAwait(false);
        ValidateProjection(cursor.First, table, columns);
        var rows = new Dictionary<RowKey, object?[]>();
        var batch = cursor.First.Rows;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            foreach (var row in batch)
            {
                budget.CheckRowLimit(rows.Count, side);
                budget.Retain(row);
                var key = ExtractKey(row, columns, keyIndexes, side);
                if (!rows.TryAdd(new(key), row))
                    throw new TableComparisonException(Format(Strings.DataCompare_DuplicateKey, side));
            }
            if (cursor.IsFinished)
                return rows;
            batch = await cursor.FetchAsync(BatchSize, token).ConfigureAwait(false);
        }
    }

    private static async Task<TableComparisonResult> CompareStreamingRightHashAsync(
        IDatabaseTransaction snapshot, string table,
        IReadOnlyList<ComparisonColumn> columns, IReadOnlyList<ResultColumn> plannedMetadata,
        int[] keyIndexes, Dictionary<RowKey, object?[]> leftRows, ScanBudget budget, CancellationToken token)
    {
        var select = await PrepareValidatedSelectAsync(snapshot, table, columns, plannedMetadata, orderBy: null, token).ConfigureAwait(false);
        using var cursor = await snapshot.OpenQueryAsync(select, BatchSize, token).ConfigureAwait(false);
        ValidateProjection(cursor.First, table, columns);

        var differences = new List<RowDifference>();
        var seenRightKeys = new HashSet<RowKey>();
        var rightCount = 0;
        var rightOnly = 0;
        var changed = 0;
        var equal = 0;

        var batch = cursor.First.Rows;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            foreach (var row in batch)
            {
                budget.CheckRowLimit(rightCount, Strings.DataCompare_Right);
                budget.CheckInFlight(row);
                rightCount++;

                var key = new RowKey(ExtractKey(row, columns, keyIndexes, Strings.DataCompare_Right));
                if (!seenRightKeys.Add(key))
                    throw new TableComparisonException(Format(Strings.DataCompare_DuplicateKey, Strings.DataCompare_Right));

                if (!leftRows.Remove(key, out var leftRow))
                {
                    budget.Retain(row);
                    differences.Add(new(RowDifferenceKind.RightOnly, null, row));
                    rightOnly++;
                }
                else if (RowsEqual(leftRow, row, columns))
                {
                    budget.Release(leftRow);
                    equal++;
                }
                else
                {
                    budget.Retain(row);
                    differences.Add(new(RowDifferenceKind.Changed, leftRow, row));
                    changed++;
                }
            }
            if (cursor.IsFinished)
                break;
            batch = await cursor.FetchAsync(BatchSize, token).ConfigureAwait(false);
        }

        foreach (var leftRow in leftRows.Values)
        {
            token.ThrowIfCancellationRequested();
            differences.Add(new(RowDifferenceKind.LeftOnly, leftRow, null));
        }

        return new(differences, leftRows.Count, rightOnly, changed, equal);
    }

    private static async Task<string> PrepareValidatedSelectAsync(
        IDatabaseTransaction snapshot, string table,
        IReadOnlyList<ComparisonColumn> columns, IReadOnlyList<ResultColumn> plannedMetadata,
        string? orderBy, CancellationToken token)
    {
        var names = columns.Select(column => TableQuery.Quote(column.Name)).ToArray();
        // Validate the uncast metadata on the same snapshot used for the scan. Casting an exact
        // numeric result to text avoids System.Decimal rounding in the bridge.
        var metadata = await snapshot.ExecuteAsync(MetadataSql(table), cancellationToken: token).ConfigureAwait(false);
        if (!metadata.Columns.Select(ColumnSignature).SequenceEqual(plannedMetadata.Select(ColumnSignature)))
            throw new TableComparisonException(Format(Strings.DataCompare_ColumnChanged, table));

        var select = columns.Any(column => column.IsExactDecimal)
            ? Select(table, columns.Select((column, i) => column.IsExactDecimal
                ? $"cast({names[i]} as varchar(100) character set ascii) as {names[i]}" : names[i]))
            : Select(table, names);
        return string.IsNullOrEmpty(orderBy) ? select : $"{select} order by {orderBy}";
    }

    private static object[] ExtractKey(object?[] row, IReadOnlyList<ComparisonColumn> columns, int[] keyIndexes, string side)
    {
        var key = new object[keyIndexes.Length];
        for (var i = 0; i < key.Length; i++)
        {
            var index = keyIndexes[i];
            var value = row[index] ?? throw new TableComparisonException(Format(Strings.DataCompare_NullKey, side));
            key[i] = columns[index].IsExactDecimal ? NormalizeNumber((string)value) : value;
        }
        return key;
    }

    private static bool RowsEqual(object?[] left, object?[] right, IReadOnlyList<ComparisonColumn> columns)
    {
        for (var i = 0; i < columns.Count; i++)
        {
            if (!ValuesEqual(left[i], right[i], columns[i]))
                return false;
        }
        return true;
    }

    private static int CompareKeys(object[] left, object[] right)
    {
        for (var i = 0; i < left.Length; i++)
        {
            var cmp = ((IComparable)left[i]).CompareTo(right[i]);
            if (cmp != 0)
                return cmp;
        }
        return 0;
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

    private sealed class RowStream : IAsyncDisposable
    {
        private readonly IQueryCursor _cursor;
        private readonly IReadOnlyList<ComparisonColumn> _columns;
        private readonly int[] _keyIndexes;
        private readonly string _side;
        private readonly ScanBudget _budget;
        private IReadOnlyList<object?[]> _batch;
        private int _index;
        private int _rowsRead;
        private object[]? _previousKey;

        private RowStream(IQueryCursor cursor, IReadOnlyList<ComparisonColumn> columns, int[] keyIndexes, string side, ScanBudget budget)
        {
            _cursor = cursor;
            _columns = columns;
            _keyIndexes = keyIndexes;
            _side = side;
            _budget = budget;
            _batch = cursor.First.Rows;
        }

        public object?[]? CurrentRow { get; private set; }
        public object[]? CurrentKey { get; private set; }

        public static async Task<RowStream> OpenAsync(
            IDatabaseTransaction snapshot, string table, IReadOnlyList<ComparisonColumn> columns,
            IReadOnlyList<ResultColumn> plannedMetadata, int[] keyIndexes, string side,
            string orderBy, ScanBudget budget, CancellationToken token)
        {
            var select = await PrepareValidatedSelectAsync(snapshot, table, columns, plannedMetadata, orderBy, token).ConfigureAwait(false);
            var cursor = await snapshot.OpenQueryAsync(select, BatchSize, token).ConfigureAwait(false);
            try
            {
                ValidateProjection(cursor.First, table, columns);
                return new(cursor, columns, keyIndexes, side, budget);
            }
            catch
            {
                cursor.Dispose();
                throw;
            }
        }

        public async Task<bool> MoveNextAsync(CancellationToken token)
        {
            while (_index >= _batch.Count)
            {
                if (_cursor.IsFinished)
                {
                    CurrentRow = null;
                    CurrentKey = null;
                    return false;
                }
                _batch = await _cursor.FetchAsync(BatchSize, token).ConfigureAwait(false);
                _index = 0;
            }

            var row = _batch[_index++];
            _budget.CheckRowLimit(_rowsRead, _side);
            _budget.CheckInFlight(row);
            var key = ExtractKey(row, _columns, _keyIndexes, _side);
            if (_previousKey is not null && CompareKeys(_previousKey, key) == 0)
                throw new TableComparisonException(Format(Strings.DataCompare_DuplicateKey, _side));

            _rowsRead++;
            _previousKey = key;
            CurrentRow = row;
            CurrentKey = key;
            return true;
        }

        public ValueTask DisposeAsync()
        {
            _cursor.Dispose();
            return ValueTask.CompletedTask;
        }
    }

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
        private long _retained;

        public void CheckRowLimit(int rowsOnSide, string side)
        {
            if (rowsOnSide >= maxRows)
                throw new TableComparisonException(Format(Strings.DataCompare_RowLimit, side, maxRows));
        }

        public void CheckInFlight(object?[] row)
        {
            if (RowBytes(row) > maxBytes)
                throw Exceeded();
        }

        public void Retain(object?[] row)
        {
            _retained += RowBytes(row);
            if (_retained > maxBytes)
                throw Exceeded();
        }

        public void Release(object?[] row) =>
            _retained = Math.Max(0, _retained - RowBytes(row));

        private static long RowBytes(object?[] row)
        {
            // Conservatively account for row/key arrays, dictionary entries, boxed values and
            // possible normalized key strings, in addition to the variable-sized payloads.
            var bytes = 256 + 56L * row.Length;
            foreach (var value in row)
                bytes += value switch { string text => 4L * text.Length, byte[] data => data.Length, _ => 0 };
            return bytes;
        }

        private TableComparisonException Exceeded() =>
            new(Format(Strings.DataCompare_MemoryLimit, ValueFormatter.FormatSize(maxBytes, CultureInfo.CurrentCulture)));
    }
}
