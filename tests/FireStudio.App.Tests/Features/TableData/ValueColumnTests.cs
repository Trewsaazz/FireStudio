using System.Globalization;
using FireStudio.App.Features.TableData;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.TableData;

public class ValueColumnTests
{
    private static string Shown(object? value) =>
        (string)ValueColumn.DisplayConverter.Instance.Convert(value, typeof(string), null, CultureInfo.InvariantCulture);

    [Fact]
    public void Display_ShowsNullAsNull_AndAnEmptyStringAsEmpty()
    {
        Assert.Equal("NULL", Shown(null));
        Assert.Equal(string.Empty, Shown(string.Empty));
    }

    [Fact]
    public void Display_ShowsBinaryValuesAsTheirSize()
    {
        Assert.Equal("BLOB · 12 KB", Shown(new byte[12_288]));
    }

    [Fact]
    public void Display_KeepsMultiLineTextOnOneLine()
    {
        Assert.Equal("a⏎b", Shown("a\nb"));
    }

    [Fact]
    public void Edit_ShowsNullAsAnEmptyCell_AndReadsAnEmptyCellAsNull()
    {
        var converter = new ValueColumn.EditConverter(ResultColumnKind.Integer);

        Assert.Equal(string.Empty, converter.Convert(null, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Null(converter.ConvertBack(string.Empty, typeof(object), null, CultureInfo.InvariantCulture));
        Assert.Equal(42L, converter.ConvertBack("42", typeof(object), null, CultureInfo.InvariantCulture));
    }

    // Typing NULL into a text column stores the text, never SQL NULL.
    [Fact]
    public void Edit_TypingNullInTextIsText()
    {
        var converter = new ValueColumn.EditConverter(ResultColumnKind.Text);

        Assert.Equal("NULL", converter.ConvertBack("NULL", typeof(object), null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Edit_EmptyTextInTextColumn_ReturnsEmptyString()
    {
        var converter = new ValueColumn.EditConverter(ResultColumnKind.Text);

        Assert.Equal(string.Empty, converter.ConvertBack(string.Empty, typeof(object), null, CultureInfo.InvariantCulture));
    }
}
