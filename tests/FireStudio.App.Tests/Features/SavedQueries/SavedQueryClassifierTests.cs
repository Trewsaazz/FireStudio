using FireStudio.App.Features.SavedQueries;

namespace FireStudio.App.Tests.Features.SavedQueries;

public sealed class SavedQueryClassifierTests
{
    [Theory]
    [InlineData("select 1 from rdb$database", SavedQuerySafetyKind.ReadOnly)]
    [InlineData("-- comment\nwith cte as (select 1 as n from rdb$database) select * from cte;", SavedQuerySafetyKind.ReadOnly)]
    [InlineData("insert into t (id) values (:id)", SavedQuerySafetyKind.Write)]
    [InlineData("update t set name = :name where id = :id", SavedQuerySafetyKind.Write)]
    [InlineData("delete from t where id = :id", SavedQuerySafetyKind.Write)]
    [InlineData("execute procedure p_refresh", SavedQuerySafetyKind.Write)]
    [InlineData("update t set name = 'x'", SavedQuerySafetyKind.Destructive)]
    [InlineData("delete from t", SavedQuerySafetyKind.Destructive)]
    [InlineData("drop table t", SavedQuerySafetyKind.Destructive)]
    [InlineData("alter table t add col integer", SavedQuerySafetyKind.Destructive)]
    [InlineData("recreate table t (id integer)", SavedQuerySafetyKind.Destructive)]
    public void Classify_DetectsSafetyKind(string sql, SavedQuerySafetyKind expected)
    {
        Assert.Equal(expected, SavedQueryClassifier.Classify(sql));
    }

    [Fact]
    public void ReconcileParameters_PreservesExistingMetadataAndDropsRemoved()
    {
        var existing = new[]
        {
            new SavedQueryParameter("id", "Customer ID", "integer", "42"),
            new SavedQueryParameter("obsolete", "Old param", "varchar", "x"),
        };

        var reconciled = SavedQueryClassifier.ReconcileParameters(
            "select * from customers where id = :id and status = :status",
            existing);

        Assert.Equal(2, reconciled.Count);
        Assert.Equal("id", reconciled[0].Name);
        Assert.Equal("Customer ID", reconciled[0].Description);
        Assert.Equal("integer", reconciled[0].TypeHint);
        Assert.Equal("42", reconciled[0].DefaultValue);
        Assert.Equal("status", reconciled[1].Name);
        Assert.Equal(string.Empty, reconciled[1].Description);
    }

    [Fact]
    public void NormalizeFolderAndTags_CleanInput()
    {
        Assert.Equal("Diagnostics/Transactions", SavedQueryClassifier.NormalizeFolder("  \\Diagnostics//Transactions/ "));
        Assert.Equal(["dba", "perf"], SavedQueryClassifier.NormalizeTags([" dba ", "perf", "DBA", ""]));
    }
}
