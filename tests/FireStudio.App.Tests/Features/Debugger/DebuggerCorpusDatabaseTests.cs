using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.App.Tests.Diagnostics;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Debugger;

// The corpus is only worth parsing if Firebird accepts it: create the schema and every routine, in file order, in
// a temporary database on each engine. (Phase 3 also runs them, original against instrumented.)
[Collection(nameof(CoreRuntimeTests))]
public sealed class DebuggerCorpusDatabaseTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"firestudio-corpus-test-{Guid.NewGuid():N}.fdb");

    public DebuggerCorpusDatabaseTests() => CoreRuntime.Initialize((_, _, _) => { });

    public void Dispose()
    {
        CoreRuntime.Shutdown();
        File.Delete(_path);
    }

    [Theory]
    [InlineData("Engine13")]
    [InlineData("Engine12")]
    public async Task EveryCorpusRoutineCompiles(string engine)
    {
        var settings = new ConnectionSettings { Database = _path, User = "SYSDBA" };
        if (engine == "Engine12")
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "fb3-ods12.fdb"), _path);
        else
            DatabaseConnection.Create(settings).Dispose();

        using var session = await new FirebirdConnector().ConnectAsync(settings, TestContext.Current.CancellationToken);
        var failures = new List<string>();
        foreach (var statement in DebuggerCorpus.Schema)
            await Run(session, "schema", statement, failures);
        foreach (var file in DebuggerCorpus.Files)
        {
            if (file.Fb5Only && engine == "Engine12")
                continue;
            foreach (var statement in file.Statements)
                await Run(session, file.Name, statement, failures);
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));

        // The editors hold what Firebird stores after AS, not the CREATE text: it must read the same way.
        foreach (var file in DebuggerCorpus.Files)
        {
            if (file.Fb5Only && engine == "Engine12")
                continue;
            foreach (var statement in file.RoutineStatements)
                await CompareWithStoredSource(session, file.Name, statement, failures);
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static async Task CompareWithStoredSource(IDatabaseSession session, string file, string statement, List<string> failures)
    {
        var create = PsqlParser.ParseCreate(statement);
        if (create.Kind is not (PsqlCreateKind.Procedure or PsqlCreateKind.Trigger))
            return;

        var token = TestContext.Current.CancellationToken;
        var stored = create.Kind == PsqlCreateKind.Procedure
            ? (await session.DescribeProcedureAsync(create.Name, token)).Source
            : (await session.DescribeTriggerAsync(create.Name, token)).Source;
        try
        {
            var fromBody = StatementTable.Build(PsqlParser.ParseBody(
                stored ?? string.Empty, create.Kind == PsqlCreateKind.Procedure ? PsqlRoutineKind.Procedure : PsqlRoutineKind.Trigger));
            var fromCreate = StatementTable.Build(create.Routines.Single());
            if (!fromBody.Entries.Select(e => (e.Kind, e.Routine)).SequenceEqual(fromCreate.Entries.Select(e => (e.Kind, e.Routine))))
                failures.Add($"{file}: the stored source reads as other statements than the CREATE text");
        }
        catch (PsqlSyntaxException ex)
        {
            failures.Add($"{file}: the stored source does not parse: {ex.Message}");
        }
    }

    private static async Task Run(IDatabaseSession session, string file, string statement, List<string> failures)
    {
        try
        {
            await session.ExecuteAsync(statement, cancellationToken: TestContext.Current.CancellationToken);
        }
        catch (CoreException ex)
        {
            failures.Add($"{file}: {ex.Message.ReplaceLineEndings(" ")}");
        }
    }
}
