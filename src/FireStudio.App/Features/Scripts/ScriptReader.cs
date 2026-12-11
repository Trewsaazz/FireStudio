using System.IO;
using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Features.Scripts;

// Reads the statements of a script from a TextReader a chunk at a time, by SqlScript.Split's rules
// (strings, comments, SET TERM, PSQL bodies), so that memory stays flat however big the script is:
// the buffer holds the unread rest of one chunk plus the statement being read. SET TERM statements
// are applied as they are read and not returned.
public sealed class ScriptReader : IDisposable
{
    public const int DefaultChunkSize = 64 * 1024;

    // A statement longer than the chunk makes the next read bigger, so a huge one is not read again
    // and again; never more than this many characters at a time.
    private const int LargestRead = 16 * 1024 * 1024;

    private readonly TextReader _reader;
    private readonly string? _file;
    private readonly int _chunkSize;
    private readonly Queue<(ScriptStatement Statement, string Terminator, int StopLine, int StopColumn)> _ready = new();

    private string _buffer = string.Empty; // The text read and not yet taken as statements.
    private long _bufferOffset;            // Where _buffer starts in the source.
    private int _bufferLine;               // And its line and column.
    private int _bufferColumn;
    private string _bufferTerminator;      // The terminator in force at the start of _buffer.
    private readonly System.Text.Encoding? _encoding;
    private long _bufferByteOffset;
    private int _readSize;
    private bool _endOfText;
    private bool _finished;

    // reader: the script. file: its name, put on every statement. baseOffset, baseLine and
    // baseColumn: where the text starts in a larger source (a selection). terminator: what ends a
    // statement to begin with. chunkSize: characters read at a time.
    public ScriptReader(
        TextReader reader, string? file = null, long baseOffset = 0, int baseLine = 1, int baseColumn = 1,
        string terminator = ";", int chunkSize = DefaultChunkSize, long skippedBytes = 0)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(chunkSize, 1);
        _reader = reader;
        if (reader is StreamReader stream)
        {
            _encoding = stream.CurrentEncoding;
            _bufferByteOffset = (reader is ScriptFileEncoding.Reader fileReader ? fileReader.PreambleBytes : 0) + skippedBytes;
        }
        _file = file;
        _chunkSize = chunkSize;
        _readSize = chunkSize;
        _bufferOffset = baseOffset;
        _bufferLine = baseLine;
        _bufferColumn = baseColumn;
        _bufferTerminator = terminator;
        Terminator = terminator;
        Position = baseOffset;
        LineAtPosition = baseLine;
        ColumnAtPosition = baseColumn;
    }

    // The terminator the statement last returned was read with (the one in force while it was read;
    // a SET TERM after it is not applied until the next statement is read).
    public string Terminator { get; private set; }

    // Where the statement last returned ends (just past its terminator), in the source.
    public long Position { get; private set; }

    internal int LineAtPosition { get; private set; }

    internal int ColumnAtPosition { get; private set; }

    // The most characters the buffer ever held: a chunk, the unread rest of the one before and the
    // statement in progress. For checking that memory stays flat.
    public int MaxBufferLength { get; private set; }

    // The next statement, or null at the end of the text.
    public async Task<ScriptStatement?> ReadAsync(CancellationToken cancellationToken)
    {
        while (_ready.Count == 0)
        {
            if (_finished)
                return null;
            await ReadMoreAsync(cancellationToken);
        }

        var (statement, terminator, stopLine, stopColumn) = _ready.Dequeue();
        Terminator = terminator;
        Position = statement.Stop;
        LineAtPosition = stopLine;
        ColumnAtPosition = stopColumn;
        return statement;
    }

    private async Task ReadMoreAsync(CancellationToken cancellationToken)
    {
        if (!_endOfText)
        {
            var chunk = new char[_readSize];
            var read = await _reader.ReadBlockAsync(chunk.AsMemory(), cancellationToken);
            _buffer = string.Concat(_buffer, chunk.AsSpan(0, read));
            // ReadBlock returns fewer characters than asked for only at the end of the text.
            _endOfText = read < _readSize;
        }
        MaxBufferLength = Math.Max(MaxBufferLength, _buffer.Length);

        List<string> terminators = [];
        var statements = SqlScript.SplitChunk(_buffer, _bufferTerminator, _endOfText, terminators, out var consumed, out var after);

        // Place each statement: its line and column, counted on from the last one.
        var at = 0;
        var line = _bufferLine;
        var column = _bufferColumn;
        var byteCountedTo = 0;
        for (var i = 0; i < statements.Count; i++)
        {
            Advance(_buffer, ref at, statements[i].Start, ref line, ref column);
            var statement = new ScriptStatement(
                statements[i].Text, _bufferOffset + statements[i].Start, _bufferOffset + statements[i].Stop, line, column, _file);
            Advance(_buffer, ref at, statements[i].Stop, ref line, ref column);
            if (_encoding is not null)
            {
                _bufferByteOffset += _encoding.GetByteCount(_buffer.AsSpan(byteCountedTo, at - byteCountedTo));
                byteCountedTo = at;
                statement = statement with { ByteStop = _bufferByteOffset };
            }
            _ready.Enqueue((statement, terminators[i], line, column));
        }
        Advance(_buffer, ref at, consumed, ref line, ref column);

        if (_encoding is not null)
            _bufferByteOffset += _encoding.GetByteCount(_buffer.AsSpan(byteCountedTo, consumed - byteCountedTo));
        _bufferOffset += consumed;
        _bufferLine = line;
        _bufferColumn = column;
        _bufferTerminator = after;
        _buffer = _buffer[consumed..];

        // Nothing taken: one statement is longer than what is read, so read more each time.
        _readSize = consumed == 0 ? Math.Min(_readSize * 2, LargestRead) : _chunkSize;
        _finished = _endOfText;
    }

    // Moves a position in text (at) forward to `to`, keeping the line and column (both from 1) in step.
    private static void Advance(string text, ref int at, int to, ref int line, ref int column)
    {
        for (; at < to; at++)
        {
            if (text[at] == '\n')
            {
                line++;
                column = 1;
            }
            else
            {
                column++;
            }
        }
    }

    public void Dispose() => _reader.Dispose();
}
