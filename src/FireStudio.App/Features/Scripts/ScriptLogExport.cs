using System.Globalization;
using System.Text;
using FireStudio.App.Resources;

namespace FireStudio.App.Features.Scripts;

// Exports script log entries as TSV (for clipboard copy), RFC 4180 CSV, or readable plain text.
public static class ScriptLogExport
{
    private const string LineEnd = "\r\n";

    private static readonly string[] Headers =
    [
        Strings.Script_LogColNumber,
        Strings.Script_LogColStatus,
        Strings.Script_LogColLine,
        Strings.Script_LogColStatement,
        Strings.Script_LogColOutcome,
        Strings.Script_LogColTime,
        Strings.Script_LogColMessage,
    ];

    public static string ToTsv(IEnumerable<ScriptLogEntry> entries) => Delimited(entries, '\t');

    public static string ToCsv(IEnumerable<ScriptLogEntry> entries) => Delimited(entries, ',');

    public static string ToText(IEnumerable<ScriptLogEntry> entries, string? summary = null)
    {
        var text = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(summary))
            text.Append(summary).Append(LineEnd).Append(LineEnd);

        foreach (var entry in entries)
        {
            text.Append('#').Append(entry.Ordinal.ToString(CultureInfo.CurrentCulture))
                .Append(" [").Append(ScriptSummaryFormatter.FormatStatus(entry.Status)).Append(']');

            var location = ScriptSummaryFormatter.FormatLocation(entry.Statement);
            if (location.Length > 0)
                text.Append(" (").AppendFormat(CultureInfo.CurrentCulture, Strings.Script_LogLineLabel, location).Append(')');

            var outcome = ScriptSummaryFormatter.FormatOutcome(entry);
            if (outcome.Length > 0)
                text.Append(' ').Append(outcome);

            text.Append(" (").Append(ScriptSummaryFormatter.FormatElapsed(entry.Elapsed)).Append(')');

            var statement = ScriptSummaryFormatter.FormatOneLine(entry.Statement?.Text);
            if (statement.Length > 0)
                text.Append(' ').Append(statement);

            text.Append(LineEnd);

            if (!string.IsNullOrWhiteSpace(entry.Message))
            {
                var normalized = entry.Message.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
                foreach (var line in normalized.Split('\n'))
                    text.Append("  ").Append(line).Append(LineEnd);
            }
        }

        return text.ToString();
    }

    private static string Delimited(IEnumerable<ScriptLogEntry> entries, char separator)
    {
        var text = new StringBuilder();
        text.AppendJoin(separator, Headers.Select(h => Field(h, separator))).Append(LineEnd);

        foreach (var entry in entries)
        {
            string[] row =
            [
                entry.Ordinal.ToString(CultureInfo.CurrentCulture),
                ScriptSummaryFormatter.FormatStatus(entry.Status),
                ScriptSummaryFormatter.FormatLocation(entry.Statement),
                ScriptSummaryFormatter.FormatOneLine(entry.Statement?.Text),
                ScriptSummaryFormatter.FormatOutcome(entry),
                ScriptSummaryFormatter.FormatElapsed(entry.Elapsed),
                entry.Message ?? string.Empty,
            ];
            text.AppendJoin(separator, row.Select(v => Field(v, separator))).Append(LineEnd);
        }

        return text.ToString();
    }

    private static string Field(string value, char separator) =>
        value.AsSpan().IndexOfAny([separator, '"', '\r', '\n']) >= 0
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;
}
