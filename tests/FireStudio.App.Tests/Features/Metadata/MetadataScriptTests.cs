using System.IO;
using FireStudio.App.Features.Metadata;
using FireStudio.App.Features.SqlEditor;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Metadata;

public sealed class MetadataScriptTests
{
    private const string Source = """
        SET SQL DIALECT 3;
        CREATE DOMAIN D AS INTEGER;
        CREATE GENERATOR S;
        CREATE TABLE "MiX ""ed" (ID D, VALUE INT);
        CREATE TABLE "MIX ""ED" (ID INT);
        CREATE GLOBAL TEMPORARY TABLE TEMP_T (ID INT) ON COMMIT PRESERVE ROWS;
        CREATE DESCENDING INDEX IX ON "MiX ""ed" (VALUE);
        CREATE INDEX OTHER_IX ON "MIX ""ED" (ID);
        CREATE VIEW V AS SELECT ID FROM "MiX ""ed";
        CREATE ROLE R;
        CREATE EXCEPTION E 'MiX "ed';
        ALTER TABLE "MiX ""ed" ADD CHECK (VALUE > 0);
        COMMENT ON COLUMN "MiX ""ed".ID IS 'identity';
        COMMENT ON INDEX IX IS 'metadata';
        GRANT SELECT(ID) ON "MiX ""ed" TO ROLE R;
        GRANT R TO DEFAULT_USER;
        SET TERM ^ ;
        CREATE OR ALTER PROCEDURE P AS BEGIN EXIT; END^
        CREATE FUNCTION F RETURNS INT AS BEGIN RETURN 1; END^
        CREATE TRIGGER TR FOR "MiX ""ed" ACTIVE BEFORE INSERT AS BEGIN NEW.ID = 1; END^
        CREATE PACKAGE PK AS BEGIN FUNCTION F RETURNS INT; END^
        SET TERM ; ^
        COMMIT WORK;
        SET TERM ^ ;
        ALTER PROCEDURE P AS BEGIN EXCEPTION E; END^
        CREATE PACKAGE BODY PK AS BEGIN FUNCTION F RETURNS INT AS BEGIN RETURN 2; END END^
        SET TERM ; ^
        COMMIT WORK;
        COMMENT ON FUNCTION PK.F IS 'member';
        GRANT EXECUTE ON PROCEDURE P TO USER DEFAULT_USER;
        """;

    [Theory]
    [InlineData(DatabaseObjectType.Domain, "D", "CREATE DOMAIN D")]
    [InlineData(DatabaseObjectType.Generator, "S", "CREATE GENERATOR S")]
    [InlineData(DatabaseObjectType.Table, "MiX \"ed", "CREATE TABLE \"MiX \"\"ed\"")]
    [InlineData(DatabaseObjectType.Table, "TEMP_T", "CREATE GLOBAL TEMPORARY TABLE TEMP_T")]
    [InlineData(DatabaseObjectType.Index, "IX", "CREATE DESCENDING INDEX IX")]
    [InlineData(DatabaseObjectType.View, "V", "CREATE VIEW V")]
    [InlineData(DatabaseObjectType.Role, "R", "GRANT R TO DEFAULT_USER")]
    [InlineData(DatabaseObjectType.Exception, "E", "CREATE EXCEPTION E")]
    [InlineData(DatabaseObjectType.Procedure, "P", "GRANT EXECUTE ON PROCEDURE P")]
    [InlineData(DatabaseObjectType.Function, "F", "CREATE FUNCTION F")]
    [InlineData(DatabaseObjectType.Trigger, "TR", "CREATE TRIGGER TR")]
    [InlineData(DatabaseObjectType.Package, "PK", "CREATE PACKAGE BODY PK")]
    public void ForObject_PicksTheExactKindAndIdentifier(DatabaseObjectType type, string name, string expected)
    {
        var sql = MetadataScript.ForObject(Source, type, name, TestContext.Current.CancellationToken);
        Assert.StartsWith("SET SQL DIALECT 3;", sql);
        Assert.Contains(expected, sql);
        Assert.DoesNotContain("CREATE INDEX OTHER_IX", sql);
        Assert.DoesNotContain("CREATE TABLE \"MIX \"\"ED\"", sql);
    }

    [Fact]
    public void ForObject_KeepsTableConstraintsIndexesCommentsAndGrants()
    {
        var sql = MetadataScript.ForObject(Source, DatabaseObjectType.Table, "MiX \"ed", TestContext.Current.CancellationToken);
        Assert.Contains("ADD CHECK", sql);
        Assert.Contains("CREATE DESCENDING INDEX IX", sql);
        Assert.Contains("COMMENT ON INDEX IX", sql);
        Assert.Contains("COMMENT ON COLUMN", sql);
        Assert.Contains("GRANT SELECT(ID)", sql);
        Assert.DoesNotContain("CREATE DOMAIN", sql);
        Assert.DoesNotContain("CREATE TRIGGER", sql);
        Assert.DoesNotContain("CREATE VIEW", sql);
    }

    [Fact]
    public void ForObject_RetainsPackageOrderTerminatorsAndMemberComments()
    {
        var sql = MetadataScript.ForObject(Source, DatabaseObjectType.Package, "PK", TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "SET SQL DIALECT", "CREATE PACKAGE PK", "COMMIT WORK", "CREATE PACKAGE BODY", "COMMIT WORK", "COMMENT ON FUNCTION" },
            SqlScript.Split(sql).Select(statement => string.Join(' ', statement.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(3))));
        Assert.Contains("SET TERM ^ ;", sql);
        Assert.Contains("SET TERM ; ^", sql);
        Assert.Contains("COMMENT ON FUNCTION PK.F", sql);
        Assert.DoesNotContain("RETURN 1", sql);
    }

    [Fact]
    public void ForObject_RejectsMissingDefinitionsAndHonorsCancellation()
    {
        Assert.Throws<IOException>(() => MetadataScript.ForObject(Source, DatabaseObjectType.Table, "missing", TestContext.Current.CancellationToken));
        Assert.ThrowsAny<OperationCanceledException>(() => MetadataScript.ForObject(Source, DatabaseObjectType.Table, "TEMP_T",
            new CancellationToken(canceled: true)));
    }
}
