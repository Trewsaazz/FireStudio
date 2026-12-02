using FireStudio.App.Features.TableData;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.TableData;

public class ColumnHeaderTests
{
    [Theory]
    [InlineData(ResultColumnKind.Integer, "Icon.Hash")]
    [InlineData(ResultColumnKind.Decimal, "Icon.Hash")]
    [InlineData(ResultColumnKind.Text, "Icon.Type")]
    [InlineData(ResultColumnKind.Date, "Icon.Calendar")]
    [InlineData(ResultColumnKind.Timestamp, "Icon.CalendarClock")]
    [InlineData(ResultColumnKind.Binary, "Icon.Binary")]
    [InlineData(ResultColumnKind.Unknown, null)]
    public void IconFor_PicksAnIconPerKindOfData(ResultColumnKind kind, string? expected)
    {
        Assert.Equal(expected, ColumnHeader.IconFor(kind));
    }

    [Fact]
    public void ToolTipFor_ShowsTheFullTypeAndTheKey()
    {
        var id = new ResultColumn { Name = "ID", TypeName = "INTEGER", Kind = ResultColumnKind.Integer, IsNullable = false };
        var name = new ResultColumn { Name = "NAME", TypeName = "VARCHAR(40)", Kind = ResultColumnKind.Text, IsNullable = true };

        Assert.Equal("INTEGER NOT NULL · Primary key", ColumnHeader.ToolTipFor(id, isPrimaryKey: true));
        Assert.Equal("VARCHAR(40)", ColumnHeader.ToolTipFor(name, isPrimaryKey: false));
        Assert.Equal("VARCHAR(40) · Foreign key", ColumnHeader.ToolTipFor(name, isPrimaryKey: false, isForeignKey: true));
        Assert.Equal("INTEGER NOT NULL · Primary key · Foreign key", ColumnHeader.ToolTipFor(id, isPrimaryKey: true, isForeignKey: true));
    }
}
