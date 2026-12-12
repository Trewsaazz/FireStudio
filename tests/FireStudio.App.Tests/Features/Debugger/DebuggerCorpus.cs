using System.IO;
using System.Text.RegularExpressions;

namespace FireStudio.App.Tests.Features.Debugger;

// One file of the PSQL corpus (Corpus/*.sql): the statements that create a routine and what it needs to run.
// A file starts with `-- engines: fb5` when it needs Firebird 4 or 5 syntax, and `-- run: <sql>` says how to call it.
// Statements are separated by a line that holds only `--#`.
internal sealed record CorpusFile(string Name, string Text, bool Fb5Only, string? Run, IReadOnlyList<string> Statements)
{
    public IEnumerable<string> RoutineStatements => Statements.Where(DebuggerCorpus.CreatesRoutine);
}

internal static partial class DebuggerCorpus
{
    public static IReadOnlyList<CorpusFile> Files { get; } = Load();

    // The tables, domains, exceptions, sequences, rows and helper procedures the corpus routines use.
    public static IReadOnlyList<string> Schema { get; } = Split(System.IO.File.ReadAllText(Path.Combine(Folder, "_schema.sql")));

    public static TheoryData<string> Names => [.. Files.Where(f => f.RoutineStatements.Any()).Select(f => f.Name)];

    public static CorpusFile Get(string name) => Files.Single(f => f.Name == name);

    // Whether the statement is CREATE [OR ALTER] PROCEDURE, FUNCTION, TRIGGER or PACKAGE BODY.
    public static bool CreatesRoutine(string statement) =>
        RoutinePattern().IsMatch(LineComments().Replace(statement, string.Empty));

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "Corpus");

    private static List<CorpusFile> Load() =>
        [.. Directory.GetFiles(Folder, "*.sql")
            .Where(path => !Path.GetFileName(path).StartsWith('_'))
            .Order(StringComparer.Ordinal)
            .Select(path =>
            {
                var text = System.IO.File.ReadAllText(path);
                var run = RunLine().Match(text);
                return new CorpusFile(
                    Path.GetFileNameWithoutExtension(path), text, EnginesLine().IsMatch(text), run.Success ? run.Groups[1].Value.Trim() : null, Split(text));
            })];

    private static List<string> Split(string text) =>
        [.. Regex.Split(text, @"^--#[ \t]*\r?$", RegexOptions.Multiline).Select(s => s.Trim()).Where(s => s.Length > 0)];

    [GeneratedRegex(@"^\s*create\s+(or\s+alter\s+)?(procedure|function|trigger|package\s+body)\b", RegexOptions.IgnoreCase)]
    private static partial Regex RoutinePattern();

    [GeneratedRegex(@"--[^\n]*")]
    private static partial Regex LineComments();

    [GeneratedRegex(@"^--\s*run:(.*)$", RegexOptions.Multiline)]
    private static partial Regex RunLine();

    [GeneratedRegex(@"^--\s*engines:\s*fb5", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex EnginesLine();
}
