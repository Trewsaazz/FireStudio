using System.Diagnostics;
using System.Globalization;
using FireStudio.App.Connections;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SqlEditor;

public sealed record TableExecutionStat(
    string TableName,
    long IndexedReads,
    long NaturalReads,
    long Inserts,
    long Updates,
    long Deletes,
    long Backouts,
    long Purges,
    long Expunges)
{
    public bool HasNaturalReads => NaturalReads > 0;

    public long TotalActivity => IndexedReads + NaturalReads + Inserts + Updates + Deletes + Backouts + Purges + Expunges;
}

public sealed record QueryExecutionStatsData(
    TimeSpan Elapsed,
    long PageReads,
    long PageWrites,
    long PageFetches,
    long PageMarks,
    long MemoryUsedDelta,
    long MaxMemoryUsed,
    IReadOnlyList<TableExecutionStat> Tables)
{
    public long TotalIndexedReads => Tables.Sum(t => t.IndexedReads);
    public long TotalNaturalReads => Tables.Sum(t => t.NaturalReads);
    public long TotalInserts => Tables.Sum(t => t.Inserts);
    public long TotalUpdates => Tables.Sum(t => t.Updates);
    public long TotalDeletes => Tables.Sum(t => t.Deletes);

    public string MemoryDeltaDisplay => FormatBytes(MemoryUsedDelta);
    public string MaxMemoryDisplay => FormatBytes(MaxMemoryUsed);

    private static string FormatBytes(long bytes)
    {
        var abs = Math.Abs(bytes);
        var sign = bytes < 0 ? "-" : string.Empty;
        return abs switch
        {
            < 1024 => $"{sign}{abs} B",
            < 1024 * 1024 => $"{sign}{abs / 1024.0:F1} KB",
            _ => $"{sign}{abs / (1024.0 * 1024.0):F2} MB",
        };
    }
}

public sealed record ProfilerLineStat(
    string RoutineName,
    string RoutineType,
    int LineNumber,
    int ColumnNumber,
    long Counter,
    double MinElapsedMs,
    double MaxElapsedMs,
    double TotalElapsedMs,
    double AvgElapsedMs);

public sealed record ProfilerReportData(
    long ProfileId,
    TimeSpan WallElapsed,
    IReadOnlyList<ProfilerLineStat> Lines)
{
    public string Summary => string.Format(
        CultureInfo.CurrentCulture,
        Strings.SqlEditor_ProfilerSummary,
        ProfileId,
        Lines.Count,
        WallElapsed.TotalMilliseconds);
}

public sealed record ExecutionStatsSnapshot(
    long PageReads,
    long PageWrites,
    long PageFetches,
    long PageMarks,
    long MemoryUsed,
    long MaxMemoryUsed,
    IReadOnlyDictionary<string, TableExecutionStat> Tables);

public sealed record ProfilerRunResult(
    QueryResultData Result,
    ProfilerReportData Report);

public static class QueryExecutionStats
{
    private const string IoMemorySql = """
        select i.mon$page_reads, i.mon$page_writes, i.mon$page_fetches, i.mon$page_marks,
               m.mon$memory_used, m.mon$max_memory_used
        from mon$attachments a
        left join mon$io_stats i on i.mon$stat_id = a.mon$stat_id and i.mon$stat_group = 1
        left join mon$memory_usage m on m.mon$stat_id = a.mon$stat_id and m.mon$stat_group = 1
        where a.mon$attachment_id = current_connection
        """;

    private const string TableStatsSql = """
        select trim(trailing from ts.mon$table_name),
               r.mon$record_idx_reads, r.mon$record_seq_reads,
               r.mon$record_inserts, r.mon$record_updates, r.mon$record_deletes,
               r.mon$record_backouts, r.mon$record_purges, r.mon$record_expunges
        from mon$attachments a
        join mon$table_stats ts on ts.mon$stat_id = a.mon$stat_id and ts.mon$stat_group = 1
        join mon$record_stats r on r.mon$stat_id = ts.mon$record_stat_id
        where a.mon$attachment_id = current_connection
        """;

    public static async Task<ExecutionStatsSnapshot?> TryCaptureSnapshotAsync(
        EditorConnection connection,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var ioResult = await connection.ExecuteAsync(IoMemorySql, maxRows: 1, cancellationToken);
            if (ioResult.Rows.Count == 0 || ioResult.Rows[0].Length < 6)
                return null;

            var ioRow = ioResult.Rows[0];
            var tableResult = await connection.ExecuteAsync(TableStatsSql, maxRows: 2000, cancellationToken);
            var tables = new Dictionary<string, TableExecutionStat>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in tableResult.Rows)
            {
                if (row.Length < 9)
                    continue;
                var name = (row[0] as string ?? string.Empty).Trim();
                if (name.Length == 0 || name.StartsWith("MON$", StringComparison.OrdinalIgnoreCase))
                    continue;

                var stat = new TableExecutionStat(
                    name,
                    ToLong(row[1]),
                    ToLong(row[2]),
                    ToLong(row[3]),
                    ToLong(row[4]),
                    ToLong(row[5]),
                    ToLong(row[6]),
                    ToLong(row[7]),
                    ToLong(row[8]));

                if (tables.TryGetValue(name, out var existing))
                {
                    tables[name] = new TableExecutionStat(
                        name,
                        existing.IndexedReads + stat.IndexedReads,
                        existing.NaturalReads + stat.NaturalReads,
                        existing.Inserts + stat.Inserts,
                        existing.Updates + stat.Updates,
                        existing.Deletes + stat.Deletes,
                        existing.Backouts + stat.Backouts,
                        existing.Purges + stat.Purges,
                        existing.Expunges + stat.Expunges);
                }
                else
                {
                    tables[name] = stat;
                }
            }

