using System.Globalization;
using System.Text;
using FireStudio.App.Features.Scripts;

namespace FireStudio.App.Features.SqlEditor;

public enum ScriptLogFilter
{
    All,
    Errors,
    Skipped,
}

// One row in the SQL editor's virtualized script execution Log.
public sealed class ScriptLogRow
{
    public ScriptLogRow(ScriptLogEntry entry, int? editorOffset)
    {
        Entry = entry;
        EditorOffset = editorOffset;
        StatusText = ScriptSummaryFormatter.FormatStatus(entry.Status);
        Location = ScriptSummaryFormatter.FormatLocation(entry.Statement);
        StatementPreview = ScriptSummaryFormatter.FormatOneLine(entry.Statement?.Text);
        StatementToolTip = entry.Statement?.Text;
        OutcomeText = ScriptSummaryFormatter.FormatOutcome(entry);
        ElapsedText = ScriptSummaryFormatter.FormatElapsed(entry.Elapsed);
        MessagePreview = ScriptSummaryFormatter.FormatOneLine(entry.Message);
        MessageToolTip = BuildMessageToolTip(entry);
    }

    public ScriptLogEntry Entry { get; }

    public int Ordinal => Entry.Ordinal;

    public ScriptEntryStatus Status => Entry.Status;

    public string StatusText { get; }

    public string Location { get; }

    public string StatementPreview { get; }

    public string? StatementToolTip { get; }

    public string OutcomeText { get; }

    public string ElapsedText { get; }

    public string MessagePreview { get; }

    public string? MessageToolTip { get; }

    // Offset in the editor's live text when the statement came from this tab (null for INPUT files).
    public int? EditorOffset { get; }

    public string? InputFilePath => Entry.Statement?.File;

    public int? InputLine => Entry.Statement?.Line;

    public bool Matches(ScriptLogFilter filter) => filter switch
    {
        ScriptLogFilter.Errors => Status is ScriptEntryStatus.Failed or ScriptEntryStatus.Skipped,
        ScriptLogFilter.Skipped => Status is ScriptEntryStatus.Skipped or ScriptEntryStatus.Ignored,
        _ => true,
    };

    private static string? BuildMessageToolTip(ScriptLogEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Message) && entry.Error is null)
            return null;

        var builder = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(entry.Message))
            builder.Append(entry.Message.Trim());

        if (entry.Error is { } err && (err.SqlCode != 0 || !string.IsNullOrEmpty(err.SqlState) || err.GdsCodes.Count > 0))
        {
            if (builder.Length > 0)
                builder.AppendLine().AppendLine();
            if (err.SqlCode != 0)
                builder.Append("SQLCODE: ").Append(err.SqlCode.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrEmpty(err.SqlState))
            {
                if (err.SqlCode != 0)
                    builder.Append("  ");
                builder.Append("SQLSTATE: ").Append(err.SqlState);
            }
            if (err.GdsCodes.Count > 0)
            {
                if (err.SqlCode != 0 || !string.IsNullOrEmpty(err.SqlState))
                    builder.AppendLine();
                builder.Append("GDS: ").AppendJoin(", ", err.GdsCodes);
            }
        }

        return builder.ToString();
    }
}
