using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Features.Scripts;

// What a run reads: an editor's text (streamed through ScriptReader), statements the editor has
// already split (its Run: the statement at the caret, or a selection), or a file.
public abstract record ScriptSource
{
    private ScriptSource() { }

    // Text to split and run. Offset is where it starts in a larger text (a selection), so statement
    // offsets agree with the editor's. BaseDirectory is where a relative INPUT is looked for
    // (the folder of the file the text came from); null when it has none.
    public sealed record Text(string Value, int Offset = 0, string? BaseDirectory = null) : ScriptSource;

    // Statements already split from FullText (the whole editor text, which Items' offsets refer to, so
    // each statement's line and column can be found). SET TERM is already applied.
    public sealed record Statements(IReadOnlyList<SqlStatement> Items, string FullText, string? BaseDirectory = null) : ScriptSource;

    // A script file, opened through the host's OpenInputAsync. Its folder is the base for a relative INPUT.
    public sealed record File(string Path, bool AnalyzeBeforeRun = false) : ScriptSource;
}
