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

    public abstract int LineAtPosition { get; }

    public abstract int ColumnAtPosition { get; }

    // The next statement, or null at the end.
    public abstract Task<ScriptStatement?> ReadAsync(CancellationToken cancellationToken);

    public virtual void Dispose() { }

    // The feed for a script's top level, optionally starting at a saved frame.
    public static async Task<StatementFeed> OpenAsync(
        ScriptSource source, Func<string, CancellationToken, Task<TextReader>> openInput, CancellationToken cancellationToken,
        ScriptFrame? frame = null)
    {
        switch (source)
        {
            case ScriptSource.Text text:
                if (frame is not null)
                {
                    var skip = (int)Math.Clamp(frame.Offset - text.Offset, 0, text.Value.Length);
                    var reader = new ScriptReader(
                        new StringReader(text.Value[skip..]),
                        file: null,
                        baseOffset: text.Offset + skip,
                        baseLine: frame.Line,
                        baseColumn: frame.Column,
                        terminator: frame.Terminator);
                    return new ReaderFeed(reader, null, text.BaseDirectory);
                }
                return new ReaderFeed(new ScriptReader(new StringReader(text.Value), file: null, baseOffset: text.Offset), null, text.BaseDirectory);
            case ScriptSource.Statements statements:
                return new ListFeed(statements.Items, statements.FullText, statements.BaseDirectory, frame?.Offset ?? 0);
            case ScriptSource.File file:
                {
                    var path = Path.GetFullPath(file.Path);
                    var textReader = await openInput(path, cancellationToken);
                    if (frame is not null)
                    {
                        return await RestoreFileFeedAsync(textReader, path, frame, cancellationToken);
                    }
                    return OfFile(textReader, path);
                }
            default:
                throw new ArgumentException("Unknown script source.", nameof(source));
        }
    }

    // Opens a saved INPUT frame at its offset, line, column and terminator.
    public static async Task<StatementFeed> OpenFrameAsync(
        ScriptFrame frame, Func<string, CancellationToken, Task<TextReader>> openInput, CancellationToken cancellationToken)
    {
        var path = Path.GetFullPath(frame.File ?? throw new InvalidOperationException("Nested script frame has no file."));
        var textReader = await openInput(path, cancellationToken);
        return await RestoreFileFeedAsync(textReader, path, frame, cancellationToken);
    }

    // The feed for a file's text, read in chunks; its folder is the base for relative INPUTs.
    public static StatementFeed OfFile(TextReader text, string fullPath, string terminator = ";") =>
        new ReaderFeed(new ScriptReader(text, fullPath, terminator: terminator), fullPath, Path.GetDirectoryName(fullPath));

    private static async Task<StatementFeed> RestoreFileFeedAsync(
        TextReader reader, string path, ScriptFrame frame, CancellationToken token)
    {
        try
        {
            var remaining = frame.Offset;
            var buffer = new char[(int)Math.Min(remaining, 8192)];
            var encoder = (reader as StreamReader)?.CurrentEncoding.GetEncoder();
            long skippedBytes = 0;
            while (remaining > 0)
            {
                var toRead = (int)Math.Min(remaining, buffer.Length);
                var read = await reader.ReadBlockAsync(buffer.AsMemory(0, toRead), token);
                if (read == 0)
                    throw new IOException(FireStudio.App.Resources.Strings.Script_ResumeUnavailable);
                remaining -= read;
                skippedBytes += encoder?.GetByteCount(buffer, 0, read, flush: remaining == 0) ?? 0;
            }
            return new ReaderFeed(
                new ScriptReader(reader, path, frame.Offset, frame.Line, frame.Column, frame.Terminator, skippedBytes: skippedBytes),
                path, Path.GetDirectoryName(path));
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }
}

// Statements streamed from text by a ScriptReader.
internal sealed class ReaderFeed(ScriptReader reader, string? file, string? baseDirectory) : StatementFeed
{
    public override string? File => file;

    public override string? BaseDirectory => baseDirectory;

    public override string Terminator => reader.Terminator;

    public override long Position => reader.Position;

    public override int LineAtPosition => reader.LineAtPosition;

    public override int ColumnAtPosition => reader.ColumnAtPosition;

    public override Task<ScriptStatement?> ReadAsync(CancellationToken cancellationToken) => reader.ReadAsync(cancellationToken);

    public override void Dispose() => reader.Dispose();
}

// Statements an editor has already split from its text.
internal sealed class ListFeed : StatementFeed
{
    private readonly IReadOnlyList<SqlStatement> _items;
    private readonly string _text;
    private readonly string? _baseDirectory;
    private int _next;
    private int _at;      // How far into _text line and column have been counted.
    private int _line = 1;
    private int _column = 1;
    private long _position;
    private int _lineAtPosition = 1;
    private int _columnAtPosition = 1;

    public ListFeed(IReadOnlyList<SqlStatement> items, string text, string? baseDirectory, long startOffset = 0)
    {
        _items = items;
        _text = text;
        _baseDirectory = baseDirectory;
        while (_next < _items.Count && _items[_next].Start < startOffset)
            _next++;
    }

    public override string? File => null;

    public override string? BaseDirectory => _baseDirectory;

    // SET TERM was applied when the editor split the text.
    public override string Terminator => ";";

    public override long Position => _position;

    public override int LineAtPosition => _lineAtPosition;

    public override int ColumnAtPosition => _columnAtPosition;

    public override Task<ScriptStatement?> ReadAsync(CancellationToken cancellationToken)
    {
        if (_next == _items.Count)
            return Task.FromResult<ScriptStatement?>(null);

        var item = _items[_next++];
        AdvanceTo(item.Start);
        var startLine = _line;
        var startColumn = _column;
        AdvanceTo(item.Stop);
        _position = item.Stop;
        _lineAtPosition = _line;
        _columnAtPosition = _column;
        return Task.FromResult<ScriptStatement?>(new ScriptStatement(item.Text, item.Start, item.Stop, startLine, startColumn, null));
    }

    private void AdvanceTo(int target)
    {
        for (; _at < target && _at < _text.Length; _at++)
        {
            if (_text[_at] == '\n')
            {
                _line++;
                _column = 1;
            }
            else
            {
                _column++;
            }
        }
    }
}
