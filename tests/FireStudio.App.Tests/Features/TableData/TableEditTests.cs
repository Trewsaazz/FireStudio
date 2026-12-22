using FireStudio.App.Features.TableData;

namespace FireStudio.App.Tests.Features.TableData;

public class TableEditTests
{
    private static readonly string[] Columns = ["ID", "NAME", "CITY"];
    private static readonly int[] Key = [0];

    private static TableRow Loaded(params object?[] values) => new(values, isNew: false);

    [Fact]
    public void Update_SetsOnlyEditedColumns_AndTargetsTheLoadedKey()
    {
        var row = Loaded(7L, "Ann", "Oslo");
        row[2] = "Bergen";

        var statement = TableEdit.Update("CUSTOMERS", Columns, Key, row);

        Assert.Equal("update \"CUSTOMERS\" set \"CITY\" = ? where \"ID\" = ?", statement.Sql);
        Assert.Equal(["Bergen", "7"], statement.Parameters);
        Assert.True(statement.TargetsOneRow);
    }

    [Fact]
    public void Update_OfTheKeyItself_StillTargetsTheOriginalValue()
    {
        var row = Loaded(7L, "Ann", "Oslo");
        row[0] = 8L;

        var statement = TableEdit.Update("CUSTOMERS", Columns, Key, row);

        Assert.Equal("update \"CUSTOMERS\" set \"ID\" = ? where \"ID\" = ?", statement.Sql);
        Assert.Equal(["8", "7"], statement.Parameters);
    }

    [Fact]
    public void Update_ToNull_SendsANullParameter()
    {
        var row = Loaded(7L, "Ann", "Oslo");
        row[2] = null;

        Assert.Equal([null, "7"], TableEdit.Update("CUSTOMERS", Columns, Key, row).Parameters);
    }

    [Fact]
    public void Update_WithoutKey_IsRefused()
    {
        var row = Loaded(7L, "Ann", "Oslo");
        row[1] = "Bo";

        Assert.Throws<InvalidOperationException>(() => TableEdit.Update("CUSTOMERS", Columns, [], row));
    }

    [Fact]
    public void Delete_TargetsACompositeKey()
    {
        var row = Loaded(7L, "Ann", "Oslo");

        var statement = TableEdit.Delete("CUSTOMERS", Columns, [0, 2], row);

        Assert.Equal("delete from \"CUSTOMERS\" where \"ID\" = ? and \"CITY\" = ?", statement.Sql);
        Assert.Equal(["7", "Oslo"], statement.Parameters);
        Assert.True(statement.TargetsOneRow);
    }

    [Fact]
    public void Insert_SendsOnlyFilledInColumns_SoTheRestGetDefaults()
    {
        var row = new TableRow(new object?[3], isNew: true);
        row[1] = "Ann";

        var statement = TableEdit.Insert("CUSTOMERS", Columns, row);

        Assert.Equal("insert into \"CUSTOMERS\" (\"NAME\") values (?)", statement.Sql);
        Assert.Equal(["Ann"], statement.Parameters);
        Assert.False(statement.TargetsOneRow);
    }

    [Fact]
    public void Insert_OfAnUntouchedRow_UsesDefaultValues()
    {
        var statement = TableEdit.Insert("CUSTOMERS", Columns, new TableRow(new object?[3], isNew: true));

        Assert.Equal("insert into \"CUSTOMERS\" default values", statement.Sql);
        Assert.Empty(statement.Parameters);
    }

    [Fact]
    public void ToParameter_UsesInvariantUnambiguousText()
    {
        Assert.Equal("true", TableEdit.ToParameter(true));
        Assert.Equal("1234.5", TableEdit.ToParameter(1234.5m));
        Assert.Equal("2026-09-23 13:45:30.1234", TableEdit.ToParameter(new DateTime(2026, 9, 23, 13, 45, 30).AddTicks(1234 * 1000)));
        Assert.Null(TableEdit.ToParameter(null));
        var bytes = new byte[] { 0, 0xFF };
        Assert.Same(bytes, TableEdit.ToParameter(bytes));
    }
}
