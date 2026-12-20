using System.Text.RegularExpressions;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Resources;
using FireStudio.App.Shell;

namespace FireStudio.App.Features.FindInTabs;

public sealed record FindInTabsOptions(bool MatchCase = false, bool WholeWord = false, bool UseRegex = false);

public sealed record FindInTabsTarget(
    DocumentViewModel Document,
    string TabTitle,
    string SectionLabel,
    Func<string> GetText,
    Action<string>? SetText,
    Action<int, int>? RevealSpan,
    bool IsReadOnly);

public sealed record FindInTabsMatch(
    FindInTabsTarget Target,
    int Offset,
    int Length,
    int Line,
    int Column,
    string BeforeText,
    string MatchText,
    string AfterText)
{
    public string DisplayLocation => string.IsNullOrEmpty(Target.SectionLabel)
        ? $"{Target.TabTitle} · {Line}:{Column}"
        : $"{Target.TabTitle} ({Target.SectionLabel}) · {Line}:{Column}";

    public bool IsReadOnly => Target.IsReadOnly;
}

public sealed record FindInTabsReplaceSummary(int TotalReplacements, int TabsModified, int ReadOnlyTabsSkipped);

/// <summary>
/// Pure search and replacement engine across open SQL and PSQL document tabs.
/// </summary>
public static class FindInTabsEngine
{
    public const int DefaultMaxMatches = 2000;
    private const int MaxPreviewChars = 160;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

    public static Regex BuildRegex(string query, FindInTabsOptions options)
    {
        var pattern = options.UseRegex ? query : Regex.Escape(query);
        if (options.WholeWord)
            pattern = $"(?<!\\w)(?:{pattern})(?!\\w)";

        var regexOptions = RegexOptions.Multiline | (options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase);
        return new Regex(pattern, regexOptions, RegexTimeout);
    }

    public static IReadOnlyList<FindInTabsTarget> ExtractTargets(IEnumerable<DocumentViewModel> documents)
    {
        var targets = new List<FindInTabsTarget>();
        foreach (var doc in documents)
        {
            switch (doc)
            {
                case SqlEditorViewModel { IsFileRun: false } sql:
                    targets.Add(new FindInTabsTarget(
                        sql, sql.Title, string.Empty,
                        () => sql.Text, text => sql.Text = text, sql.RevealSpan, IsReadOnly: false));
                    break;
                case ProcedureEditorViewModel proc:
                    targets.Add(new FindInTabsTarget(
                        proc, proc.Title, string.Empty,
                        () => proc.Body, text => proc.Body = text, proc.RevealSpan, IsReadOnly: !proc.CanEditBody));
                    break;
                case TriggerEditorViewModel trig:
                    targets.Add(new FindInTabsTarget(
                        trig, trig.Title, string.Empty,
                        () => trig.Body, text => trig.Body = text, trig.RevealSpan, IsReadOnly: !trig.CanEditDefinition));
                    break;
                case FunctionEditorViewModel func:
                    targets.Add(new FindInTabsTarget(
                        func, func.Title, string.Empty,
                        () => func.Body, text => func.Body = text, func.RevealSpan, IsReadOnly: !func.CanEditBody));
                    break;
                case PackageEditorViewModel pkg:
                    targets.Add(new FindInTabsTarget(
                        pkg, pkg.Title, Strings.FindInTabs_SectionHeader,
                        () => pkg.HeaderSource, text => pkg.HeaderSource = text, pkg.RevealHeaderSpan, IsReadOnly: false));
                    if (pkg.IncludeBody || !string.IsNullOrEmpty(pkg.BodySource))
                    {
                        targets.Add(new FindInTabsTarget(
                            pkg, pkg.Title, Strings.FindInTabs_SectionBody,
                            () => pkg.BodySource, text => pkg.BodySource = text, pkg.RevealBodySpan, IsReadOnly: !pkg.IncludeBody));
                    }
                    break;
                case ViewEditorViewModel view:
                    targets.Add(new FindInTabsTarget(
                        view, view.Title, string.Empty,
                        () => view.Select, text => view.Select = text, RevealSpan: null, IsReadOnly: false));
                    break;
                case PsqlSourceDocumentViewModel src:
                    targets.Add(new FindInTabsTarget(
                        src, src.Title, string.Empty,
                        () => src.Body, SetText: null, (offset, _) => src.Reveal(offset), IsReadOnly: true));
                    break;
            }
        }

        return targets;
    }

