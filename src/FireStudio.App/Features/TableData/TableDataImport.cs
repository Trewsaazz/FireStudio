using System.Globalization;
using System.IO;
using System.Text;
using FireStudio.App.Connections;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.TableData;

internal static class TableDataImport
{
    internal static async Task<long> AppendCsvAsync(IDatabaseSession session, string table,
        IReadOnlyList<ResultColumn> columns, string path, CancellationToken token)
    {
        using var reader = new StreamReader(path, new UTF8Encoding(false, true));
        var headers = CsvRecordReader.Read(reader, token);
        if (headers is null)
            throw new FormatException(Strings.CsvImport_MissingHeader);

        IEnumerable<object?[]> Records()
        {
            while (CsvRecordReader.Read(reader, token) is { } row)
                yield return row;
        }

        return await AppendAsync(session, table, columns, headers, Records(), token);
    }

    private static async Task<long> AppendAsync(IDatabaseSession session, string table,
        IReadOnlyList<ResultColumn> columns, IReadOnlyList<string?> headers, IEnumerable<object?[]> records,
        CancellationToken token)
    {
        var mapped = MatchColumns(columns, headers);
        var sql = TableEdit.InsertSql(table, mapped.Select(column => column.Name).ToArray());
        long imported = 0;
        using var transaction = await session.BeginTransactionAsync(token);
        try
        {
            foreach (var row in records)
            {
                token.ThrowIfCancellationRequested();
                if (row.Length != mapped.Length)
                    throw new FormatException(string.Format(CultureInfo.CurrentCulture, Strings.CsvImport_ColumnCount, mapped.Length, row.Length));
                var parameters = new object?[mapped.Length];
                for (var index = 0; index < mapped.Length; index++)
                    parameters[index] = ReadValue(row[index], mapped[index].Kind);
                await transaction.ExecuteAsync(sql, parameters, cancellationToken: token);
                imported++;
            }
        }
        catch (Exception ex) when (ex is CoreException or FormatException or OverflowException or DecoderFallbackException)
        {
            throw new FormatException(string.Format(CultureInfo.CurrentCulture, Strings.CsvImport_RecordError, imported + 2, ex.Message), ex);
        }

        token.ThrowIfCancellationRequested();
        if (imported > 0)
            await transaction.CommitAsync();
        return imported;
    }

    private static ResultColumn[] MatchColumns(IReadOnlyList<ResultColumn> columns, IReadOnlyList<string?> headers)
    {
        var selected = new HashSet<string>(StringComparer.Ordinal);
        var mapped = new List<ResultColumn>(headers.Count);
        foreach (var header in headers)
        {
            if (string.IsNullOrEmpty(header))
                throw new FormatException(Strings.CsvImport_MissingHeader);

            var column = columns.FirstOrDefault(candidate => candidate.Name == header);
            if (column is null)
            {
                var insensitive = columns.Where(candidate => candidate.Name.Equals(header, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (insensitive.Length == 1)
                    column = insensitive[0];
            }
            if (column is null || column.Kind == ResultColumnKind.Unknown || !selected.Add(column.Name))
                throw new FormatException(string.Format(CultureInfo.CurrentCulture, Strings.CsvImport_InvalidHeader, header));
            mapped.Add(column);
        }
        return mapped.ToArray();
    }

    private static object? ReadValue(object? value, ResultColumnKind type) => value switch
    {
        null or DBNull => null,
        string text when type == ResultColumnKind.Binary => Convert.FromHexString(text),
        string text => TableEdit.ToParameter(ValueParser.Parse(text, type)),
        _ => TableEdit.ToParameter(value),
    };
}
