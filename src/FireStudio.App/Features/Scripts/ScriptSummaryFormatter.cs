using System.Globalization;
using System.IO;
using System.Text;
using FireStudio.App.Resources;

namespace FireStudio.App.Features.Scripts;

// UI-free formatting helpers for script counts, live progress, log locations, outcomes and previews.
public static class ScriptSummaryFormatter
{
    public static string FormatCounts(ScriptCounts counts)
    {
        var total = counts.Statements == 1
            ? Strings.Script_CountOneStatement
            : string.Format(CultureInfo.CurrentCulture, Strings.Script_CountStatements, counts.Statements);

        List<string> parts = [];
        if (counts.Ddl > 0)
            parts.Add(string.Format(CultureInfo.CurrentCulture, Strings.Script_CountDdl, counts.Ddl));
        if (counts.Dml > 0)
            parts.Add(string.Format(CultureInfo.CurrentCulture, Strings.Script_CountDml, counts.Dml));
        if (counts.Queries > 0)
            parts.Add(counts.Queries == 1
                ? Strings.Script_CountOneQuery
                : string.Format(CultureInfo.CurrentCulture, Strings.Script_CountQueries, counts.Queries));
        if (counts.Commands > 0)
            parts.Add(counts.Commands == 1
                ? Strings.Script_CountOneCommand
                : string.Format(CultureInfo.CurrentCulture, Strings.Script_CountCommands, counts.Commands));

        return parts.Count == 0
            ? total
            : string.Format(CultureInfo.CurrentCulture, Strings.Script_CountsWithBreakdown, total, string.Join(", ", parts));
    }

    public static string FormatProgress(ScriptProgress progress, bool paused) =>
        FormatProgress(progress.Done + progress.Failed, progress.Total, progress.Elapsed, progress.Failed, paused);

    public static string FormatProgress(int current, int? total, TimeSpan elapsed, int errors, bool paused)
    {
        var clock = FormatClock(elapsed);
        var text = total is { } knownTotal && knownTotal > 0
            ? string.Format(CultureInfo.CurrentCulture, paused ? Strings.Script_PausedProgressOf : Strings.Script_ProgressOf,
                current, knownTotal, clock)
            : string.Format(CultureInfo.CurrentCulture, paused ? Strings.Script_PausedProgress : Strings.Script_Progress,
                current, clock);

        if (errors <= 0)
            return text;

        var errorPart = errors == 1
            ? Strings.Script_ProgressOneError
            : string.Format(CultureInfo.CurrentCulture, Strings.Script_ProgressErrors, errors);
        return $"{text} · {errorPart}";
    }

    public static string FormatClock(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;

        return elapsed.TotalHours >= 1
            ? string.Format(CultureInfo.CurrentCulture, "{0}:{1:D2}:{2:D2}", (int)elapsed.TotalHours, elapsed.Minutes, elapsed.Seconds)
            : string.Format(CultureInfo.CurrentCulture, "{0:D2}:{1:D2}", elapsed.Minutes, elapsed.Seconds);
    }

    public static string FormatElapsed(TimeSpan elapsed) =>
        elapsed.TotalSeconds < 1
            ? string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_Milliseconds, Math.Max(0, (int)Math.Round(elapsed.TotalMilliseconds)))
            : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_Seconds, elapsed.TotalSeconds);

    public static string FormatLocation(ScriptStatement? statement)
    {
        if (statement is null)
            return string.Empty;
        return statement.File is null
            ? statement.Line.ToString(CultureInfo.CurrentCulture)
            : $"{Path.GetFileName(statement.File)}:{statement.Line}";
    }

    public static string FormatStatus(ScriptEntryStatus status) => status switch
    {
        ScriptEntryStatus.Succeeded => Strings.Script_StatusSucceeded,
        ScriptEntryStatus.Failed => Strings.Script_StatusFailed,
        ScriptEntryStatus.Ignored => Strings.Script_StatusIgnored,
        ScriptEntryStatus.Skipped => Strings.Script_StatusSkipped,
        ScriptEntryStatus.Noted => Strings.Script_StatusNoted,
        ScriptEntryStatus.Refused => Strings.Script_StatusRefused,
        ScriptEntryStatus.Declined => Strings.Script_StatusDeclined,
        ScriptEntryStatus.Cancelled => Strings.Script_StatusCancelled,
        _ => string.Empty,
    };

    public static string FormatOutcome(ScriptLogEntry entry) => entry.Outcome switch
    {
        ScriptEntryOutcome.Rows => entry.Count == 1
            ? Strings.Script_OutcomeOneRow
            : string.Format(CultureInfo.CurrentCulture, Strings.Script_OutcomeRows, entry.Count ?? 0),
        ScriptEntryOutcome.Affected => entry.Count == 1
            ? Strings.Script_OutcomeOneRowAffected
            : string.Format(CultureInfo.CurrentCulture, Strings.Script_OutcomeRowsAffected, entry.Count ?? 0),
        ScriptEntryOutcome.Executed => Strings.Script_OutcomeExecuted,
        ScriptEntryOutcome.Committed => Strings.Script_Committed,
        ScriptEntryOutcome.RolledBack => Strings.Script_RolledBack,
        ScriptEntryOutcome.TransactionStarted => Strings.Script_TransactionStarted,
        ScriptEntryOutcome.NothingToEnd => Strings.Script_OutcomeCommand,
        ScriptEntryOutcome.Command => Strings.Script_OutcomeCommand,
        _ => string.Empty,
    };

    public static string FormatOneLine(string? text, int maxLength = 240)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var builder = new StringBuilder(Math.Min(text.Length, maxLength + 1));
        var inSpace = true;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                if (!inSpace && builder.Length < maxLength)
                {
                    builder.Append(' ');
                    inSpace = true;
                }
                continue;
            }

            if (builder.Length >= maxLength)
            {
                if (builder.Length > 0 && builder[^1] == ' ')
                    builder.Length--;
                builder.Append('…');
                return builder.ToString();
            }

            builder.Append(c);
            inSpace = false;
        }

        if (builder.Length > 0 && builder[^1] == ' ')
            builder.Length--;
        return builder.ToString();
    }
}
