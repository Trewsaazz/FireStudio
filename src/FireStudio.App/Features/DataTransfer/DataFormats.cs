using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security;
using System.Text;
using System.Text.Json;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.Bridge;

namespace FireStudio.App.Features.DataTransfer;

public sealed record JsonImportTable(IReadOnlyList<string> Columns, IReadOnlyList<object?[]> Rows);

/// <summary>
/// Streaming writers and readers for JSON, SQL scripts (INSERT / UPDATE OR INSERT), and Excel (.xlsx).
/// </summary>
public static class DataFormats
{
    public static void WriteJson(Stream stream, IReadOnlyList<ResultColumn> columns, IEnumerable<object?[]> rows)
    {
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        writer.WriteStartArray();
        foreach (var row in rows)
        {
            writer.WriteStartObject();
            for (var i = 0; i < columns.Count; i++)
            {
                writer.WritePropertyName(columns[i].Name);
                var val = i < row.Length ? row[i] : null;
                WriteJsonValue(writer, val);
            }
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    public static JsonImportTable ReadJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("JSON import requires a top-level array of row objects.");

        var columns = new List<string>();
        var colIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var rawObjects = new List<Dictionary<string, object?>>();

        foreach (var element in doc.RootElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Each item in the JSON array must be an object.");

            var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in element.EnumerateObject())
            {
                if (!colIndex.ContainsKey(prop.Name))
                {
                    colIndex[prop.Name] = columns.Count;
                    columns.Add(prop.Name);
                }
                dict[prop.Name] = ReadJsonValue(prop.Value);
            }
            rawObjects.Add(dict);
        }

        var rows = new List<object?[]>(rawObjects.Count);
        foreach (var dict in rawObjects)
        {
            var row = new object?[columns.Count];
            for (var i = 0; i < columns.Count; i++)
                dict.TryGetValue(columns[i], out row[i]);
            rows.Add(row);
        }

        return new JsonImportTable(columns, rows);
    }

    public static void WriteSqlScript(
        TextWriter writer,
        string tableName,
        IReadOnlyList<ResultColumn> columns,
        IEnumerable<object?[]> rows,
        bool updateOrInsert = false,
        IReadOnlyList<string>? matchingColumns = null)
    {
        var quotedTable = Ddl.Quote(tableName);
        var columnList = string.Join(", ", columns.Select(c => Ddl.Quote(c.Name)));
        var verb = updateOrInsert ? "update or insert into" : "insert into";
        var matchingClause = updateOrInsert && matchingColumns is { Count: > 0 }
            ? $" matching ({string.Join(", ", matchingColumns.Select(Ddl.Quote))})"
            : string.Empty;

        foreach (var row in rows)
        {
            var values = new string[columns.Count];
            for (var i = 0; i < columns.Count; i++)
                values[i] = FormatSqlLiteral(i < row.Length ? row[i] : null);

            writer.Write(verb);
            writer.Write(' ');
            writer.Write(quotedTable);
            writer.Write(" (");
            writer.Write(columnList);
            writer.Write(") values (");
            writer.Write(string.Join(", ", values));
            writer.Write(')');
            writer.Write(matchingClause);
            writer.WriteLine(';');
        }
    }

    public static void WriteXlsx(Stream stream, string sheetName, IReadOnlyList<ResultColumn> columns, IEnumerable<object?[]> rows)
    {
        var safeSheet = string.IsNullOrWhiteSpace(sheetName) ? "Sheet1" : sheetName;
        if (safeSheet.Length > 31)
            safeSheet = safeSheet[..31];

        using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);

        WriteZipEntry(archive, "[Content_Types].xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
              <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
            </Types>
            """);

        WriteZipEntry(archive, "_rels/.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """);

        WriteZipEntry(archive, "xl/workbook.xml", $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets>
                <sheet name="{EscapeXml(safeSheet)}" sheetId="1" r:id="rId1"/>
              </sheets>
            </workbook>
            """);

        WriteZipEntry(archive, "xl/_rels/workbook.xml.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
            </Relationships>
            """);

