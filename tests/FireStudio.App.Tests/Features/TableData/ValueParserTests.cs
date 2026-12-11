using FireStudio.App.Features.TableData;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.TableData;

public class ValueParserTests
{
    public static TheoryData<object, ResultColumnKind> Values => new()
    {
        { true, ResultColumnKind.Boolean },
        { 42L, ResultColumnKind.Integer },
        { -1234.56m, ResultColumnKind.Decimal },
        { 1.5d, ResultColumnKind.Float },
        { "text", ResultColumnKind.Text },
        { new DateOnly(2026, 9, 23), ResultColumnKind.Date },
        { new TimeOnly(13, 45, 30), ResultColumnKind.Time },
        { new TimeOnly(13, 45, 30).Add(TimeSpan.FromTicks(1234 * 1000)), ResultColumnKind.Time },
        { new DateTime(2026, 9, 23, 13, 45, 30), ResultColumnKind.Timestamp },
    };

    [Theory]
    [MemberData(nameof(Values))]
    public void Parse_RoundTripsWhatFormatProduces(object value, ResultColumnKind kind)
    {
        var text = ValueFormatter.Format(value);

        Assert.Equal(value, ValueParser.Parse(text, kind));
    }

    [Theory]
    [InlineData(ResultColumnKind.Integer)]
    [InlineData(ResultColumnKind.Decimal)]
    [InlineData(ResultColumnKind.Float)]
    [InlineData(ResultColumnKind.Date)]
    [InlineData(ResultColumnKind.Time)]
    [InlineData(ResultColumnKind.Timestamp)]
    [InlineData(ResultColumnKind.Boolean)]
    public void Parse_EmptyText_IsNull(ResultColumnKind kind)
    {
        Assert.Null(ValueParser.Parse(string.Empty, kind));
    }

    [Fact]
    public void Parse_EmptyText_InTextColumn_ReturnsEmptyString()
    {
        Assert.Equal(string.Empty, ValueParser.Parse(string.Empty, ResultColumnKind.Text));
    }

    [Theory]
    [InlineData("nope", ResultColumnKind.Integer)]
    [InlineData("nope", ResultColumnKind.Decimal)]
    [InlineData("nope", ResultColumnKind.Date)]
    [InlineData("nope", ResultColumnKind.Boolean)]
    public void Parse_Malformed_ThrowsFormatException(string text, ResultColumnKind kind)
    {
        Assert.Throws<FormatException>(() => ValueParser.Parse(text, kind));
    }

    [Fact]
    public void Parse_Binary_IsNotSupported()
    {
        Assert.Throws<FormatException>(() => ValueParser.Parse("0xCAFE", ResultColumnKind.Binary));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("1", true)]
    [InlineData("yes", true)]
    [InlineData("false", false)]
    [InlineData("0", false)]
    [InlineData("no", false)]
    public void Parse_Boolean_AcceptsCommonSpellings(string text, bool expected)
    {
        Assert.Equal(expected, ValueParser.Parse(text, ResultColumnKind.Boolean));
    }

    [Fact]
    public void Parse_DecimalBeyondSystemDecimal_StaysText()
    {
        const string int128 = "170141183460469231731687303715884105727";

        Assert.Equal(int128, ValueParser.Parse(int128, ResultColumnKind.Decimal));
    }
}
