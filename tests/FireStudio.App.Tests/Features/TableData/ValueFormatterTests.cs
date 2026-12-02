using System.Globalization;
using FireStudio.App.Features.TableData;

namespace FireStudio.App.Tests.Features.TableData;

public class ValueFormatterTests
{
    public static TheoryData<object?, string> Values => new()
    {
        { null, "<null>" },
        { true, "true" },
        { 42L, "42" },
        { -1234.56m, "-1234.56" },
        { 1.5d, "1.5" },
        { "text", "text" },
        { "170141183460469231731687303715884105727", "170141183460469231731687303715884105727" },
        { new DateOnly(2026, 9, 23), "2026-09-23" },
        { new TimeOnly(13, 45, 30), "13:45:30" },
        { new TimeOnly(13, 45, 30).Add(TimeSpan.FromTicks(1234 * 1000)), "13:45:30.1234" },
        { new DateTime(2026, 9, 23, 13, 45, 30), "2026-09-23 13:45:30" },
        { new byte[] { 0xCA, 0xFE }, "0xCAFE" },
    };

    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(900L, "900 B")]
    [InlineData(1023L, "1023 B")]
    [InlineData(1024L, "1 KB")]
    [InlineData(12_288L, "12 KB")]
    [InlineData(3_565_158L, "3.4 MB")]
    [InlineData(5L * 1024 * 1024 * 1024, "5 GB")]
    public void FormatSize_ReadsLikePeopleWriteIt(long bytes, string expected)
    {
        Assert.Equal(expected, ValueFormatter.FormatSize(bytes, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("one line", "one line")]
    [InlineData("first\nsecond", "first\u23CEsecond")]
    [InlineData("first\r\nsecond", "first \u23CE second")]
    public void SingleLine_MarksLineBreaks(string text, string expected)
    {
        Assert.Equal(expected, ValueFormatter.SingleLine(text));
    }

    [Theory]
    [MemberData(nameof(Values))]
    public void Format_UsesUnambiguousInvariantFormats(object? value, string expected)
    {
        Assert.Equal(expected, ValueFormatter.Format(value));
    }

    [Fact]
    public void Format_LongBinary_IsShortenedWithItsSize()
    {
        var text = ValueFormatter.Format(new byte[1000]);

        Assert.StartsWith("0x" + new string('0', ValueFormatter.MaxBinaryBytes * 2) + "…", text);
        Assert.EndsWith("(1,000 bytes)", text);
    }
}
