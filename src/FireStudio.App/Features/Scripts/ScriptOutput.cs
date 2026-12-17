using System.Globalization;
using System.IO;
using System.Text;
using FireStudio.App.Connections;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Scripts;

internal static class ScriptOutput
{
    // Text fields use CSV quoting. The unquoted NULL marker is reserved for a database null.
    internal static async Task WriteAsync(TextWriter writer, IQueryCursor cursor, CancellationToken token)
    {
        var result = cursor.First;
        await writer.WriteLineAsync(string.Join(',', result.Columns.Select(c => Field(c.Name))).AsMemory(), token);
        IReadOnlyList<object?[]> rows = result.Rows;
        while (true)
        {
            await WriteRowsAsync(writer, rows, token);
            token.ThrowIfCancellationRequested();
            if (cursor.IsFinished)
                break;
            rows = await cursor.FetchAsync(1000, token);
        }
        await writer.FlushAsync(token);
    }

    internal static async Task WriteAsync(TextWriter writer, IReadOnlyList<ResultColumn> columns,
        IEnumerable<object?[]> rows, CancellationToken token)
    {
        await writer.WriteLineAsync(string.Join(',', columns.Select(c => Field(c.Name))).AsMemory(), token);
        await WriteRowsAsync(writer, rows, token);
    }

    private static async Task WriteRowsAsync(TextWriter writer, IEnumerable<object?[]> rows, CancellationToken token)
    {
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            await writer.WriteLineAsync(string.Join(',', row.Select(Field)).AsMemory(), token);
        }
    }

    internal static async Task SaveCsvAsync(string path, Func<TextWriter, Task> write, CancellationToken token)
    {
        var fullPath = Path.GetFullPath(path);
        var temporary = Path.Combine(Path.GetDirectoryName(fullPath)!, $".firestudio-{Guid.NewGuid():N}.csv");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, FileOptions.Asynchronous))
            await using (var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\r\n" })
                await write(writer);

            token.ThrowIfCancellationRequested();
            File.Move(temporary, fullPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static string Field(object? value)
    {
        if (value is null or DBNull)
            return "NULL";
        var text = value switch
        {
            byte[] bytes => Convert.ToHexString(bytes),
            DateOnly date => date.ToString("O", CultureInfo.InvariantCulture),
            TimeOnly time => time.ToString("O", CultureInfo.InvariantCulture),
            DateTime date => date.ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset instant => instant.ToString("O", CultureInfo.InvariantCulture),
            IFormattable formatted => formatted.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };
        return text.Length == 0 || text == "NULL" || text.IndexOfAny([',', '"', '\r', '\n']) >= 0
            ? "\"" + text.Replace("\"", "\"\"") + "\""
            : text;
    }
}
