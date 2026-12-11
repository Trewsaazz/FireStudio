using System.Globalization;
using System.IO;
using FireStudio.App.Connections;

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
            foreach (var row in rows)
                await writer.WriteLineAsync(string.Join(',', row.Select(Field)).AsMemory(), token);
            token.ThrowIfCancellationRequested();
            if (cursor.IsFinished)
                break;
            rows = await cursor.FetchAsync(1000, token);
        }
        await writer.FlushAsync(token);
    }

    private static string Field(object? value)
    {
        if (value is null or DBNull)
            return "NULL";
        var text = value switch
        {
            byte[] bytes => Convert.ToHexString(bytes),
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
