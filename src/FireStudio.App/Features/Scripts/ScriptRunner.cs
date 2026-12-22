using System.Diagnostics;
using System.Globalization;
using System.IO;
using FireStudio.App.Connections;
using FireStudio.App.Features.History;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Scripts;

// Runs one script once against an IScriptConnection through an IScriptHost, with isql commands,
// transaction modes, error policies, INPUT files and progress reporting. Not thread-safe: one caller.
public sealed class ScriptRunner
{
    private readonly IScriptHost _host;
    private readonly ScriptOptions _options;
    private readonly TimeProvider _time;
    private readonly List<ScriptLogEntry> _log = [];
    private readonly List<ScriptResultSet> _results = [];

    private bool _started;
    private ScriptRunState _state = ScriptRunState.Idle;
    private ScriptMode _mode;
    private bool _autoDdl;
    private ScriptOnError _onError;
    private bool _skipAll;
    private int _maxRows;
    private string? _charset;
    private ScriptAnalysis? _analysis;

    private IScriptConnection? _connection;
    private bool _txWasOpenAtStart;
    private bool _txOpenedByRunner;
    private bool _txHasWork;
    private int _changesSinceCommit;
    private bool _commitEveryProductionConfirmed;
    private bool _commitEveryProductionDeclined;

    private TextWriter? _output;
    private string? _outputPath;
    private int _ordinal;
    private int _completed;
    private int _failed;
    private int _keptSuccesses;
    private int _successesNotKept;
    private ScriptLogEntry? _firstFailure;
    private ScriptLogEntry? _lastEntry;
    private QueryResultData? _lastRows;
    private IQueryCursor? _openCursor;
    private bool _openCursorInTransaction;
    private bool _openCursorCanStay;
    private bool _ddlCommittedOnItsOwn;
    private ScriptRunEnd _end = ScriptRunEnd.Completed;
    private ScriptPosition? _continueAt;
    private ScriptEndAction? _explicitEndAction;
    private bool _transactionOutcomeUnknown;
    private bool _stopLoop;

    private Stopwatch _runClock = null!;
    private DateTimeOffset _lastProgressAt;
    private int? _progressTotal;
    private string? _lastFile;
    private int _lastLine;
    private long? _rootBytesConsumed;

    public ScriptRunner(IScriptHost host, ScriptOptions options, TimeProvider? time = null)
    {
        _host = host;
        _options = options;
        _time = time ?? TimeProvider.System;
    }

    public ScriptRunState State => _state;

    public event EventHandler? StateChanged;

    public IReadOnlyList<ScriptLogEntry> Log => _log;

    public IReadOnlyList<ScriptResultSet> Results => _results;