        var entry = archive.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Optimal);
        using var entryStream = entry.Open();
        using var writer = new StreamWriter(entryStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        writer.Write("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""");
        writer.Write("""<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>""");

        // Header row
        var rowNum = 1;
        writer.Write($"<row r=\"{rowNum}\">");
        for (var c = 0; c < columns.Count; c++)
            WriteXlsxStringCell(writer, ColumnRef(c, rowNum), columns[c].Name);
        writer.Write("</row>");

        foreach (var row in rows)
        {
            rowNum++;
            writer.Write($"<row r=\"{rowNum}\">");
            for (var c = 0; c < columns.Count; c++)
            {
                var val = c < row.Length ? row[c] : null;
                if (val is null)
                    continue;
                var cellRef = ColumnRef(c, rowNum);
                if (IsNumeric(val, out var numText))
                {
                    writer.Write($"<c r=\"{cellRef}\"><v>{numText}</v></c>");
                }
                else
                {
                    WriteXlsxStringCell(writer, cellRef, FormatCellText(val));
                }
            }
            writer.Write("</row>");
        }

        writer.Write("</sheetData></worksheet>");
    }

    private static void WriteJsonValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null or DBNull:
                writer.WriteNullValue();
                break;
            case bool b:
                writer.WriteBooleanValue(b);
                break;
            case sbyte or byte or short or ushort or int or uint or long or ulong:
                writer.WriteNumberValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));
                break;
            case float f:
                writer.WriteNumberValue(f);
                break;
            case double d:
                writer.WriteNumberValue(d);
                break;
            case decimal dec:
                writer.WriteNumberValue(dec);
                break;
            case DateTime dt:
                writer.WriteStringValue(dt.ToString("O", CultureInfo.InvariantCulture));
                break;
            case DateTimeOffset dto:
                writer.WriteStringValue(dto.ToString("O", CultureInfo.InvariantCulture));
                break;
            case DateOnly dOnly:
                writer.WriteStringValue(dOnly.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                break;
            case TimeOnly tOnly:
                writer.WriteStringValue(tOnly.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture));
                break;
            case byte[] bytes:
                writer.WriteBase64StringValue(bytes);
                break;
            default:
                writer.WriteStringValue(value.ToString());
                break;
        }
    }

    private static object? ReadJsonValue(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Number => element.GetRawText(),
        JsonValueKind.String => element.GetString(),
        _ => element.GetRawText(),
    };

    private static string FormatSqlLiteral(object? value) => value switch
    {
        null or DBNull => "null",
        bool b => b ? "true" : "false",
        sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal =>
            Convert.ToString(value, CultureInfo.InvariantCulture) ?? "null",
        DateTime dt => SqlString(dt.ToString("yyyy-MM-dd HH:mm:ss.ffff", CultureInfo.InvariantCulture)),
        DateOnly d => SqlString(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        TimeOnly t => SqlString(t.ToString("HH:mm:ss.ffff", CultureInfo.InvariantCulture)),
        byte[] bytes => $"x'{Convert.ToHexString(bytes)}'",
        _ => SqlString(value.ToString() ?? string.Empty),
    };

    private static string SqlString(string text) => $"'{text.Replace("'", "''", StringComparison.Ordinal)}'";

    private static bool IsNumeric(object value, out string text)
    {
        if (value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal)
        {
            text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "0";
            return true;
        }
        text = string.Empty;
        return false;
    }

    private static string FormatCellText(object value) => value switch
    {
        DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
        byte[] bytes => $"BLOB ({bytes.Length} B)",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    private static void WriteXlsxStringCell(StreamWriter writer, string cellRef, string text) =>
        writer.Write($"<c r=\"{cellRef}\" t=\"inlineStr\"><is><t>{EscapeXml(text)}</t></is></c>");

    private static string ColumnRef(int zeroBasedCol, int oneBasedRow)
    {
        var col = zeroBasedCol + 1;
        var letters = new StringBuilder();
        while (col > 0)
        {
            col--;
            letters.Insert(0, (char)('A' + (col % 26)));
            col /= 26;
        }
        return $"{letters}{oneBasedRow}";
    }

    private static string EscapeXml(string text) => SecurityElement.Escape(text) ?? string.Empty;

    private static void WriteZipEntry(ZipArchive archive, string path, string content)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
    }
}