            return new ExecutionStatsSnapshot(
                ToLong(ioRow[0]),
                ToLong(ioRow[1]),
                ToLong(ioRow[2]),
                ToLong(ioRow[3]),
                ToLong(ioRow[4]),
                ToLong(ioRow[5]),
                tables);
        }
        catch (CoreException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    public static QueryExecutionStatsData ComputeDelta(
        ExecutionStatsSnapshot before,
        ExecutionStatsSnapshot after,
        TimeSpan elapsed)
    {
        var tables = new List<TableExecutionStat>();
        foreach (var (name, afterStat) in after.Tables)
        {
            before.Tables.TryGetValue(name, out var beforeStat);
            var delta = new TableExecutionStat(
                name,
                Math.Max(0, afterStat.IndexedReads - (beforeStat?.IndexedReads ?? 0)),
                Math.Max(0, afterStat.NaturalReads - (beforeStat?.NaturalReads ?? 0)),
                Math.Max(0, afterStat.Inserts - (beforeStat?.Inserts ?? 0)),
                Math.Max(0, afterStat.Updates - (beforeStat?.Updates ?? 0)),
                Math.Max(0, afterStat.Deletes - (beforeStat?.Deletes ?? 0)),
                Math.Max(0, afterStat.Backouts - (beforeStat?.Backouts ?? 0)),
                Math.Max(0, afterStat.Purges - (beforeStat?.Purges ?? 0)),
                Math.Max(0, afterStat.Expunges - (beforeStat?.Expunges ?? 0)));

            if (delta.TotalActivity > 0)
                tables.Add(delta);
        }

        tables.Sort((a, b) => b.TotalActivity.CompareTo(a.TotalActivity));

        return new QueryExecutionStatsData(
            elapsed,
            Math.Max(0, after.PageReads - before.PageReads),
            Math.Max(0, after.PageWrites - before.PageWrites),
            Math.Max(0, after.PageFetches - before.PageFetches),
            Math.Max(0, after.PageMarks - before.PageMarks),
            after.MemoryUsed - before.MemoryUsed,
            after.MaxMemoryUsed,
            tables);
    }

    public static async Task<ProfilerRunResult> RunFirebird5ProfilerAsync(
        EditorConnection connection,
        string sql,
        int maxRows,
        CancellationToken cancellationToken = default)
    {
        var startResult = await connection.ExecuteAsync(
            "select rdb$profiler.start_session('FireStudio', null, null, 'Default_Profiler') from rdb$database",
            maxRows: 1,
            cancellationToken);

        var profileId = startResult.Rows.Count > 0
            ? ToLong(startResult.Rows[0][0])
            : 0;

        QueryResultData queryResult;
        var sw = Stopwatch.StartNew();
        try
        {
            queryResult = await connection.ExecuteAsync(sql, maxRows: maxRows, cancellationToken);
        }
        finally
        {
            sw.Stop();
            try
            {
                await connection.ExecuteAsync(
                    "execute procedure rdb$profiler.finish_session(true)",
                    maxRows: 0,
                    CancellationToken.None);
            }
            catch
            {
                // Best-effort cleanup of the profiler session.
            }
        }

        var linesSql = $"""
            select trim(trailing from coalesce(package_name || '.', '') || coalesce(routine_name, '')),
                   trim(trailing from coalesce(statement_type, '')),
                   line_num,
                   column_num,
                   counter,
                   min_elapsed_time,
                   max_elapsed_time,
                   total_elapsed_time,
                   avg_elapsed_time
            from plg$prof_psql_stats_view
            where profile_id = {profileId.ToString(CultureInfo.InvariantCulture)}
            order by total_elapsed_time desc, line_num, column_num
            """;

        var linesResult = await connection.ExecuteAsync(linesSql, maxRows: 2000, cancellationToken);
        var lines = linesResult.Rows.Select(row => new ProfilerLineStat(
            (row[0] as string ?? string.Empty).Trim(),
            (row[1] as string ?? string.Empty).Trim(),
            ToInt(row[2]),
            ToInt(row[3]),
            ToLong(row[4]),
            ToLong(row[5]) / 1_000_000.0,
            ToLong(row[6]) / 1_000_000.0,
            ToLong(row[7]) / 1_000_000.0,
            ToLong(row[8]) / 1_000_000.0)).ToArray();

        return new ProfilerRunResult(
            queryResult,
            new ProfilerReportData(profileId, sw.Elapsed, lines));
    }

    private static long ToLong(object? value) =>
        value is null or DBNull ? 0L : Convert.ToInt64(value, CultureInfo.InvariantCulture);

    private static int ToInt(object? value) =>
        value is null or DBNull ? 0 : Convert.ToInt32(value, CultureInfo.InvariantCulture);
}
