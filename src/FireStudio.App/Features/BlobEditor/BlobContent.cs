using System.Globalization;
using System.Text;

namespace FireStudio.App.Features.BlobEditor;

// Looks inside blob values: what kind of image they hold, and how they read as a hex dump.
public static class BlobContent
{
    // The core reads at most this much of a BLOB (QueryOptions::max_blob_bytes). A value this long
    // may have been cut off, so it must not be written back.
    public const int MaxLoadedBytes = 16 * 1024 * 1024;

    // Hex dumps stop after this many bytes; a dump of megabytes helps nobody and is slow to show.
    public const int MaxHexDumpBytes = 64 * 1024;

    private static readonly (string Format, byte?[] Signature)[] ImageSignatures =
    [
        ("PNG", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]),
        ("JPEG", [0xFF, 0xD8, 0xFF]),
        ("GIF", [0x47, 0x49, 0x46, 0x38]),
        ("BMP", [0x42, 0x4D]),
        ("TIFF", [0x49, 0x49, 0x2A, 0x00]),
        ("TIFF", [0x4D, 0x4D, 0x00, 0x2A]),
        ("ICO", [0x00, 0x00, 0x01, 0x00]),
        ("WEBP", [0x52, 0x49, 0x46, 0x46, null, null, null, null, 0x57, 0x45, 0x42, 0x50]), // RIFF....WEBP
    ];

    // "PNG", "JPEG", ... for image formats Windows can show, from the file signature; null otherwise.
    public static string? DetectImageFormat(ReadOnlySpan<byte> bytes)
    {
        foreach (var (format, signature) in ImageSignatures)
        {
            if (bytes.Length < signature.Length)
                continue;

            var matches = true;
            for (var i = 0; i < signature.Length && matches; i++)
                matches = signature[i] is not { } expected || bytes[i] == expected;
            if (matches)
                return format;
        }

        return null;
    }

    // Classic 16-bytes-per-line dump of the first maxBytes bytes:
    // 00000000  89 50 4E 47 0D 0A 1A 0A  00 00 00 0D 49 48 44 52  .PNG........IHDR
    public static string HexDump(ReadOnlySpan<byte> bytes, int maxBytes = MaxHexDumpBytes)
    {
        var shown = bytes[..Math.Min(bytes.Length, maxBytes)];
        var text = new StringBuilder(shown.Length / 16 * 78 + 78);

        for (var offset = 0; offset < shown.Length; offset += 16)
        {
            var line = shown.Slice(offset, Math.Min(16, shown.Length - offset));
            text.Append(offset.ToString("X8", CultureInfo.InvariantCulture)).Append("  ");

            for (var i = 0; i < 16; i++)
            {
                text.Append(i < line.Length ? line[i].ToString("X2", CultureInfo.InvariantCulture) : "  ");
                text.Append(i == 7 ? "  " : " ");
            }

            text.Append(' ');
            foreach (var b in line)
                text.Append(b is >= 0x20 and < 0x7F ? (char)b : '.');
            text.Append('\n');
        }

        return text.ToString();
    }

    // Text from a file: UTF-8 (with or without a byte order mark) or UTF-16 with a byte order mark.
    public static string DecodeText(byte[] bytes)
    {
        using var reader = new System.IO.StreamReader(new System.IO.MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}
