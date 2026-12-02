using System.Text;
using FireStudio.App.Features.BlobEditor;

namespace FireStudio.App.Tests.Features.BlobEditor;

public class BlobContentTests
{
    [Theory]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 }, "PNG")]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }, "JPEG")]
    [InlineData(new byte[] { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61 }, "GIF")]
    [InlineData(new byte[] { 0x42, 0x4D, 0x00 }, "BMP")]
    [InlineData(new byte[] { 0x4D, 0x4D, 0x00, 0x2A }, "TIFF")]
    [InlineData(new byte[] { 0x52, 0x49, 0x46, 0x46, 1, 2, 3, 4, 0x57, 0x45, 0x42, 0x50 }, "WEBP")]
    public void DetectImageFormat_RecognizesSignatures(byte[] bytes, string format)
    {
        Assert.Equal(format, BlobContent.DetectImageFormat(bytes));
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 0x89, 0x50 })] // Too short to be a PNG.
    [InlineData(new byte[] { 0x52, 0x49, 0x46, 0x46, 1, 2, 3, 4, 0x57, 0x41, 0x56, 0x45 })] // RIFF WAVE audio.
    [InlineData(new byte[] { 0x25, 0x50, 0x44, 0x46 })] // %PDF
    public void DetectImageFormat_IsNullForAnythingElse(byte[] bytes)
    {
        Assert.Null(BlobContent.DetectImageFormat(bytes));
    }

    [Fact]
    public void HexDump_ShowsOffsetsHexAndPrintableCharacters()
    {
        byte[] bytes = [.. "Hello, Studio!\n"u8, 0x00, 0xC3, 0xBF];

        var dump = BlobContent.HexDump(bytes);

        var lines = dump.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Equal("00000000  48 65 6C 6C 6F 2C 20 53  74 75 64 69 6F 21 0A 00  Hello, Studio!..", lines[0]);
        Assert.StartsWith("00000010  C3 BF ", lines[1]);
        Assert.EndsWith("..", lines[1]);
    }

    [Fact]
    public void HexDump_StopsAtTheLimit()
    {
        var dump = BlobContent.HexDump(new byte[1000], maxBytes: 32);

        Assert.Equal(2, dump.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public void DecodeText_HandlesUtf8WithAndWithoutBomAndUtf16()
    {
        const string text = "Café";

        Assert.Equal(text, BlobContent.DecodeText(Encoding.UTF8.GetBytes(text)));
        Assert.Equal(text, BlobContent.DecodeText([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(text)]));
        Assert.Equal(text, BlobContent.DecodeText([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)]));
    }
}
