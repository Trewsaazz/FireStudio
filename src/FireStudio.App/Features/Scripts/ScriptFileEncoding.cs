using System.Globalization;
using System.IO;
using System.Text;
using FireStudio.App.Features.SqlEditor;

namespace FireStudio.App.Features.Scripts;

// Detection and execution share a handle so a replacement file cannot slip between them.
internal static class ScriptFileEncoding
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Encoding[] Marked =
    [
        new UTF32Encoding(true, true, true), new UTF32Encoding(false, true, true),
        new UTF8Encoding(true, true), new UnicodeEncoding(true, true, true),
        new UnicodeEncoding(false, true, true),
    ];

    internal sealed class Reader(FileStream stream, Encoding encoding, int preambleBytes)
        : StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: false)
    {
        internal int PreambleBytes { get; } = preambleBytes;
    }

    static ScriptFileEncoding() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    internal static StreamReader Open(string path, CancellationToken token, Encoding? selected = null)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.SequentialScan);
        try
        {
            Span<byte> prefix = stackalloc byte[4];
            var count = stream.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false);
            var marked = FindMarked(prefix[..count]);
            stream.Position = 0;
            var encoding = selected ?? marked ?? DetectUnmarked(stream, token);
            var preambleBytes = marked?.Preamble.Length ?? 0;
            stream.Position = preambleBytes;
            return new Reader(stream, encoding, preambleBytes);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static Encoding? FindMarked(ReadOnlySpan<byte> prefix)
    {
        foreach (var encoding in Marked)
            if (prefix.StartsWith(encoding.Preamble))
                return encoding;
        return null;
    }

    private static Encoding DetectUnmarked(FileStream stream, CancellationToken token)
    {
        var buffer = new byte[65536];
        var count = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        var prefix = Encoding.Latin1.GetString(buffer, 0, count);
        var decoder = Utf8.GetDecoder();
        var characters = new char[Utf8.GetMaxCharCount(buffer.Length)];
        try
        {
            while (count > 0)
            {
                token.ThrowIfCancellationRequested();
                decoder.GetChars(buffer, 0, count, characters, 0, flush: false);
                count = stream.Read(buffer);
            }
            decoder.GetChars([], 0, 0, characters, 0, flush: true);
            return Utf8;
        }
        catch (DecoderFallbackException)
        {
            foreach (var statement in SqlScript.Split(prefix))
                if (ScriptCommands.Classify(statement.Text) is ScriptCommand.SetNames names)
                    return FromName(names.Charset);
            return Strict(Encoding.GetEncoding(0).CodePage);
        }
    }

    internal static Encoding FromName(string name)
    {
        var charset = name.Trim().ToUpperInvariant();
        if (charset.StartsWith("WIN", StringComparison.Ordinal) &&
            int.TryParse(charset.AsSpan(3), CultureInfo.InvariantCulture, out var page))
            return Strict(page);
        if (charset.StartsWith("ISO8859_", StringComparison.Ordinal))
            charset = "ISO-8859-" + charset[8..];
        return charset switch
        {
            "UTF8" or "UTF-8" => Utf8,
            "ASCII" => Strict(20127),
            "NONE" => Strict(Encoding.GetEncoding(0).CodePage),
            _ => NamedEncoding(charset),
        };
    }

    private static Encoding NamedEncoding(string charset)
    {
        try
        {
            return Encoding.GetEncoding(charset, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            throw new IOException(ex.Message, ex);
        }
    }

    private static Encoding Strict(int codePage)
    {
        try
        {
            return Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            throw new IOException(ex.Message, ex);
        }
    }
}
