using System.Globalization;
using FireStudio.App.Connections;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.Bridge;

namespace FireStudio.App.Features.DataTransfer;

public enum DataPumpMode
{
    Insert,
    UpdateOrInsert,
}

public sealed record DataPumpOptions(
    string SourceSql,
    string TargetTable,
    DataPumpMode Mode,
    IReadOnlyList<string> MatchingColumns,
    bool ClearTargetFirst,
    int BatchSize = 500);

public sealed record DataPumpProgress(int RowsCopied, int BatchesProcessed);

/// <summary>
/// Streams rows from a source Firebird session and writes batched INSERT or UPDATE OR INSERT statements
/// into a target Firebird session.
/// </summary>
public static class DataPump
{
    public static async Task<DataPumpProgress> RunAsync(
        IDatabaseSession source,
        IDatabaseSession target,
        DataPumpOptions options,
        IProgress<DataPumpProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (target.Settings.ReadOnly)
            throw new InvalidOperationException("Target connection is read-only.");
        if (string.IsNullOrWhiteSpace(options.SourceSql))
            throw new ArgumentException("Source SQL is required.", nameof(options));
        if (string.IsNullOrWhiteSpace(options.TargetTable))
            throw new ArgumentException("Target table is required.", nameof(options));

        var batchSize = Math.Clamp(options.BatchSize, 1, 5000);
        // Dedicated attachments keep the main sessions free for the explorer, grids and completion.
        using var sourceAttachment = await source.OpenAnotherAsync(cancellationToken);
        using var targetAttachment = await target.OpenAnotherAsync(cancellationToken);

        using var cursor = await sourceAttachment.OpenQueryAsync(options.SourceSql, maxRows: batchSize, cancellationToken: cancellationToken);
        var columns = cursor.First.Columns;
        if (columns.Count == 0)
            return new DataPumpProgress(0, 0);

        var quotedTable = Ddl.Quote(options.TargetTable.Trim());
        var colList = string.Join(", ", columns.Select(c => Ddl.Quote(c.Name)));
        var placeholders = string.Join(", ", Enumerable.Repeat("?", columns.Count));
        var sql = options.Mode == DataPumpMode.UpdateOrInsert && options.MatchingColumns.Count > 0
            ? $"update or insert into {quotedTable} ({colList}) values ({placeholders}) matching ({string.Join(", ", options.MatchingColumns.Select(Ddl.Quote))})"
            : $"insert into {quotedTable} ({colList}) values ({placeholders})";

        var rowsCopied = 0;
        var batches = 0;

        // One transaction covers the optional clear and every batch, so any failure or cancel rolls it all back.
        using var tx = await targetAttachment.BeginTransactionAsync(cancellationToken);
        if (options.ClearTargetFirst)
            await tx.ExecuteAsync($"delete from {quotedTable}", cancellationToken: cancellationToken);

        if (cursor.First.Rows.Count > 0)
        {
            await WriteBatchAsync(tx, sql, cursor.First.Rows, cancellationToken);
            rowsCopied += cursor.First.Rows.Count;
            batches++;
            progress?.Report(new DataPumpProgress(rowsCopied, batches));
        }

        while (!cursor.IsFinished)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var next = await cursor.FetchAsync(batchSize, cancellationToken);
            if (next.Count == 0)
                break;

            await WriteBatchAsync(tx, sql, next, cancellationToken);
            rowsCopied += next.Count;
            batches++;
            progress?.Report(new DataPumpProgress(rowsCopied, batches));
        }

        cancellationToken.ThrowIfCancellationRequested();
        await tx.CommitAsync(cancellationToken);
        return new DataPumpProgress(rowsCopied, batches);
    }

    private static async Task WriteBatchAsync(
        IDatabaseTransaction tx,
        string sql,
        IReadOnlyList<object?[]> rows,
        CancellationToken cancellationToken)
    {
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parameters = new object?[row.Length];
            for (var i = 0; i < row.Length; i++)
                parameters[i] = ToBridgeParameter(row[i]);
            await tx.ExecuteAsync(sql, parameters: parameters, cancellationToken: cancellationToken);
        }
    }

    internal static object? ToBridgeParameter(object? value) => value switch
    {
        null or DBNull => null,
        byte[] bytes => bytes,
        DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss.ffff", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm:ss.ffff", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };
}