    // Runs source from startAt (or the beginning). Throws InvalidOperationException if called twice.
    // Never throws CoreException: Firebird errors become log entries and follow OnError.
    public async Task<ScriptRunOutcome> RunAsync(
        IScriptConnection? connection, ScriptSource source, ScriptPosition? startAt, CancellationToken cancellationToken)
    {
        if (_started)
            throw new InvalidOperationException("ScriptRunner.RunAsync cannot be called more than once.");
        _started = true;

        _connection = connection;
        _mode = _options.Mode;
        _autoDdl = _mode == ScriptMode.IsqlCompatible;
        _onError = _options.OnError;
        _maxRows = _options.RowsPerResult;
        if (source is ScriptSource.File && startAt?.Settings is { } saved)
        {
            _mode = saved.Mode;
            _autoDdl = saved.AutoDdl;
            _onError = saved.OnError;
            _skipAll = saved.SkipAll;
            _maxRows = saved.MaxRows;
            _charset = saved.Charset;
            _changesSinceCommit = saved.ChangesSinceCommit;
        }
        _txWasOpenAtStart = connection?.InTransaction == true;

        _runClock = Stopwatch.StartNew();
        _lastProgressAt = _time.GetUtcNow();
        SetState(ScriptRunState.Running);

        Stack<StatementFeed> feeds = new();
        try
        {
            if (await PrepareAsync(source, startAt, cancellationToken) is { } declined)
                return declined;

            await OpenFeedsAsync(feeds, source, startAt, cancellationToken);
            if (startAt?.Output is { } output)
            {
                _output = await _host.ResumeOutputAsync(output, cancellationToken);
                _outputPath = output.Path;
            }

            while (!_stopLoop && await NextStatementAsync(feeds, cancellationToken) is var (statement, feed))
            {
                _lastFile = statement.File;
                _lastLine = statement.Line;

                if (cancellationToken.IsCancellationRequested)
                {
                    RecordCancellation(statement, feeds, feed.Terminator, TimeSpan.Zero);
                    break;
                }

                DisposeOpenCursor();
                await ExecuteStatementAsync(statement, feed, feeds, source, cancellationToken);
                if (source is ScriptSource.File && ReferenceEquals(feed, feeds.LastOrDefault()))
                    _rootBytesConsumed = statement.ByteStop;
                MaybeReportProgress(force: false);
            }
        }
        catch (OperationCanceledException)
        {
            if (_end == ScriptRunEnd.Completed)
                _end = ScriptRunEnd.Cancelled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
        {
            // Opening or reading the next feed can fail between statements. Finish any
            // transaction through the same end policy as a stopped statement.
            LogFailure(new ScriptLogEntry(_ordinal + 1, null, null, ScriptEntryStatus.Failed,
                ScriptEntryOutcome.None, null, null, TimeSpan.Zero, ex.Message, null, null));
            _end = ScriptRunEnd.Stopped;
            _continueAt = null;
        }
        finally
        {
            foreach (var feed in feeds)
                feed.Dispose();
            await FinishOutputAsync();
        }

        var endAction = await EndAsync();
        if (endAction == ScriptEndAction.Unknown)
            _continueAt = null;
        _runClock.Stop();
        MaybeReportProgress(force: true);

        if (_openCursor is not null && (_openCursor.IsFinished || !_openCursorCanStay))
            DisposeOpenCursor();

        SetState(ScriptRunState.Finished);
        return new ScriptRunOutcome(
            _end,
            _completed,
            _failed,
            _progressTotal ?? _ordinal,
            _firstFailure,
            _lastEntry,
            _lastRows,
            _openCursor,
            _continueAt,
            _connection,
            endAction,
            _ddlCommittedOnItsOwn,
            _successesNotKept,
            _runClock.Elapsed);
    }

    private void SetState(ScriptRunState next)
    {
        if (_state == next)
            return;
        _state = next;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task<ScriptRunOutcome?> PrepareAsync(ScriptSource source, ScriptPosition? startAt, CancellationToken cancellationToken)
    {
        var checkOneTx = _mode == ScriptMode.OneTransaction && _options.WarnDmlOnNewObjects;
        var shouldAnalyze = source is ScriptSource.Text or ScriptSource.Statements
            || source is ScriptSource.File { AnalyzeBeforeRun: true }
            || _connection?.IsProduction == true
            || checkOneTx;

        if (shouldAnalyze)
        {
            _analysis = await ScriptAnalyzer.AnalyzeAsync(source, _host.OpenInputAsync, checkOneTx, cancellationToken, startAt);
            _progressTotal = _analysis.Counts.Statements;
        }

        if (_connection is { IsProduction: true } prod)
        {
            if (!await _host.ConfirmProductionRunAsync(prod, _analysis!, cancellationToken))
                return DeclinedOutcome();
        }

        if (checkOneTx && _analysis!.DmlOnNewObjects.Count > 0)
        {
            switch (await _host.ConfirmOneTransactionAsync(_analysis.DmlOnNewObjects, cancellationToken))
            {
                case OneTransactionChoice.UseIsqlCompatible:
                    _mode = ScriptMode.IsqlCompatible;
                    _autoDdl = true;
                    break;
                case OneTransactionChoice.Cancel:
                    return DeclinedOutcome();
            }
        }

        return null;
    }

    private ScriptRunOutcome DeclinedOutcome()
    {
        _runClock.Stop();
        SetState(ScriptRunState.Finished);
        return new ScriptRunOutcome(
            ScriptRunEnd.Declined,
            0, 0, 0,
            null, null, null, null, null,
            _connection,
            ScriptEndAction.None,
            false,
            0,
            _runClock.Elapsed);
    }

    private async Task OpenFeedsAsync(
        Stack<StatementFeed> feeds, ScriptSource source, ScriptPosition? startAt, CancellationToken cancellationToken)
    {
        if (startAt is { Frames.Count: > 0 } pos)
        {
            feeds.Push(await StatementFeed.OpenAsync(source, _host.OpenInputAsync, cancellationToken, pos.Frames[0]));
            for (var i = 1; i < pos.Frames.Count; i++)
                feeds.Push(await StatementFeed.OpenFrameAsync(pos.Frames[i], _host.OpenInputAsync, cancellationToken));
        }
        else
        {
            feeds.Push(await StatementFeed.OpenAsync(source, _host.OpenInputAsync, cancellationToken));
        }
    }

    private static async Task<(ScriptStatement Statement, StatementFeed Feed)?> NextStatementAsync(
        Stack<StatementFeed> feeds, CancellationToken cancellationToken)
    {
        while (feeds.Count > 0)
        {
            var feed = feeds.Peek();
            if (await feed.ReadAsync(cancellationToken) is { } statement)
                return (statement, feed);
            feeds.Pop().Dispose();
        }
        return null;
    }

    private async Task ExecuteStatementAsync(
        ScriptStatement statement, StatementFeed feed, Stack<StatementFeed> feeds, ScriptSource source, CancellationToken cancellationToken)
    {
        var currentStatement = statement;
        var terminator = feed.Terminator;

        while (true)
        {
            _host.OnStatementStarting(_ordinal + 1, currentStatement);
            var command = ScriptCommands.Classify(currentStatement.Text);
            var clock = Stopwatch.StartNew();
            FailureInfo? failure = null;

            try
            {
                if (command is ScriptCommand.Sql)
                    failure = await ExecuteSqlAsync(currentStatement, clock, cancellationToken);
                else
                    failure = await ExecuteCommandAsync(currentStatement, command, feed, feeds, source, clock, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                clock.Stop();
                RecordCancellation(currentStatement, feeds, terminator, clock.Elapsed);
                _stopLoop = true;
                return;
            }

            if (failure is null)
                return;

            clock.Stop();
            if (_options.IgnoreHarmlessErrors && failure.Error is { } coreError && HarmlessErrors.IsHarmless(currentStatement.Text, coreError))
            {
                LogEntry(new ScriptLogEntry(
                    _ordinal + 1, currentStatement, command,
                    ScriptEntryStatus.Ignored, ScriptEntryOutcome.None,
                    null, null, clock.Elapsed, coreError.Message, coreError, failure.ErrorOffset));
                return;
            }

            var retryText = await HandleFailureAsync(currentStatement, command, failure, feeds, terminator, clock.Elapsed, cancellationToken);
            if (retryText is null)
                return;

            currentStatement = currentStatement with { Text = retryText };
        }
    }

    private sealed record FailureInfo(string Message, CoreException? Error, long? ErrorOffset);

    private async Task<FailureInfo?> ExecuteSqlAsync(
        ScriptStatement statement, Stopwatch clock, CancellationToken cancellationToken)
    {
        if (_connection is null)
            return new FailureInfo(Strings.Script_NoDatabase, null, null);

        var sql = statement.Text;
        IQueryCursor cursor;
        bool inTransaction;
        bool ddlInOwnTx = false;

        try
        {
            if (_connection.InTransaction)
            {
                inTransaction = true;
                ddlInOwnTx = _autoDdl;
                cursor = await _connection.RunInTransactionAsync(sql, _maxRows, ddlInOwnTx, cancellationToken);
            }
            else if (_mode == ScriptMode.EachStatement || (_autoDdl && ScriptCommands.IsAutoDdlStatement(sql)))
            {
                // Run AUTODDL statements in their own transaction before opening the script's Snapshot
                // transaction, so the Snapshot transaction opened by later DML can see the new objects.
                inTransaction = false;
                cursor = await _connection.RunAsync(sql, _maxRows, cancellationToken);
            }
            else
            {
                inTransaction = true;
                await _connection.BeginAsync(_options.Isolation, cancellationToken);
                _txOpenedByRunner = true;
                _txHasWork = false;
                ddlInOwnTx = _autoDdl;
                cursor = await _connection.RunInTransactionAsync(sql, _maxRows, ddlInOwnTx, cancellationToken);
            }
        }
        catch (CoreException ex)
        {
            if (statement.File is not null && ex.Kind == CoreErrorKind.Connection)
            {
                _transactionOutcomeUnknown = true;
                _stopLoop = true;
            }
            return FromCoreException(statement, ex);
        }

        clock.Stop();
        var data = cursor.First;
        var isDdl = data.StatementType == ResultStatementType.Ddl;
        var ranInScriptTx = inTransaction && !(ddlInOwnTx && isDdl);
        if (ranInScriptTx)
            _txHasWork = true;
        if (isDdl && (!inTransaction || ddlInOwnTx))
            _ddlCommittedOnItsOwn = true;

        ScriptEntryOutcome outcome;
        long? count = null;
        if (data.Columns.Count > 0)
        {
            outcome = ScriptEntryOutcome.Rows;
            count = data.Rows.Count;
        }
        else if (data.RowsAffected is { } affected)
        {
            outcome = ScriptEntryOutcome.Affected;
            count = affected;
        }
        else
        {
            outcome = ScriptEntryOutcome.Executed;
        }

        var entry = new ScriptLogEntry(
            _ordinal + 1, statement, new ScriptCommand.Sql(),
            ScriptEntryStatus.Succeeded, outcome, count, data.StatementType, clock.Elapsed,
            null, null, null);

        if (_output is not null && data.Columns.Count > 0)
        {
            using (cursor)
            {
                try
                {
                    await ScriptOutput.WriteAsync(_output, cursor, cancellationToken);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CoreException)
                {
                    LogEntry(entry);
                    LogOutputFailure(ex);
                    return null;
                }
            }
        }
        else if (data.Columns.Count > 0)
        {
            _lastRows = data;
            _openCursor = cursor;
            _openCursorInTransaction = ranInScriptTx;
            _openCursorCanStay = inTransaction || !ScriptCommands.TakesRowLocks(sql);
            RecordResult(new ScriptResultSet(entry.Ordinal, statement, data));
        }
        else
        {
            cursor.Dispose();
        }

        LogEntry(entry);

        if (ranInScriptTx && _options.CommitEvery > 0 && ScriptCommands.ChangesData(sql))
        {
            _changesSinceCommit++;
            if (_changesSinceCommit >= _options.CommitEvery && !_commitEveryProductionDeclined)
                await CommitEveryAsync(cancellationToken);
        }

        return null;
    }

    private async Task CommitEveryAsync(CancellationToken cancellationToken)
    {
        if (_connection is null || !_connection.InTransaction)
            return;

        if (_connection.IsProduction && !_commitEveryProductionConfirmed)
        {
            if (!await _host.ConfirmProductionCommitAsync(_connection, cancellationToken))
            {
                _commitEveryProductionDeclined = true;
                return;
            }
            _commitEveryProductionConfirmed = true;
        }

        // If the last statement left an open cursor in this transaction, close it before committing.
        if (_openCursorInTransaction)
            DisposeOpenCursor();

        var clock = Stopwatch.StartNew();
        try
        {
            await _connection.CommitAsync(retain: false, cancellationToken);
        }
        catch (CoreException ex)
        {
            clock.Stop();
            LogFailure(new ScriptLogEntry(_ordinal + 1, null, null, ScriptEntryStatus.Failed,
                ScriptEntryOutcome.None, null, null, clock.Elapsed, ex.Message, ex, null));
            _transactionOutcomeUnknown |= ex.Kind == CoreErrorKind.Connection;
            if (_transactionOutcomeUnknown || _onError == ScriptOnError.Stop)
            {
                _end = ScriptRunEnd.Stopped;
                _stopLoop = true;
            }
            return;
        }

        clock.Stop();
        ResetTransactionTracking();
        LogEntry(new ScriptLogEntry(
            _ordinal + 1, null, null,
            ScriptEntryStatus.Succeeded, ScriptEntryOutcome.Committed,
            null, null, clock.Elapsed,
            string.Format(CultureInfo.CurrentCulture, Strings.Script_CommittedAfter, _options.CommitEvery),
            null, null));
    }

    private async Task<FailureInfo?> ExecuteCommandAsync(
        ScriptStatement statement, ScriptCommand command, StatementFeed feed, Stack<StatementFeed> feeds, ScriptSource source,
        Stopwatch clock, CancellationToken cancellationToken)
    {
        switch (command)
        {
            case ScriptCommand.Commit commit:
                return await ExecuteEndTransactionAsync(statement, command, commit: true, commit.Retain, feeds, feed.Terminator, clock, cancellationToken);

            case ScriptCommand.Rollback rollback:
                return await ExecuteEndTransactionAsync(statement, command, commit: false, rollback.Retain, feeds, feed.Terminator, clock, cancellationToken);

            case ScriptCommand.SetTransaction set:
                if (set.Unsupported.Count > 0)
                    return new FailureInfo(string.Format(CultureInfo.CurrentCulture, Strings.Script_SetTransactionUnsupported, string.Join(", ", set.Unsupported)), null, null);
                if (_connection is null)
                    return new FailureInfo(Strings.Script_NoDatabase, null, null);
                if (_connection.InTransaction)
                    return new FailureInfo(Strings.Script_TransactionAlreadyOpen, null, null);

                try
                {
                    await _connection.BeginAsync(set.Isolation, cancellationToken);
                }
                catch (CoreException ex)
                {
                    return FromCoreException(statement, ex);
                }

                clock.Stop();
                _txWasOpenAtStart = false;
                _txOpenedByRunner = false;
                _txHasWork = true;
                _changesSinceCommit = 0;
                LogEntry(new ScriptLogEntry(
                    _ordinal + 1, statement, command,
                    ScriptEntryStatus.Succeeded, ScriptEntryOutcome.TransactionStarted,
                    null, null, clock.Elapsed, Strings.Script_TransactionStarted, null, null));
                return null;

            case ScriptCommand.SetAutoDdl setAuto:
                clock.Stop();
                if (_mode == ScriptMode.EachStatement)
                {
                    LogEntry(new ScriptLogEntry(
                        _ordinal + 1, statement, command,
                        ScriptEntryStatus.Noted, ScriptEntryOutcome.Command,
                        null, null, clock.Elapsed, Strings.Script_AutoDdlNoEffect, null, null));
                    return null;
                }
                _autoDdl = setAuto.On;
                LogEntry(new ScriptLogEntry(
                    _ordinal + 1, statement, command,
                    ScriptEntryStatus.Succeeded, ScriptEntryOutcome.Command,
                    null, null, clock.Elapsed, null, null, null));
                return null;

            case ScriptCommand.SetBail setBail:
                clock.Stop();
                _onError = setBail.On ? ScriptOnError.Stop : ScriptOnError.Continue;
                _skipAll = false;
                LogEntry(new ScriptLogEntry(
                    _ordinal + 1, statement, command,
                    ScriptEntryStatus.Succeeded, ScriptEntryOutcome.Command,
                    null, null, clock.Elapsed, null, null, null));
                return null;

            case ScriptCommand.SetNames setNames:
                clock.Stop();
                _charset = setNames.Charset;
                LogEntry(new ScriptLogEntry(
                    _ordinal + 1, statement, command,
                    ScriptEntryStatus.Succeeded, ScriptEntryOutcome.Command,
                    null, null, clock.Elapsed, null, null, null));
                return null;

            case ScriptCommand.SetSqlDialect dialect:
                clock.Stop();
                if (dialect.Dialect != 3)
                    return new FailureInfo(string.Format(CultureInfo.CurrentCulture, Strings.Script_DialectNotSupported, dialect.Dialect), null, null);
                LogEntry(new ScriptLogEntry(
                    _ordinal + 1, statement, command,
                    ScriptEntryStatus.Noted, ScriptEntryOutcome.Command,
                    null, null, clock.Elapsed, Strings.Script_Dialect3, null, null));
                return null;

            case ScriptCommand.SetMaxRows maxRows:
                clock.Stop();
                _maxRows = maxRows.Rows == 0 ? _options.RowsPerResult : maxRows.Rows;
                LogEntry(new ScriptLogEntry(
                    _ordinal + 1, statement, command,
                    ScriptEntryStatus.Succeeded, ScriptEntryOutcome.Command,
                    null, null, clock.Elapsed, null, null, null));
                return null;

            case ScriptCommand.Display display:
                clock.Stop();
                LogEntry(new ScriptLogEntry(
                    _ordinal + 1, statement, command,
                    ScriptEntryStatus.Noted, ScriptEntryOutcome.Command,
                    null, null, clock.Elapsed,
                    string.Format(CultureInfo.CurrentCulture, Strings.Script_DisplayCommandSkipped, display.Command),
                    null, null));
                return null;

            case ScriptCommand.Output output:
                CloseOutput();
                if (output.Path is { } destination)
                {
                    if (!Path.IsPathFullyQualified(destination) && feed.BaseDirectory is null)
                        return new FailureInfo(Strings.Script_OutputNeedsBase, null, null);
                    string path;
                    try
                    {
                        path = Path.IsPathFullyQualified(destination)
                            ? Path.GetFullPath(destination)
                            : Path.GetFullPath(destination, feed.BaseDirectory!);
                    }
                    catch (ArgumentException ex)
                    {
                        return new FailureInfo(ex.Message, null, null);
                    }
                    if (feeds.Any(f => string.Equals(f.File, path, StringComparison.OrdinalIgnoreCase)))
                        return new FailureInfo(Strings.Script_OutputIsInput, null, null);
                    try
                    {
                        _output = await _host.OpenOutputAsync(path, cancellationToken);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        return new FailureInfo(ex.Message, null, null);
                    }
                    if (_output is null)
                        return new FailureInfo(Strings.Script_OutputDeclined, null, null);
                    _outputPath = path;
                }
                LogEntry(new ScriptLogEntry(_ordinal + 1, statement, command, ScriptEntryStatus.Succeeded,
                    ScriptEntryOutcome.Command, null, null, clock.Elapsed, _outputPath, null, null));
                return null;

            case ScriptCommand.Refused refused:
                clock.Stop();
                LogEntry(new ScriptLogEntry(
                    _ordinal + 1, statement, command,
                    ScriptEntryStatus.Refused, ScriptEntryOutcome.None,
                    null, null, clock.Elapsed,
                    string.Format(CultureInfo.CurrentCulture, Strings.Script_CommandRefused, refused.Command),
                    null, null));
                return null;

            case ScriptCommand.Malformed malformed:
                clock.Stop();
                return new FailureInfo(malformed.Reason, null, null);

            case ScriptCommand.Input input:
                return await ExecuteInputAsync(statement, command, input, feed, feeds, clock, cancellationToken);

            case ScriptCommand.Connect connect:
                return await ExecuteMoveDatabaseAsync(statement, command, connect.Location, isCreate: false,
                    connect.User, connect.Password, connect.Role, pageSize: null, charset: null, defaultCharset: null,
                    feed, feeds, source, clock, cancellationToken);

            case ScriptCommand.CreateDatabase create:
                if (create.Unsupported.Count > 0)
                {
                    return new FailureInfo(
                        string.Format(CultureInfo.CurrentCulture, Strings.Script_CreateDatabaseUnsupported, string.Join(", ", create.Unsupported)),
                        null, null);
                }
                return await ExecuteMoveDatabaseAsync(statement, command, create.Location, isCreate: true,
                    create.User, create.Password, create.Role, create.PageSize, create.Charset, create.DefaultCharset,
                    feed, feeds, source, clock, cancellationToken);

            case ScriptCommand.DropDatabase:
                return await ExecuteDropDatabaseAsync(statement, command, feeds, feed.Terminator, clock, cancellationToken);

            case ScriptCommand.Exit or ScriptCommand.Quit:
                return await ExecuteExitOrQuitAsync(statement, command, isExit: command is ScriptCommand.Exit, feeds, feed.Terminator, clock, cancellationToken);

            default:
                clock.Stop();
                LogEntry(new ScriptLogEntry(
                    _ordinal + 1, statement, command,
                    ScriptEntryStatus.Noted, ScriptEntryOutcome.Command,
                    null, null, clock.Elapsed, null, null, null));
                return null;
        }
    }

    private async Task<FailureInfo?> ExecuteInputAsync(
        ScriptStatement statement, ScriptCommand command, ScriptCommand.Input input,
        StatementFeed feed, Stack<StatementFeed> feeds, Stopwatch clock, CancellationToken cancellationToken)
    {
        string full;
        if (Path.IsPathRooted(input.Path))
            full = Path.GetFullPath(input.Path);
        else if (feed.BaseDirectory is { } folder)
            full = Path.GetFullPath(Path.Combine(folder, input.Path));
        else
            return new FailureInfo(Strings.Script_InputNeedsFullPath, null, null);

        foreach (var open in feeds)
        {
            if (open.File is { } openFile && string.Equals(openFile, full, StringComparison.OrdinalIgnoreCase))
            {
                var chain = string.Join(" \u2192 ", feeds.Reverse()
                    .Select(f => f.File is { } name ? Path.GetFileName(name) : "<script>")
                    .Append(Path.GetFileName(full)));
                return new FailureInfo(string.Format(CultureInfo.CurrentCulture, Strings.Script_InputLoop, chain), null, null);
            }
        }

        if (feeds.Count >= ScriptOptions.MaxInputDepth)
            return new FailureInfo(string.Format(CultureInfo.CurrentCulture, Strings.Script_InputTooDeep, ScriptOptions.MaxInputDepth), null, null);

        TextReader reader;
        try
        {
            reader = await _host.OpenInputAsync(full, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new FailureInfo(ex.Message, null, null);
        }

        clock.Stop();
        feeds.Push(StatementFeed.OfFile(reader, full, feed.Terminator));
        LogEntry(new ScriptLogEntry(
            _ordinal + 1, statement, command,
            ScriptEntryStatus.Succeeded, ScriptEntryOutcome.Command,
            null, null, clock.Elapsed, null, null, null));
        return null;
    }

    private async Task<FailureInfo?> ExecuteMoveDatabaseAsync(
        ScriptStatement statement, ScriptCommand command, DatabaseLocation location, bool isCreate,
        string? user, string? password, string? role, int? pageSize, string? charset, string? defaultCharset,
        StatementFeed feed, Stack<StatementFeed> feeds, ScriptSource source, Stopwatch clock, CancellationToken cancellationToken)
    {
        var resolved = location.Resolve(feed.BaseDirectory);
        if (resolved is null)
            return new FailureInfo(Strings.Script_ConnectNeedsFullPath, null, null);

        if (await EndTransactionBeforeMoveAsync(statement, feeds, feed.Terminator, clock, cancellationToken) is var (ended, failure))
        {
            if (failure is not null)
                return failure;
            if (!ended)
                return null;
        }

        var wasProduction = _connection?.IsProduction == true;
        var effectiveCharset = charset ?? _charset ?? _connection?.Settings.Charset ?? "UTF8";
        IScriptConnection? next;
        try
        {
            next = isCreate
                ? await _host.CreateDatabaseAsync(
                    new ScriptCreateRequest(resolved, user, password, role, pageSize ?? 16384, defaultCharset, effectiveCharset, _connection),
                    cancellationToken)
                : await _host.ConnectAsync(
                    new ScriptConnectRequest(resolved, user, password, role, effectiveCharset, _connection),
                    cancellationToken);
        }
        catch (CoreException ex)
        {
            return FromCoreException(statement, ex);
        }

        if (next is null)
        {
            clock.Stop();
            LogEntry(new ScriptLogEntry(
                _ordinal + 1, statement, command,
                ScriptEntryStatus.Declined, ScriptEntryOutcome.None,
                null, null, clock.Elapsed,
                isCreate ? Strings.Script_CreateDeclined : Strings.Script_ConnectDeclined,
                null, null));
            _end = ScriptRunEnd.Cancelled;
            _continueAt = BuildContinueAt(feeds, statement, feed.Terminator);
            _stopLoop = true;
            return null;
        }

        _connection = next;
        _autoDdl = _mode == ScriptMode.IsqlCompatible;
        _txWasOpenAtStart = next.InTransaction;
        _txOpenedByRunner = false;
        _txHasWork = false;
        _changesSinceCommit = 0;
        _commitEveryProductionConfirmed = false;
        _commitEveryProductionDeclined = false;

        clock.Stop();
        LogEntry(new ScriptLogEntry(
            _ordinal + 1, statement, command,
            ScriptEntryStatus.Succeeded, ScriptEntryOutcome.Command,
            null, null, clock.Elapsed, null, null, null));

        if (next.IsProduction && !wasProduction)
        {
            _analysis ??= await ScriptAnalyzer.AnalyzeAsync(source, _host.OpenInputAsync, false, cancellationToken);
            if (!await _host.ConfirmProductionRunAsync(next, _analysis, cancellationToken))
            {
                _end = ScriptRunEnd.Cancelled;
                _continueAt = BuildContinueAt(feeds, statement, feed.Terminator);
                _stopLoop = true;
            }
        }

        return null;
    }

    private async Task<FailureInfo?> ExecuteDropDatabaseAsync(
        ScriptStatement statement, ScriptCommand command, Stack<StatementFeed> feeds, string terminator,
        Stopwatch clock, CancellationToken cancellationToken)
    {
        if (_connection is null)
            return new FailureInfo(Strings.Script_NoDatabase, null, null);

        if (_connection.IsProduction)
        {
            clock.Stop();
            LogEntry(new ScriptLogEntry(
                _ordinal + 1, statement, command,
                ScriptEntryStatus.Refused, ScriptEntryOutcome.None,
                null, null, clock.Elapsed, Strings.Script_DropRefusedOnProduction, null, null));
            return null;
        }

        if (await EndTransactionBeforeMoveAsync(statement, feeds, terminator, clock, cancellationToken) is var (ended, failure))
        {
            if (failure is not null)
                return failure;
            if (!ended)
                return null;
        }

        bool dropped;
        try
        {
            dropped = await _host.DropDatabaseAsync(_connection, cancellationToken);
        }
        catch (CoreException ex)
        {
            return FromCoreException(statement, ex);
        }

        clock.Stop();
        if (!dropped)
        {
            LogEntry(new ScriptLogEntry(
                _ordinal + 1, statement, command,
                ScriptEntryStatus.Declined, ScriptEntryOutcome.None,
                null, null, clock.Elapsed, Strings.Script_DropDeclined, null, null));
            _end = ScriptRunEnd.Cancelled;
            _continueAt = BuildContinueAt(feeds, statement, terminator);
            _stopLoop = true;
            return null;
        }

        _connection = null;
        ResetTransactionTracking();
        _commitEveryProductionConfirmed = false;
        _commitEveryProductionDeclined = false;
        LogEntry(new ScriptLogEntry(
            _ordinal + 1, statement, command,
            ScriptEntryStatus.Succeeded, ScriptEntryOutcome.Command,
            null, null, clock.Elapsed, null, null, null));
        return null;
    }

    private async Task<FailureInfo?> ExecuteExitOrQuitAsync(
        ScriptStatement statement, ScriptCommand command, bool isExit, Stack<StatementFeed> feeds, string terminator,
        Stopwatch clock, CancellationToken cancellationToken)
    {
        var endAction = ScriptEndAction.None;
        if (_connection is { InTransaction: true })
        {
            if (isExit)
            {
                if (_connection.IsProduction && !await _host.ConfirmProductionCommitAsync(_connection, cancellationToken))
                {
                    clock.Stop();
                    LogEntry(new ScriptLogEntry(
                        _ordinal + 1, statement, command,
                        ScriptEntryStatus.Declined, ScriptEntryOutcome.None,
                        null, null, clock.Elapsed, Strings.Script_ExitDeclined, null, null));
                    _end = ScriptRunEnd.Cancelled;
                    _continueAt = BuildContinueAt(feeds, statement, terminator);
                    _stopLoop = true;
                    return null;
                }

                try
                {
                    await _connection.CommitAsync(retain: false, cancellationToken);
                }
                catch (CoreException ex)
                {
                    return FromCoreException(statement, ex);
                }
                endAction = ScriptEndAction.Committed;
            }
            else
            {
                try
                {
                    await _connection.RollbackAsync(retain: false, cancellationToken);
                }
                catch (CoreException ex)
                {
                    return FromCoreException(statement, ex);
                }
                endAction = ScriptEndAction.RolledBack;
            }

            ResetTransactionTracking();
        }

        clock.Stop();
        _explicitEndAction = endAction;
        LogEntry(new ScriptLogEntry(
            _ordinal + 1, statement, command,
            ScriptEntryStatus.Succeeded, ScriptEntryOutcome.Command,
            null, null, clock.Elapsed, null, null, null));
        _end = ScriptRunEnd.Exited;
        _stopLoop = true;
        return null;
    }

    // Settles any open transaction before switching or dropping the database. Returns (true, null)
    // when clear to proceed, (false, null) when declined, or (false, failure) on CoreException.
    private async Task<(bool Proceed, FailureInfo? Failure)> EndTransactionBeforeMoveAsync(
        ScriptStatement statement, Stack<StatementFeed> feeds, string terminator, Stopwatch clock, CancellationToken cancellationToken)
    {
        if (_connection is not { InTransaction: true })
            return (true, null);

        if (_txOpenedByRunner && !_txHasWork)
        {
            try
            {
                await _connection.RollbackAsync(retain: false, cancellationToken);
            }
            catch (CoreException ex)
            {
                return (false, FromCoreException(statement, ex));
            }
            ResetTransactionTracking();
            return (true, null);
        }

        var choice = await _host.ChooseAtEndAsync(_connection, _failed, allowLeaveOpen: false, cancellationToken);
        switch (choice)
        {
            case EndChoice.Commit:
                if (_connection.IsProduction && !await _host.ConfirmProductionCommitAsync(_connection, cancellationToken))
                    goto Declined;
                try
                {
                    await _connection.CommitAsync(retain: false, cancellationToken);
                }
                catch (CoreException ex)
                {
                    return (false, FromCoreException(statement, ex));
                }
                ResetTransactionTracking();
                return (true, null);

            case EndChoice.Rollback:
                try
                {
                    await _connection.RollbackAsync(retain: false, cancellationToken);
                }
                catch (CoreException ex)
                {
                    return (false, FromCoreException(statement, ex));
                }
                ResetTransactionTracking();
                return (true, null);

            default:
            Declined:
                clock.Stop();
                LogEntry(new ScriptLogEntry(
                    _ordinal + 1, statement, ScriptCommands.Classify(statement.Text),
                    ScriptEntryStatus.Declined, ScriptEntryOutcome.None,
                    null, null, clock.Elapsed, Strings.Script_ProductionCommitDeclined, null, null));
                _end = ScriptRunEnd.Cancelled;
                _continueAt = BuildContinueAt(feeds, statement, terminator);
                _stopLoop = true;
                return (false, null);
        }
    }

    private async Task<FailureInfo?> ExecuteEndTransactionAsync(
        ScriptStatement statement, ScriptCommand command, bool commit, bool retain,
        Stack<StatementFeed> feeds, string terminator, Stopwatch clock, CancellationToken cancellationToken)
    {
        if (_connection is null)
            return new FailureInfo(Strings.Script_NoDatabase, null, null);

        if (!_connection.InTransaction)
        {
            var note = _mode == ScriptMode.EachStatement
                ? Strings.Script_AutoCommitNothingToEnd
                : Strings.Script_NothingToEnd;
            LogEntry(new ScriptLogEntry(
                _ordinal + 1, statement, command,
                ScriptEntryStatus.Noted, ScriptEntryOutcome.NothingToEnd,
                null, null, TimeSpan.Zero, note, null, null));
            return null;
        }

        if (commit && _connection.IsProduction && !await _host.ConfirmProductionCommitAsync(_connection, cancellationToken))
        {
            clock.Stop();
            LogEntry(new ScriptLogEntry(
                _ordinal + 1, statement, command,
                ScriptEntryStatus.Declined, ScriptEntryOutcome.None,
                null, null, clock.Elapsed, Strings.Script_ProductionCommitDeclined, null, null));
            _end = ScriptRunEnd.Cancelled;
            _continueAt = BuildContinueAt(feeds, statement, terminator);
            _stopLoop = true;
            return null;
        }

        try
        {
            if (commit)
                await _connection.CommitAsync(retain, cancellationToken);
            else
                await _connection.RollbackAsync(retain, cancellationToken);
        }
        catch (CoreException ex)
        {
            if (ex.Kind == CoreErrorKind.Connection)
            {
                _transactionOutcomeUnknown = true;
                _stopLoop = true;
            }
            return FromCoreException(statement, ex);
        }

        clock.Stop();
        ResetTransactionTracking(retain);
        LogEntry(new ScriptLogEntry(
            _ordinal + 1, statement, command,
            ScriptEntryStatus.Succeeded,
            commit ? ScriptEntryOutcome.Committed : ScriptEntryOutcome.RolledBack,
            null, null, clock.Elapsed,
            commit ? Strings.Script_Committed : Strings.Script_RolledBack,
            null, null));
        return null;
    }

    private async Task<string?> HandleFailureAsync(
        ScriptStatement statement, ScriptCommand command, FailureInfo failure,
        Stack<StatementFeed> feeds, string terminator, TimeSpan elapsed, CancellationToken cancellationToken)
    {
        var baseEntry = new ScriptLogEntry(
            _ordinal + 1, statement, command,
            ScriptEntryStatus.Failed, ScriptEntryOutcome.None,
            null, null, elapsed, failure.Message, failure.Error, failure.ErrorOffset);

        if (_onError == ScriptOnError.Stop)
        {
            LogFailure(baseEntry);
            _end = ScriptRunEnd.Stopped;
            _continueAt = BuildContinueAt(feeds, statement, terminator);
            _stopLoop = true;
            return null;
        }

        if (_onError == ScriptOnError.Continue)
        {
            LogFailure(baseEntry);
            return null;
        }

        if (_skipAll)
        {
            LogFailure(baseEntry with { Status = ScriptEntryStatus.Skipped });
            return null;
        }

        SetState(ScriptRunState.Paused);
        ErrorDecision decision;
        try
        {
            decision = await _host.DecideOnErrorAsync(baseEntry, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            SetState(ScriptRunState.Running);
            RecordCancellation(statement, feeds, terminator, elapsed);
            _stopLoop = true;
            return null;
        }
        SetState(ScriptRunState.Running);

        switch (decision)
        {
            case ErrorDecision.Retry retry:
                return retry.Text;
            case ErrorDecision.Skip:
                LogFailure(baseEntry with { Status = ScriptEntryStatus.Skipped });
                return null;
            case ErrorDecision.SkipAll:
                _skipAll = true;
                LogFailure(baseEntry with { Status = ScriptEntryStatus.Skipped });
                return null;
            case ErrorDecision.Stop:
            default:
                LogFailure(baseEntry);
                _end = ScriptRunEnd.Stopped;
                _continueAt = BuildContinueAt(feeds, statement, terminator);
                _stopLoop = true;
                return null;
        }
    }

    private async Task<ScriptEndAction> EndAsync()
    {
        if (_transactionOutcomeUnknown)
            return ScriptEndAction.Unknown;
        if (_explicitEndAction is { } explicitAction)
            return explicitAction;

        if (_connection is null || !_connection.InTransaction)
            return ScriptEndAction.None;

        if (_txWasOpenAtStart && !_txHasWork)
            return ScriptEndAction.LeftOpen;

        if (_txOpenedByRunner && !_txHasWork)
        {
            if (_openCursorInTransaction)
                DisposeOpenCursor();
            try
            {
                await _connection.RollbackAsync(retain: false, CancellationToken.None);
            }
            catch (CoreException ex)
            {
                return ReportUnknownTransaction(ex);
            }
            ResetTransactionTracking();
            return ScriptEndAction.RolledBack;
        }

        if (_options.AtEnd == ScriptAtEnd.LeaveOpen)
            return ScriptEndAction.LeftOpen;

        if (_options.AtEnd == ScriptAtEnd.CommitIfNoErrors && _failed == 0 && _end == ScriptRunEnd.Completed)
        {
            var commit = !_connection.IsProduction
                || await _host.ConfirmProductionCommitAsync(_connection, CancellationToken.None);
            if (commit)
            {
                if (_openCursorInTransaction)
                    DisposeOpenCursor();
                var clock = Stopwatch.StartNew();
                try
                {
                    await _connection.CommitAsync(retain: false, CancellationToken.None);
                    ResetTransactionTracking();
                    return ScriptEndAction.Committed;
                }
                catch (CoreException ex)
                {
                    if (ex.Kind == CoreErrorKind.Connection)
                        return ReportUnknownTransaction(ex);
                    clock.Stop();
                    LogFailure(new ScriptLogEntry(
                        _ordinal + 1, null, null,
                        ScriptEntryStatus.Failed, ScriptEntryOutcome.None,
                        null, null, clock.Elapsed, ex.Message, ex, null));
                    _end = ScriptRunEnd.Stopped;
                }
            }
        }

        var choice = await _host.ChooseAtEndAsync(_connection, _failed, allowLeaveOpen: true, CancellationToken.None);
        switch (choice)
        {
            case EndChoice.Commit:
                if (_connection.IsProduction && !await _host.ConfirmProductionCommitAsync(_connection, CancellationToken.None))
                    return ScriptEndAction.LeftOpen;
                if (_openCursorInTransaction)
                    DisposeOpenCursor();
                var clock = Stopwatch.StartNew();
                try
                {
                    await _connection.CommitAsync(retain: false, CancellationToken.None);
                    ResetTransactionTracking();
                    return ScriptEndAction.Committed;
                }
                catch (CoreException ex)
                {
                    if (ex.Kind == CoreErrorKind.Connection)
                        return ReportUnknownTransaction(ex);
                    clock.Stop();
                    LogFailure(new ScriptLogEntry(
                        _ordinal + 1, null, null,
                        ScriptEntryStatus.Failed, ScriptEntryOutcome.None,
                        null, null, clock.Elapsed, ex.Message, ex, null));
                    _end = ScriptRunEnd.Stopped;
                    return ScriptEndAction.LeftOpen;
                }

            case EndChoice.Rollback:
                if (_openCursorInTransaction)
                    DisposeOpenCursor();
                try
                {
                    await _connection.RollbackAsync(retain: false, CancellationToken.None);
                }
                catch (CoreException ex)
                {
                    return ReportUnknownTransaction(ex);
                }
                ResetTransactionTracking();
                return ScriptEndAction.RolledBack;

            case EndChoice.LeaveOpen:
            case null:
            default:
                return ScriptEndAction.LeftOpen;
        }
    }

    private ScriptEndAction ReportUnknownTransaction(CoreException ex)
    {
        _end = ScriptRunEnd.Stopped;
        LogFailure(new ScriptLogEntry(_ordinal + 1, null, null, ScriptEntryStatus.Failed,
            ScriptEntryOutcome.None, null, null, TimeSpan.Zero, ex.Message, ex, null));
        return ScriptEndAction.Unknown;
    }

    private static FailureInfo FromCoreException(ScriptStatement statement, CoreException ex)
    {
        long? errorOffset = SqlScript.ErrorPosition(ex.Message) is var (line, column)
            ? statement.Start + SqlScript.OffsetOf(statement.Text, line, column)
            : null;
        return new FailureInfo(ex.Message, ex, errorOffset);
    }

    private void RecordCancellation(
        ScriptStatement statement, Stack<StatementFeed> feeds, string terminator, TimeSpan elapsed)
    {
        LogEntry(new ScriptLogEntry(
            _ordinal + 1, statement, ScriptCommands.Classify(statement.Text),
            ScriptEntryStatus.Cancelled, ScriptEntryOutcome.None,
            null, null, elapsed, null, null, null));
        _end = ScriptRunEnd.Cancelled;
        _continueAt = BuildContinueAt(feeds, statement, terminator);
    }

    private ScriptPosition? BuildContinueAt(
        Stack<StatementFeed> feeds, ScriptStatement currentStatement, string currentTerminator)
    {
        // Stack enumerates innermost-first; ScriptPosition wants outermost-first.
        var list = feeds.ToList();
        var frames = new ScriptFrame[list.Count];
        frames[^1] = new ScriptFrame(
            currentStatement.File, currentStatement.Start, currentStatement.Line, currentStatement.Column, currentTerminator);
        for (var i = 1; i < list.Count; i++)
        {
            var outer = list[i];
            frames[list.Count - 1 - i] = new ScriptFrame(
                outer.File, outer.Position, outer.LineAtPosition, outer.ColumnAtPosition, outer.Terminator);
        }
        return new ScriptPosition(frames)
        {
            Settings = new(_mode, _autoDdl, _onError, _skipAll, _maxRows, _charset, _changesSinceCommit),
        };
    }

    private async Task FinishOutputAsync()
    {
        if (_output is IScriptOutputCheckpointSource output && _continueAt is { Frames.Count: > 0 } position &&
            position.Frames[0].File is not null && _end == ScriptRunEnd.Stopped && !_transactionOutcomeUnknown)
        {
            try
            {
                _continueAt = position with { Output = await output.CheckpointAsync(CancellationToken.None) };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogOutputFailure(ex);
            }
        }
        else if (_output is not null)
        {
            _continueAt = null;
        }

        try
        {
            CloseOutput();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogOutputFailure(ex);
        }
    }

    private void CloseOutput()
    {
        var writer = _output;
        _output = null;
        writer?.Dispose();
        _outputPath = null;
    }

    private void LogOutputFailure(Exception ex)
    {
        _end = ScriptRunEnd.Stopped;
        _stopLoop = true;
        _continueAt = null;
        var message = string.Format(CultureInfo.CurrentCulture, Strings.Script_OutputFailed, _outputPath, ex.Message);
        LogFailure(new ScriptLogEntry(_ordinal + 1, null, null, ScriptEntryStatus.Failed, ScriptEntryOutcome.None,
            null, null, TimeSpan.Zero, message, ex as CoreException, null));
    }

    private void ResetTransactionTracking(bool retain = false)
    {
        _txWasOpenAtStart = false;
        _txOpenedByRunner = false;
        _txHasWork = retain;
        _changesSinceCommit = 0;
    }

    private static ScriptLogEntry RedactCredentials(ScriptLogEntry entry)
    {
        if (entry.Statement is not { } statement)
            return entry;
        if (entry.Command is not (ScriptCommand.Connect or ScriptCommand.CreateDatabase or ScriptCommand.Malformed))
        {
            var redacted = SqlRedaction.Redact(statement.Text);
            return ReferenceEquals(redacted, statement.Text) ? entry : entry with { Statement = statement with { Text = redacted } };
        }
        var tokens = SqlLexer.Tokenize(statement.Text).Where(t => t.Kind != SqlTokenKind.Comment).ToList();
        if (!tokens.Any(t => SqlLexer.Word(statement.Text, t) == "PASSWORD"))
            return entry;
        var command = entry.Command switch
        {
            ScriptCommand.Connect connect => (ScriptCommand)(connect with { Password = null }),
            ScriptCommand.CreateDatabase create => create with { Password = null },
            _ => new ScriptCommand.Malformed(Strings.Script_CredentialsHidden, Strings.Script_CredentialsHidden),
        };
        return entry with { Command = command, Statement = statement with { Text = Strings.Script_CredentialsHidden } };
    }

    private void LogFailure(ScriptLogEntry entry)
    {
        _firstFailure ??= RedactCredentials(entry);
        LogEntry(entry);
    }

    private void LogEntry(ScriptLogEntry entry)
    {
        entry = RedactCredentials(entry);
        _ordinal++;
        _lastEntry = entry;
        switch (entry.Status)
        {
            case ScriptEntryStatus.Succeeded:
                _completed++;
                if (_keptSuccesses < _options.LogSuccessLimit)
                {
                    _log.Add(entry);
                    _keptSuccesses++;
                }
                else
                {
                    _successesNotKept++;
                }
                break;
            case ScriptEntryStatus.Noted or ScriptEntryStatus.Ignored:
                _completed++;
                _log.Add(entry);
                break;
            case ScriptEntryStatus.Failed or ScriptEntryStatus.Skipped:
                _failed++;
                _log.Add(entry);
                break;
            default:
                _log.Add(entry);
                break;
        }

        _host.OnStatement(entry);
    }

    private void RecordResult(ScriptResultSet result)
    {
        if (_options.MaxResults > 0)
        {
            if (_results.Count >= _options.MaxResults)
                _results.RemoveAt(0);
            _results.Add(result);
        }
        _host.OnResult(result);
    }

    private void MaybeReportProgress(bool force)
    {
        var now = _time.GetUtcNow();
        if (!force && now - _lastProgressAt < _options.ProgressInterval)
            return;
        _lastProgressAt = now;
        _host.OnProgress(new ScriptProgress(_completed, _failed, _progressTotal, _runClock.Elapsed, _lastFile, _lastLine) { RootBytesConsumed = _rootBytesConsumed });
    }

    private void DisposeOpenCursor()
    {
        _openCursor?.Dispose();
        _openCursor = null;
        _openCursorInTransaction = false;
        _openCursorCanStay = false;
    }
}
