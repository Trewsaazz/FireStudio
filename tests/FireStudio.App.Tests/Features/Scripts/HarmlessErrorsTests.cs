using FireStudio.App.Features.Scripts;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Scripts;

public sealed class HarmlessErrorsTests
{
    private const long NoMetaUpdate = 335544351;

    private static CoreException FirebirdError(params long[] codes) =>
        new("Firebird error", CoreErrorKind.Database, codes, -607, "42000");

    [Theory]
    [InlineData("drop table missing_t", 336397206)]
    [InlineData("drop view missing_v", 336397207)]
    [InlineData("drop procedure missing_p", 336068748)]
    [InlineData("drop function missing_f", 336068649)]
    [InlineData("drop trigger missing_tr", 336068755)]
    [InlineData("drop index missing_ix", 336068656)]
    [InlineData("drop generator missing_g", 335544463)]
    [InlineData("drop sequence missing_s", 335544463)]
    [InlineData("drop exception missing_e", 336068752)]
    [InlineData("drop domain missing_d", 336068697)]
    [InlineData("drop package missing_pkg", 336068864)]
    [InlineData("drop role missing_r", 336068763)]
    [InlineData("alter table t drop col", 336068784)]
    [InlineData("alter table \"My Table\" drop constraint pk_t", 336068738)]
    public void DropOfMissingObject_WithNotFoundCode_IsHarmless(string sql, long notFoundCode)
    {
        var error = FirebirdError(NoMetaUpdate, notFoundCode);

        Assert.True(HarmlessErrors.IsHarmless(sql, error));
    }

    [Fact]
    public void AlterTableAdd_WithTableNotFoundCode_IsNotHarmless()
    {
        var error = FirebirdError(NoMetaUpdate, 336397206);

        Assert.False(HarmlessErrors.IsHarmless("alter table no_such add c int", error));
    }

    [Fact]
    public void Drop_WithUnrelatedCode_IsNotHarmless()
    {
        var error = FirebirdError(NoMetaUpdate, 335544345); // lock conflict / unrelated

        Assert.False(HarmlessErrors.IsHarmless("drop table t", error));
    }

    [Fact]
    public void Drop_WithoutNoMetaUpdateFirst_IsNotHarmless()
    {
        var error = FirebirdError(336397206);

        Assert.False(HarmlessErrors.IsHarmless("drop table t", error));
    }

    [Fact]
    public void Drop_WithoutGdsCodes_IsNotHarmless()
    {
        var error = new CoreException("Something failed", CoreErrorKind.Database);

        Assert.False(HarmlessErrors.IsHarmless("drop table t", error));
    }
}
