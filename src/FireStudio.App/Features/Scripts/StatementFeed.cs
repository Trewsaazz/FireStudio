using System.IO;
using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Features.Scripts;

// One source of statements being read: the top of a script, or a file an INPUT opened. The analyzer
// and the runner keep a stack of them, the top one being read.
internal abstract class StatementFeed : IDisposable
{
    // The file it reads, as a full path; null for text typed in an editor.
    public abstract string? File { get; }

    // Where a relative INPUT in it is looked for; null when there is nowhere.
    public abstract string? BaseDirectory { get; }

    // The terminator the last statement was read with, and where it ended in the source.
    public abstract string Terminator { get; }

    public abstract long Position { get; }

    // The next statement, or null at the end.
    public abstract Task<ScriptStatement?> ReadAsync(CancellationToken cancellationToken);

    public virtual void Dispose() { }

    // The feed for a script's top level.
    public static async Task<StatementFeed> OpenAsync(
        ScriptSource source, Func<string, CancellationToken, Task<TextReader>> openInput, CancellationToken cancellationToken)
    {
        switch (source)
        {
            case ScriptSource.Text text:
                return new ReaderFeed(new ScriptReader(new StringReader(text.Value), file: null, baseOffset: text.Offset), null, text.BaseDirectory);
            case ScriptSource.Statements statements:
                return new ListFeed(statements.Items, statements.FullText, statements.BaseDirectory);
            case ScriptSource.File file:
                {
                    var path = Path.GetFullPath(file.Path);
                    return OfFile(await openInput(path, cancellationToken), path);
                }
            default:
                throw new ArgumentException("Unknown script source.", nameof(source));
        }
    }

    // The feed for a file's text, read in chunks; its folder is the base for relative INPUTs.
    public static StatementFeed OfFile(TextReader text, string fullPath) =>
        new ReaderFeed(new ScriptReader(text, fullPath), fullPath, Path.GetDirectoryName(fullPath));
}

// Statements streamed from text by a ScriptReader.
internal sealed class ReaderFeed(ScriptReader reader, string? file, string? baseDirectory) : StatementFeed
{
    public override string? File => file;

    public override string? BaseDirectory => baseDirectory;

    public override string Terminator => reader.Terminator;

    public override long Position => reader.Position;

    public override Task<ScriptStatement?> ReadAsync(CancellationToken cancellationToken) => reader.ReadAsync(cancellationToken);

    public override void Dispose() => reader.Dispose();
}

// Statements an editor has already split from its text.
internal sealed class ListFeed(IReadOnlyList<SqlStatement> items, string text, string? baseDirectory) : StatementFeed
{
    private int _next;
    private int _at;      // How far into text line and column have been counted.
    private int _line = 1;
    private int _column = 1;
    private long _position;

    public override string? File => null;

    public override string? BaseDirectory => baseDirectory;

    // SET TERM was applied when the editor split the text.
    public override string Terminator => ";";

    public override long Position => _position;

    public override Task<ScriptStatement?> ReadAsync(CancellationToken cancellationToken)
    {
        if (_next == items.Count)
            return Task.FromResult<ScriptStatement?>(null);

        var item = items[_next++];
        for (; _at < item.Start && _at < text.Length; _at++)
        {
            if (text[_at] == '\n')
            {
                _line++;
                _column = 1;
            }
            else
            {
                _column++;
            }
        }
        _position = item.Stop;
        return Task.FromResult<ScriptStatement?>(new ScriptStatement(item.Text, item.Start, item.Stop, _line, _column, null));
    }
}
