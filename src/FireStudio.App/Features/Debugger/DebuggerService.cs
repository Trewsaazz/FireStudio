using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger.Instrumentation;
using FireStudio.App.Features.Debugger.Psql;
using FireStudio.App.Features.SqlEditor;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Debugger;

// How a debug run starts (plan sections 7.5 and 9). ReadOnly runs in a read-only transaction (production connections
// default to it); LockWaitSeconds null waits for no lock.
public sealed record DebugLaunchOptions(
    bool ReadOnly = false,
    TransactionIsolation Isolation = TransactionIsolation.ReadCommitted,
    int? LockWaitSeconds = null,
    bool ContainAutonomous = true,
    int MaxValueLength = 4000,
    DebugSessionOptions? Session = null,
    IReadOnlyList<ValueOverride>? Overrides = null,
    int T2BufferCap = 900,
    bool FireAllTriggers = false);

// The debug run did not start. When Firebird refused the generated block for a reason in the user's own text, Source
// and Offset say where, so the editor can show it like an Apply error; otherwise the generator's text is at fault and
// GeneratedSql is the block, for a bug report.
public sealed class DebugStartException(string message, PsqlSource? source, int offset, string? generatedSql, Exception? inner = null)
    : Exception(message, inner)
{
    public PsqlSource? ErrorSource { get; } = source;

    public int Offset { get; } = offset;

    public string? GeneratedSql { get; } = generatedSql;
}

// Owns the debug session (one at a time: plan decision D8): turns a routine and its inputs into an instrumented block,
// starts the run on a connection of its own and hands the session out. The App stops it when the connection goes away.
public sealed class DebuggerService : IDisposable
{
    public DebugSession? Current { get; private set; }

    public event EventHandler? CurrentChanged;

    // Prepares, instruments and starts the routine, then runs it up to its first statement. Throws
    // InvalidOperationException when another session is active, PsqlSyntaxException (with its line) when the text is
    // not PSQL FireStudio reads, InstrumentationException when it cannot be instrumented, DebugStartException when
    // Firebird refuses the block, and CoreException when the connection fails.
    public async Task<DebugSession> StartAsync(
        IDatabaseSession database, DebugTarget target, IReadOnlyList<DebugInput> inputs, DebugLaunchOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new DebugLaunchOptions();
        if (Current is { IsActive: true })
            throw new InvalidOperationException("A debug session is already running.");
        Current?.Dispose();
        Current = null;

        var firebird4 = database.Details.OdsMajor >= 13;
        var firebird5 = database.Details.OdsMajor > 13 || (database.Details.OdsMajor == 13 && database.Details.OdsMinor >= 1);
        var plan = await new RoutineSource(database).PrepareAsync(target, options.FireAllTriggers, cancellationToken);
        var block = PsqlInstrumenter.Generate(
            plan, inputs, new InstrumentOptions(options.MaxValueLength, options.ContainAutonomous, firebird4, options.Overrides, firebird5, options.T2BufferCap));

        IDebugRun run;
        try
        {
            run = await database.StartDebugRunAsync(
                block.Sql, block.Parameters, new DebugRunOptions(options.Isolation, options.ReadOnly, options.LockWaitSeconds), cancellationToken);
        }
        catch (CoreException ex) when (ex.Kind == CoreErrorKind.Database)
        {
            throw await Explain(database, block, ex, cancellationToken);
        }

        var session = new DebugSession(block, run, options.Session);
        Current = session;
        CurrentChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            await session.StartAsync(cancellationToken);
        }
        catch
        {
            session.Dispose();
            throw;
        }

        return session;
    }

    // Stops the session, if any, and rolls everything back.
    public async Task StopAsync()
    {
        if (Current is { } session)
            await session.StopAsync();
    }

    public void Dispose()
    {
        Current?.Dispose();
        Current = null;
    }

    // Asks Firebird where the problem is (CheckAsync prepares without running) and maps it back to the user's text.
    private static async Task<DebugStartException> Explain(IDatabaseSession database, InstrumentedBlock block, CoreException error, CancellationToken cancellationToken)
    {
        try
        {
            if (await database.CheckAsync(block.Sql, cancellationToken) is { Line: > 0 } problem
                && block.OriginOf(SqlScript.OffsetOf(block.Sql, problem.Line, problem.Column)) is var origin)
            {
                return origin is { } found
                    ? new DebugStartException(problem.Message, found.Source, found.Offset, null, error)
                    : new DebugStartException($"FireStudio could not instrument this routine: {problem.Message}", null, 0, block.Sql, error);
            }
        }
        catch (CoreException)
        {
            // The check itself failed: the original error is all there is.
        }

        return new DebugStartException(error.Message, null, 0, block.Sql, error);
    }
}
