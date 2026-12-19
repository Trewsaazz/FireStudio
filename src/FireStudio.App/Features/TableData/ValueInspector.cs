using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace FireStudio.App.Features.TableData;

public sealed record InspectedValue(string ColumnName, string FormatLabel, string FormattedText);

/// <summary>
/// Formats cell values (JSON, XML, binary hex, text, NULL) for the inline Table Data value inspector.
/// </summary>
public static class ValueInspector
{
    private static readonly JsonWriterOptions JsonFormatOptions = new() { Indented = true };

    public static InspectedValue Inspect(string columnName, object? value)
    {
        if (value is null or DBNull)
            return new InspectedValue(columnName, "NULL", "NULL");

        if (value is byte[] bytes)
        {
            if (TryDecodeUtf8(bytes, out var utf8Text))
                return InspectString(columnName, utf8Text);

            var preview = bytes.Take(4096).ToArray();
            var hex = string.Join(' ', preview.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
            if (bytes.Length > preview.Length)
                hex += $"\n… ({bytes.Length - preview.Length} more bytes)";
            return new InspectedValue(columnName, $"BLOB ({bytes.Length} B)", hex);
        }

        var text = value is IFormattable f
            ? f.ToString(null, CultureInfo.InvariantCulture)
            : value.ToString() ?? string.Empty;

        return InspectString(columnName, text);
    }

    private static InspectedValue InspectString(string columnName, string text)
    {
        var trimmed = text.Trim();
        if ((trimmed.StartsWith('{') || trimmed.StartsWith('[')) && TryPrettyJson(trimmed, out var json))
            return new InspectedValue(columnName, "JSON", json);

        if (trimmed.StartsWith('<') && TryPrettyXml(trimmed, out var xml))
            return new InspectedValue(columnName, "XML", xml);

        return new InspectedValue(columnName, "Text", text);
    }

    private static bool TryPrettyJson(string text, out string formatted)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            using var ms = new System.IO.MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, JsonFormatOptions))
                doc.WriteTo(writer);
            formatted = Encoding.UTF8.GetString(ms.ToArray());
            return true;
        }
        catch (JsonException)
        {
            formatted = string.Empty;
            return false;
        }
    }

    private static bool TryPrettyXml(string text, out string formatted)
    {
        try
        {
            var doc = XDocument.Parse(text);
            formatted = doc.ToString();
            return true;
        }
        catch (System.Xml.XmlException)
        {
            formatted = string.Empty;
            return false;
        }
    }

    private static bool TryDecodeUtf8(byte[] bytes, out string text)
    {
        try
        {
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            text = utf8.GetString(bytes);
            return text.All(ch => !char.IsControl(ch) || ch is '\r' or '\n' or '\t');
        }
        catch (DecoderFallbackException)
        {
            text = string.Empty;
            return false;
        }
    }
}
