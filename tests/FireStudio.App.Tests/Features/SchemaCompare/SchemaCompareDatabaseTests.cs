using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.SchemaCompare;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.App.Tests.Features.Scripts;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.SchemaCompare;

// End-to-end round-trip tests against real embedded Firebird 5 (ODS 13) and Firebird 3.0 (ODS 12).
[Collection(nameof(CoreRuntimeTests))]
public sealed class SchemaCompareDatabaseTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"firestudio-compare-{Guid.NewGuid():N}");
    private readonly FirebirdConnector _connector = new();
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public SchemaCompareDatabaseTests()
    {
        Directory.CreateDirectory(_directory);
        CoreRuntime.Initialize((_, _, _) => { });
    }

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        Directory.Delete(_directory, recursive: true);
    }

    private async Task<IDatabaseSession> CreateOrCopyDatabaseAsync(string fileName, bool legacy)
    {
        var path = Path.Combine(_directory, fileName);
        var settings = new ConnectionSettings { Database = path, User = "SYSDBA" };
        if (legacy)
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), path);
            return await _connector.ConnectAsync(settings, Token);
        }
        return await _connector.CreateDatabaseAsync(settings, 8192, "UTF8", Token);
    }

    private static async Task ExecuteAllAsync(IDatabaseSession session, params string[] statements)
    {
        foreach (var sql in statements)
            await session.ExecuteAsync(sql, cancellationToken: Token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RoundTripSync_ConvergesTargetToSource_WithZeroRemainingDiffs(bool legacy)
    {
        using var source = await CreateOrCopyDatabaseAsync("source.fdb", legacy);
        using var target = await CreateOrCopyDatabaseAsync("target.fdb", legacy);

        // Shared base schema + differences across every object type.
        await ExecuteAllAsync(source,
            "create domain D_MONEY as numeric(12,2) default 0 not null check (value >= 0)",
            "create domain D_NEW as varchar(25)",
            "create sequence G_SHARED start with 1 increment by 5",
            "create sequence G_NEW start with 10 increment by 2",
            "create exception EX_SHARED 'Updated error'",
            "create exception EX_NEW 'Brand new error'",
            "create role R_NEW",
            "comment on role R_NEW is 'App reader'",
            "create table PARENT_T (ID integer not null primary key, CODE varchar(10) not null unique, NOTE varchar(50))",
            "comment on table PARENT_T is 'café · 水'",
            "create table PK_TARGET (A integer not null, B integer not null, primary key (A, B))",
            "create table FK_HOLDER (ID integer not null primary key, A_ID integer not null, B_ID integer not null, constraint FK_HOLDER_PK foreign key (A_ID, B_ID) references PK_TARGET(A, B))",
            "create table SHARED_T (ID integer not null primary key, NEW_COL varchar(30) default 'abc', AMOUNT D_MONEY, CALC computed by (ID * 3), PARENT_ID integer references PARENT_T(ID))",
            "create table NEW_A (ID integer not null primary key, B_ID integer)",
            "create table NEW_B (ID integer not null primary key, A_ID integer references NEW_A(ID))",
            "alter table NEW_A add constraint FK_NEW_A_B foreign key (B_ID) references NEW_B(ID)",
            "create index IX_PARENT_CODE on PARENT_T computed by (upper(CODE))",
            "create index IX_INACTIVE on SHARED_T (NEW_COL)",
            "alter index IX_INACTIVE inactive",
            "create view V_BASE as select ID, NEW_COL from SHARED_T",
            "create view V_TOP as select ID, NEW_COL from V_BASE",
            "create function F_DOUBLE (X integer) returns integer as begin return X * 2; end",
            "create procedure P_SECOND (X integer) returns (Y integer) as begin Y = F_DOUBLE(:X); suspend; end",
            "create procedure P_FIRST (X integer) returns (Y integer) as begin execute procedure P_SECOND :X returning_values :Y; suspend; end",
            "create package PKG_SYNC as begin function ping returns integer; function pong returns integer; end",
            "create package body PKG_SYNC as begin function ping returns integer as begin return 1; end function pong returns integer as begin return 2; end end",
            "create trigger TRG_PARENT for PARENT_T active before insert position 1 as begin if (new.NOTE is null) then new.NOTE = ''; end",
            "create trigger TRG_MOVED for SHARED_T active before insert position 0 as begin end",
            "create trigger TRG_DB active on connect position 0 as begin end");

        if (legacy)
            await ExecuteAllAsync(source, "create table ID_T (ID integer generated by default as identity (start with 10))");
        else
            await ExecuteAllAsync(source,
                "create table ID_T (ID integer generated always as identity (start with 10 increment by 2))",
                "create index IX_PARTIAL on SHARED_T (PARENT_ID) where PARENT_ID is not null");

        // Advance source generator value so we confirm CurrentValue is ignored.
        await source.ExecuteAsync("select gen_id(G_SHARED, 100) from rdb$database", cancellationToken: Token);

        await ExecuteAllAsync(target,
            "create domain D_MONEY as numeric(10,2) default 0 not null",
            "create domain D_OLD as integer",
            "create sequence G_SHARED start with 1 increment by 1",
            "create sequence G_OLD start with 1 increment by 1",
            "create exception EX_SHARED 'Old error'",
            "create exception EX_OLD 'To drop'",
            "create role R_OLD",
            "create table OLD_T (ID integer not null primary key)",
            "create table PARENT_T (ID integer not null primary key, CODE varchar(10) not null unique, NOTE varchar(20))",
            "create table PK_TARGET (A integer not null, B integer not null, primary key (A))",
            "create table FK_HOLDER (ID integer not null primary key, A_ID integer not null, B_ID integer not null, constraint FK_HOLDER_PK foreign key (A_ID) references PK_TARGET(A))",
            "create table SHARED_T (ID integer not null primary key, PARENT_ID integer references PARENT_T(ID), AMOUNT D_MONEY, CALC computed by (ID * 2), OLD_COL varchar(10))",
            "create index IX_OLD on SHARED_T (OLD_COL)",
            "create index IX_PARENT_CODE on PARENT_T (CODE)",
            "create view V_BASE as select ID, OLD_COL from SHARED_T",
            "create view V_OLD_BASE as select ID from OLD_T",
            "create view V_OLD_TOP as select ID from V_OLD_BASE",
            "create function F_OLD returns integer as begin return 0; end",
            "create procedure P_OLD as begin end",
            "create package PKG_SYNC as begin function ping returns integer; end",
            "create package body PKG_SYNC as begin function ping returns integer as begin return 0; end end",
            "create package PKG_OLD as begin procedure unused; end",
            "create trigger TRG_MOVED for PARENT_T active before insert position 0 as begin end",
            "create trigger TRG_OLD for OLD_T active before insert position 0 as begin end");

        var sourceSnapshot = await DatabaseSchemaLoader.LoadAsync(source, "source", cancellationToken: Token);
        var targetSnapshot = await DatabaseSchemaLoader.LoadAsync(target, "target", cancellationToken: Token);
        var initialDiff = SchemaComparer.Compare(sourceSnapshot, targetSnapshot);

        Assert.True(initialDiff.AddedCount > 0);
        Assert.True(initialDiff.ModifiedCount > 0);
        Assert.True(initialDiff.RemovedCount > 0);

        var sync = SyncScriptGenerator.Generate(initialDiff);
        Assert.True(sync.StatementCount > 0);

        // Execute the generated sync script against Target using the real ScriptRunner.
        var host = new FakeScriptHost();
        using var scriptConn = new SessionScriptConnection(target, "target", isProduction: false, ownsSession: false);
        var runner = new ScriptRunner(host, new ScriptOptions { Mode = ScriptMode.IsqlCompatible, OnError = ScriptOnError.Stop, IgnoreHarmlessErrors = false });
        var runResult = await runner.RunAsync(scriptConn, new ScriptSource.Text(sync.Script), startAt: null, Token);

        Assert.True(runResult.End == ScriptRunEnd.Completed,
            $"Sync script failed on FB ODS {target.Details.OdsMajor}: {runResult.FirstFailure?.Message}\nStatement: {runResult.FirstFailure?.Statement?.Text}\n\n{sync.Script}");
        Assert.Equal(0, runResult.Failed);

        // Reload Target and verify ZERO remaining schema differences.
        var targetAfter = await DatabaseSchemaLoader.LoadAsync(target, "target-after", cancellationToken: Token);
        var finalDiff = SchemaComparer.Compare(sourceSnapshot, targetAfter);

        Assert.True(finalDiff.AddedCount == 0 && finalDiff.ModifiedCount == 0 && finalDiff.RemovedCount == 0,
            "Remaining diffs after sync:\n" + string.Join("\n", finalDiff.Items
                .Where(i => i.Kind != SchemaDiffKind.Identical)
                .Select(i => $"{i.Kind} {i.Type} {i.Name}: {string.Join("; ", i.Details)}")));
    }

    [Fact]
    public async Task NewSequence_OnOds12Fixture_ReturnsOneOnFirstNextValue()
    {
        using var legacy = await CreateOrCopyDatabaseAsync("seq-ods12.fdb", legacy: true);
        Assert.Equal(12, legacy.Details.OdsMajor);

        var editor = new FireStudio.App.Features.ObjectEditor.GeneratorEditorViewModel(
            new ActiveConnection(legacy, null), "seq-ods12.fdb", name: null);
        await editor.LoadAsync();
        editor.NewName = "SEQ_ODS12";
        editor.CurrentValue = 0;
        editor.Increment = 1;
        await editor.ApplyCommand.ExecuteAsync(null);

        Assert.Null(editor.ErrorMessage);
        var result = await legacy.ExecuteAsync("select next value for \"SEQ_ODS12\" from rdb$database", cancellationToken: Token);
        Assert.Equal(1L, result.Rows[0][0]);
    }
}
