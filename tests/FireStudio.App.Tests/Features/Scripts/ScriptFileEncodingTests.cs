using System.IO;
using System.Text;
using FireStudio.App.Features.Scripts;

namespace FireStudio.App.Tests.Features.Scripts;

public sealed class ScriptFileEncodingTests : IDisposable
{
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"firestudio-enc-{Guid.NewGuid():N}");

    public ScriptFileEncodingTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(byte[] bytes)
    {
        var path = Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".sql");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static string Detect(string path)
    {
        using var reader = ScriptFileEncoding.Open(path, Token);
        return reader.CurrentEncoding.WebName;
    }

    private static byte[] WithPreamble(Encoding encoding, string text) => [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    [InlineData("utf-32")]
    public void ByteOrderMark_Wins(string name)
    {
        var encoding = name == "utf-16BE" ? new UnicodeEncoding(true, true) : Encoding.GetEncoding(name);
        var path = Write(WithPreamble(encoding, "select 'é' from rdb$database;"));

        using var reader = ScriptFileEncoding.Open(path, Token);

        Assert.Equal(name == "utf-16BE" ? "utf-16BE" : name, reader.CurrentEncoding.WebName);
        Assert.Equal("select 'é' from rdb$database;", reader.ReadToEnd());
    }

    [Fact]
    public void Unmarked_ValidUtf8_IsUtf8() =>
        Assert.Equal("utf-8", Detect(Write(Encoding.UTF8.GetBytes("select 'é';"))));

    [Fact]
    public void Unmarked_InvalidUtf8_UsesEarlySetNames()
    {
        var bytes = Encoding.ASCII.GetBytes("set names WIN1251;\nselect '").Concat(new byte[] { 0xCF, 0xE0 }).Concat("';"u8.ToArray()).ToArray();
        var path = Write(bytes);

        using var reader = ScriptFileEncoding.Open(path, Token);

        Assert.Equal("windows-1251", reader.CurrentEncoding.WebName);
        Assert.Equal("set names WIN1251;\nselect 'Па';", reader.ReadToEnd());
    }

    [Fact]
    public void Unmarked_InvalidUtf8_WithoutSetNames_FallsBackToAnsiCodePage()
    {
        var path = Write([.. "select 'caf"u8.ToArray(), 0xE9, .. "';"u8.ToArray()]);

        using var reader = ScriptFileEncoding.Open(path, Token);

        Assert.Equal(Encoding.GetEncoding(0).CodePage, reader.CurrentEncoding.CodePage);
    }

    [Fact]
    public void ExplicitEncoding_OverridesDetection()
    {
        var path = Write(Encoding.UTF8.GetBytes("select 'é';"));

        using var reader = ScriptFileEncoding.Open(path, Token, ScriptFileEncoding.FromName("WIN1252"));

        Assert.Equal("windows-1252", reader.CurrentEncoding.WebName);
    }

    [Theory]
    [InlineData("WIN1250", "windows-1250")]
    [InlineData("ISO8859_2", "iso-8859-2")]
    [InlineData("UTF8", "utf-8")]
    [InlineData("none", null)]
    public void FromName_MapsFirebirdCharsets(string name, string? webName) =>
        Assert.Equal(webName ?? Encoding.GetEncoding(0).WebName, ScriptFileEncoding.FromName(name).WebName);

    // The five bytes Windows-1252 leaves undefined must not make an ANSI file unreadable.
    [Fact]
    public void Windows1252_StrictDecoding_AcceptsEveryByte()
    {
        var encoding = ScriptFileEncoding.FromName("WIN1252");
        var every = Enumerable.Range(0, 256).Select(b => (byte)b).ToArray();

        Assert.Equal(256, encoding.GetString(every).Length);
    }

    [Theory]
    [InlineData("NOSUCHSET")]
    [InlineData("WIN99999")]
    public void FromName_Unknown_IsAnIoError(string name) =>
        Assert.Throws<IOException>(() => ScriptFileEncoding.FromName(name));

    // A statement's ByteStop is where its text ends in the file, counted in bytes, whatever the
    // encoding, the preamble or the chunk size.
    [Theory]
    [InlineData("utf-8", true, 3)]
    [InlineData("utf-8", false, 1000)]
    [InlineData("utf-16", true, 3)]
    [InlineData("utf-16", false, 2)]
    public async Task ByteStop_CountsFileBytes(string name, bool bom, int chunkSize)
    {
        Encoding encoding = name == "utf-8" ? new UTF8Encoding(bom, true) : new UnicodeEncoding(false, bom, true);
        const string text = "select 'é€' from t;\nselect 'ü' from u;\nselect 3";
        var bytes = (bom ? encoding.GetPreamble() : []).Concat(encoding.GetBytes(text)).ToArray();
        var path = Write(bytes);
        using var reader = ScriptFileEncoding.Open(path, Token, encoding);
        using var script = new ScriptReader(reader, path, chunkSize: chunkSize);

        var count = 0;
        while (await script.ReadAsync(Token) is { } statement)
        {
            count++;
            var expected = encoding.GetPreamble().Length + encoding.GetByteCount(text.AsSpan(0, (int)statement.Stop));
            Assert.Equal(expected, statement.ByteStop);
        }

        Assert.Equal(3, count);
    }
}