    public static IReadOnlyList<FindInTabsMatch> Search(
        IReadOnlyList<FindInTabsTarget> targets,
        string query,
        FindInTabsOptions options,
        out bool truncated,
        int maxMatches = DefaultMaxMatches)
    {
        truncated = false;
        if (string.IsNullOrEmpty(query) || maxMatches <= 0)
            return [];

        var regex = BuildRegex(query, options);
        var results = new List<FindInTabsMatch>();

        foreach (var target in targets)
        {
            var text = target.GetText() ?? string.Empty;
            if (text.Length == 0)
                continue;

            List<int>? lineStarts = null;
            foreach (Match m in regex.Matches(text))
            {
                if (results.Count >= maxMatches)
                {
                    truncated = true;
                    return results;
                }

                lineStarts ??= ComputeLineStarts(text);
                var (line, col, lineStart, lineEnd) = Locate(text, lineStarts, m.Index);
                var (before, matchText, after) = BuildPreview(text, lineStart, lineEnd, m.Index, m.Length);
                results.Add(new FindInTabsMatch(target, m.Index, m.Length, line, col, before, matchText, after));
            }
        }

        return results;
    }

    public static bool ReplaceSingle(
        FindInTabsMatch match,
        string query,
        string replacement,
        FindInTabsOptions options)
    {
        if (match.Target.IsReadOnly || match.Target.SetText is null || string.IsNullOrEmpty(query))
            return false;

        var text = match.Target.GetText() ?? string.Empty;
        if (match.Offset < 0 || match.Offset + match.Length > text.Length)
            return false;

        var regex = BuildRegex(query, options);
        var current = regex.Match(text, match.Offset);
        if (!current.Success || current.Index != match.Offset || current.Length != match.Length)
            return false;

        var substituted = options.UseRegex ? current.Result(replacement) : replacement;
        var updated = string.Concat(text.AsSpan(0, match.Offset), substituted, text.AsSpan(match.Offset + match.Length));
        match.Target.SetText(updated);
        return true;
    }

    public static FindInTabsReplaceSummary ReplaceAll(
        IReadOnlyList<FindInTabsTarget> targets,
        string query,
        string replacement,
        FindInTabsOptions options)
    {
        if (string.IsNullOrEmpty(query))
            return new FindInTabsReplaceSummary(0, 0, 0);

        var regex = BuildRegex(query, options);
        var totalReplacements = 0;
        var modifiedDocs = new HashSet<DocumentViewModel>();
        var skippedReadOnlyDocs = new HashSet<DocumentViewModel>();

        foreach (var target in targets)
        {
            var text = target.GetText() ?? string.Empty;
            if (text.Length == 0)
                continue;

            if (target.IsReadOnly || target.SetText is null)
            {
                if (regex.IsMatch(text))
                    skippedReadOnlyDocs.Add(target.Document);
                continue;
            }

            var count = 0;
            var updated = regex.Replace(text, m =>
            {
                count++;
                return options.UseRegex ? m.Result(replacement) : replacement;
            });

            if (count > 0)
            {
                target.SetText(updated);
                totalReplacements += count;
                modifiedDocs.Add(target.Document);
            }
        }

        return new FindInTabsReplaceSummary(totalReplacements, modifiedDocs.Count, skippedReadOnlyDocs.Count);
    }

    private static List<int> ComputeLineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
                starts.Add(i + 1);
        }

        return starts;
    }

    private static (int Line, int Column, int LineStart, int LineEnd) Locate(string text, List<int> lineStarts, int offset)
    {
        var index = lineStarts.BinarySearch(offset);
        var lineIndex = index >= 0 ? index : ~index - 1;
        var lineStart = lineStarts[lineIndex];
        var lineEnd = lineIndex + 1 < lineStarts.Count ? lineStarts[lineIndex + 1] - 1 : text.Length;
        if (lineEnd > lineStart && text[lineEnd - 1] == '\r')
            lineEnd--;

        return (lineIndex + 1, offset - lineStart + 1, lineStart, lineEnd);
    }

    private static (string Before, string Match, string After) BuildPreview(
        string text, int lineStart, int lineEnd, int matchOffset, int matchLength)
    {
        var trimStart = lineStart;
        while (trimStart < matchOffset && trimStart < lineEnd && char.IsWhiteSpace(text[trimStart]))
            trimStart++;

        var matchEnd = Math.Min(lineEnd, matchOffset + matchLength);
        var lineLength = lineEnd - trimStart;
        if (lineLength <= MaxPreviewChars)
        {
            return (
                text[trimStart..matchOffset],
                text[matchOffset..matchEnd],
                text[matchEnd..lineEnd]);
        }

        var contextEachSide = Math.Max(20, (MaxPreviewChars - (matchEnd - matchOffset)) / 2);
        var previewStart = Math.Max(trimStart, matchOffset - contextEachSide);
        var previewEnd = Math.Min(lineEnd, matchEnd + contextEachSide);
        var prefix = previewStart > trimStart ? "…" : string.Empty;
        var suffix = previewEnd < lineEnd ? "…" : string.Empty;
        return (
            prefix + text[previewStart..matchOffset],
            text[matchOffset..matchEnd],
            text[matchEnd..previewEnd] + suffix);
    }
}
