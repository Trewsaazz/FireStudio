using System.Globalization;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.History;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.SqlEditor;

public sealed partial class SqlEditorViewModel
{
    internal IReadOnlyDictionary<string, ScriptRunFiles.Revision>? ExecutedInputs { get; private set; }
    private readonly Dictionary<string, SqlParameterValue> _lastParameters = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, SavedQueries.SavedQueryParameter>? _seededParameters;
    private Action<IReadOnlyDictionary<string, SqlParameterValue>>? _onParametersApplied;

    internal void SeedParameters(
        IReadOnlyList<SavedQueries.SavedQueryParameter> definitions,
        IReadOnlyDictionary<string, SqlParameterValue>? lastValues = null,
        Action<IReadOnlyDictionary<string, SqlParameterValue>>? onParametersApplied = null)
    {
        _seededParameters = definitions.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        _onParametersApplied = onParametersApplied;
        if (lastValues is not null)
        {
            foreach (var (name, value) in lastValues)
                _lastParameters[name] = value;
        }
    }
    private IReadOnlyDictionary<string, ScriptRunFiles.Revision>? _fileResumeInputs;
    private object? _fileResumeTransaction;
    private ScriptOptions? _fileResumeOptions;
    private string? _fileResumeEncoding;

    private bool CanRun() => IsConnected && !IsRunning;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunAsync()
    {
        if (IsFileRun)
        {
            await RunScriptAsync();
            return;
        }
        if (Connection is not { } connection)
            return;

        var text = Text;
        IReadOnlyList<SqlStatement> statements;
        if (SelectionLength > 0 && SelectionStart + SelectionLength <= text.Length)
        {
            statements = SqlScript.Split(text.Substring(SelectionStart, SelectionLength), SelectionStart);
        }
        else
        {
            var all = SqlScript.Split(text);
            statements = SqlScript.StatementAt(all, Math.Clamp(CaretOffset, 0, text.Length)) is { } statement ? [statement] : [];
        }

        ErrorMessage = null;
        if (statements.Count == 0)
        {
            Summary = Strings.SqlEditor_NothingToRun;
            return;
        }

        if (!ConfirmSafetyCheck(statements, out var confirmedProductionRun))
        {
            Summary = Strings.SqlEditor_NotRun;
            return;
        }

        if (!TryResolveParameters(statements, out statements))
        {
            Summary = Strings.SqlEditor_NotRun;
            return;
        }

        ClearContinueState();
        ClearScriptMarksAndFailures();

        if (!IsProduction)
            CloseQuery();
        _stop = new CancellationTokenSource();
        IsScriptRun = false;
        IsRunning = true;
        var source = new ScriptSource.Statements(statements, text, FilePath is null ? null : Path.GetDirectoryName(FilePath));
        var options = new ScriptOptions
        {
            Mode = AutoCommit ? ScriptMode.EachStatement : ScriptMode.OneTransaction,
            OnError = ScriptOnError.Stop,
            IgnoreHarmlessErrors = false,
            AtEnd = ScriptAtEnd.LeaveOpen,
            WarnDmlOnNewObjects = false,
            Isolation = Isolation,
            RowsPerResult = MaxRows,
            MaxResults = 1,
        };
        var changedSchemas = new HashSet<ActiveConnection>();
        var scriptConnection = new EditorScriptConnection(this, changedSchemas, isScriptMode: false);
        var host = new EditorScriptHost(this, _scriptDatabases, changedSchemas, options, isScriptMode: false, productionAlreadyConfirmed: confirmedProductionRun);
        var runner = new ScriptRunner(host, options, _time);
        ScriptRunOutcome outcome;

        var runTcs = new TaskCompletionSource();
        _activeRun = runTcs.Task;
        ExecutionStatsSnapshot? beforeStats = null;
        ExecutionStatsSnapshot? afterStats = null;
        var collectStats = Connection?.Session.SupportsExecutionStats == true && ExecutionConnection.SupportsExecutionStats;
        try
        {
            if (collectStats)
                beforeStats = await QueryExecutionStats.TryCaptureSnapshotAsync(ExecutionConnection, _stop.Token);
            outcome = await runner.RunAsync(scriptConnection, source, startAt: null, _stop.Token);
            if (beforeStats is not null && Connection is not null && outcome.End is not (ScriptRunEnd.Cancelled or ScriptRunEnd.Declined))
                afterStats = await QueryExecutionStats.TryCaptureSnapshotAsync(ExecutionConnection, CancellationToken.None);
        }
        finally
        {
            IsRunning = false;
            _stop.Dispose();
            _stop = null;
            _checker.Forget();
            ScheduleCheck();
            runTcs.TrySetResult();
        }

        foreach (var changed in changedSchemas)
            changed.NotifySchemaChanged();

        if (outcome.DdlCommittedOnItsOwn && changedSchemas.Count == 0)
            connection.NotifySchemaChanged();

        if (outcome.End == ScriptRunEnd.Declined)
        {
            Summary = Strings.SqlEditor_NotRun;
            return;
        }

        if (outcome.FirstFailure is { } failure)
        {
            ErrorMessage = failure.Command is ScriptCommand.Commit or ScriptCommand.Rollback
                || outcome.Total == 1
                || failure.Error is null
                ? failure.Message
                : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_StatementFailed,
                    outcome.Completed + 1, outcome.Total, failure.Message);

            if (failure.ErrorOffset is { } offset && offset >= 0 && offset <= text.Length)
                ErrorPositionFound?.Invoke(this, (int)offset);
        }

        var shown = outcome.LastRows ?? host.LastPlainResult;
        if (shown is not null)
        {
            ShowSingleResult(shown);
            if (outcome.OpenCursor is { } open && !open.IsFinished && !_isDisposed && Connection is not null && SelectedResultTab is { } tab)
            {
                _cursor = open;
                _cursorTab = tab;
                tab.HasMoreRows = true;
            }
            else
            {
                outcome.OpenCursor?.Dispose();
            }
        }
        else if (outcome.Completed > 0 && !IsSingleTransactionNote(outcome))
        {
            ShowSingleResult(null);
        }

        if (beforeStats is not null && afterStats is not null && outcome.Completed > 0)
        {
            var stats = QueryExecutionStats.ComputeDelta(beforeStats, afterStats, outcome.Elapsed);
            if (SelectedResultTab is { } activeTab)
            {
                activeTab.ExecutionStats = stats;
                activeTab.Elapsed = outcome.Elapsed;
            }
            AttachStatsTab(stats);
        }
        else if (SelectedResultTab is { } plainTab && outcome.Completed > 0)
        {
            plainTab.Elapsed = outcome.Elapsed;
        }

        if (outcome.Total == 1 && outcome.FirstFailure is null && ErrorMessage is null
            && GetSingleTransactionNote(outcome) is { } note)
        {
            Summary = note.Outcome == ScriptEntryOutcome.NothingToEnd
                ? note.Message
                : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_SummaryWithTime,
                    note.Message, FormatElapsed(outcome.Elapsed));
            return;
        }

        var summary = outcome.End is ScriptRunEnd.Cancelled
            ? outcome.Total == 1
                ? Strings.SqlEditor_Cancelled
                : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_CancelledAfter, outcome.Completed, outcome.Total)
            : outcome.Completed == 0
                ? Strings.SqlEditor_Failed
                : DescribeEditorOutcome(outcome, shown);
        Summary = string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_SummaryWithTime, summary, FormatElapsed(outcome.Elapsed));
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task ProfileAsync()
    {
        if (Connection is null)
            return;

        var text = Text;
        IReadOnlyList<SqlStatement> statements;
        if (SelectionLength > 0 && SelectionStart + SelectionLength <= text.Length)
        {
            statements = SqlScript.Split(text.Substring(SelectionStart, SelectionLength), SelectionStart);
        }
        else
        {
            var all = SqlScript.Split(text);
            statements = SqlScript.StatementAt(all, Math.Clamp(CaretOffset, 0, text.Length)) is { } statement ? [statement] : [];
        }

        ErrorMessage = null;
        if (statements.Count == 0)
        {
            Summary = Strings.SqlEditor_NothingToRun;
            return;
        }

        var single = statements[0];
        if (!ConfirmSafetyCheck([single], out _))
        {
            Summary = Strings.SqlEditor_NotRun;
            return;
        }

        if (!TryResolveParameters([single], out var resolved) || resolved.Count == 0)
        {
            Summary = Strings.SqlEditor_NotRun;
            return;
        }

        ClearContinueState();
        ClearScriptMarksAndFailures();
        CloseQuery();

        _stop = new CancellationTokenSource();
        IsScriptRun = false;
        IsRunning = true;
        var runTcs = new TaskCompletionSource();
        _activeRun = runTcs.Task;
        try
        {
            var profiled = await QueryExecutionStats.RunFirebird5ProfilerAsync(
                ExecutionConnection, resolved[0].Text, MaxRows, _stop.Token);
            ShowProfilerResult(profiled.Result.Columns.Count > 0 ? profiled.Result : null, profiled.Report);
            Summary = string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_SummaryWithTime,
                profiled.Report.Summary, FormatElapsed(profiled.Report.WallElapsed));
        }
        catch (OperationCanceledException) when (_stop?.IsCancellationRequested == true)
        {
            Summary = Strings.SqlEditor_Cancelled;
        }
        catch (CoreException ex)
        {
            ErrorMessage = ex.Message.Contains("RDB$PROFILER", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("PLG$PROF", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("Profiler plugin", StringComparison.OrdinalIgnoreCase)
                ? Strings.SqlEditor_ProfilerRequiresFb5
                : ex.Message;
            Summary = Strings.SqlEditor_Failed;
        }
        finally
        {
            IsRunning = false;
            _stop?.Dispose();
            _stop = null;
            _checker.Forget();
            ScheduleCheck();
            runTcs.TrySetResult();
        }
    }

    private bool ConfirmSafetyCheck(IReadOnlyList<SqlStatement> statements, out bool confirmedProductionRun)
    {
        var check = SqlExecutionGuard.CheckSafety(statements, IsProduction, WarnUnsafeDml);
        if (check.Kind == SqlSafetyWarningKind.None)
        {
            confirmedProductionRun = false;
            return true;
        }

        var (title, message) = check.Kind switch
        {
            SqlSafetyWarningKind.ProductionDrop => (
                Strings.SqlEditor_ProductionTitle,
                Strings.SqlEditor_ProductionDropPrompt),
            SqlSafetyWarningKind.ProductionUnguardedDml => (
                Strings.SqlEditor_ProductionTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_ProductionUnsafeDmlPrompt, check.StatementKind)),
            _ => (
                Strings.SqlEditor_UnsafeDmlTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_UnsafeDmlPrompt, check.StatementKind)),
        };

        var isProductionWarning = check.Kind is SqlSafetyWarningKind.ProductionDrop or SqlSafetyWarningKind.ProductionUnguardedDml;
        var choiceLabel = isProductionWarning && AutoCommit
            ? Strings.SqlEditor_RunAndCommitChoice
            : Strings.SqlEditor_RunUnsafeChoice;
        var approved = _dialogs.Choose(title, message, new DialogChoice(choiceLabel, DialogChoiceKind.Danger)) == 0;
        confirmedProductionRun = approved && isProductionWarning;
        return approved;
    }

    private bool TryResolveParameters(IReadOnlyList<SqlStatement> statements, out IReadOnlyList<SqlStatement> resolved)
    {
        resolved = statements;
        var names = SqlExecutionGuard.ExtractNamedParameters(statements);
        if (names.Count == 0)
            return true;

        var inputs = names
            .Select(name =>
            {
                SavedQueries.SavedQueryParameter? def = null;
                _seededParameters?.TryGetValue(name, out def);
                if (_lastParameters.TryGetValue(name, out var prev))
                    return new SqlParameterInput(name, prev.Value, prev.IsNull, def?.Description ?? "", def?.TypeHint ?? "");
                return new SqlParameterInput(name, def?.DefaultValue ?? string.Empty, false, def?.Description ?? "", def?.TypeHint ?? "");
            })
            .ToList();

        if (_dialogs.PromptSqlParameters(inputs) is not { } entered)
            return false;

        foreach (var (name, value) in entered)
            _lastParameters[name] = value;
        _onParametersApplied?.Invoke(entered);

        resolved = statements
            .Select(s => s with { Text = SqlExecutionGuard.ApplyParameters(s.Text, entered) })
            .ToList();
        return true;
    }

    // ---- Script execution (F5, Shift+F5, Continue) ----

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task RunScriptAsync()
    {
        if (RunFilePath is { } path)
        {
            try
            {
                if (!RunFileEncoding.Equals(_fileEncoding.WebName, StringComparison.OrdinalIgnoreCase))
                    _fileEncoding = ScriptFileEncoding.FromName(RunFileEncoding);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
            {
                ErrorMessage = ex.Message;
                return Task.CompletedTask;
            }
            return ExecuteScriptAsync(new ScriptSource.File(path, AnalyzeBeforeRun: true), null, BuildScriptOptions(), false, null);
        }
        if (Connection is null)
            return Task.CompletedTask;

        var text = Text;
        var baseDir = FilePath is null ? null : Path.GetDirectoryName(FilePath);
        if (SelectionLength > 0 && SelectionStart + SelectionLength <= text.Length)
        {
            var start = SelectionStart;
            var end = SelectionStart + SelectionLength;
            var source = new ScriptSource.Text(text[start..end], start, baseDir);
            return ExecuteScriptAsync(source, startAt: null, BuildScriptOptions(), isContinue: false, selectionEndOffset: end);
        }

        return ExecuteScriptAsync(new ScriptSource.Text(text, 0, baseDir), startAt: null, BuildScriptOptions(), isContinue: false, selectionEndOffset: null);
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task RunFromCaretAsync()
    {
        if (IsFileRun)
            return RunScriptAsync();
        if (Connection is null)
            return Task.CompletedTask;

        var text = Text;
        if (SqlScript.FindStartFromCaret(text, Math.Clamp(CaretOffset, 0, text.Length)) is not { } start)
        {
            ErrorMessage = null;
            Summary = Strings.SqlEditor_NothingToRun;
            return Task.CompletedTask;
        }

        var baseDir = FilePath is null ? null : Path.GetDirectoryName(FilePath);
        var source = new ScriptSource.Text(text, 0, baseDir);
        var startAt = new ScriptPosition([new ScriptFrame(null, start.Offset, start.Line, start.Column, start.Terminator)]);
        return ExecuteScriptAsync(source, startAt, BuildScriptOptions(), isContinue: false, selectionEndOffset: null);
    }

    [RelayCommand(CanExecute = nameof(CanContinue))]
    private Task ContinueAsync()
    {
        if (Connection is null || _continueAt is not { Frames.Count: > 0 } saved)
            return Task.CompletedTask;

        var text = Text;
        var baseDir = FilePath is null ? null : Path.GetDirectoryName(FilePath);
        if (RunFilePath is { } path)
        {
            if (_fileResumeOptions is null || _fileResumeInputs is null ||
                !ReferenceEquals(_fileResumeTransaction, _transaction) ||
                !string.Equals(_fileResumeEncoding, RunFileEncoding, StringComparison.OrdinalIgnoreCase))
            {
                ErrorMessage = Strings.Script_ResumeUnavailable;
                ClearContinueState();
                return Task.CompletedTask;
            }
            return ExecuteScriptAsync(new ScriptSource.File(path, AnalyzeBeforeRun: true), saved, _fileResumeOptions, true, null);
        }
        var top = saved.Frames[0];
        if (top.File is null && ReadContinueAnchor?.Invoke() is { } anchored)
        {
            top = top with
            {
                Offset = Math.Clamp(anchored.Offset, 0, text.Length),
                Line = anchored.Line,
                Column = anchored.Column,
            };
        }

        var frames = saved.Frames.ToArray();
        frames[0] = top;
        var position = new ScriptPosition(frames);

        ScriptSource source;
        int? selectionEnd = null;
        if (_continueSelectionEnd is { } end && top.Offset <= end && end <= text.Length)
        {
            var start = (int)top.Offset;
            source = new ScriptSource.Text(text[start..end], start, baseDir);
            selectionEnd = end;
        }
        else
        {
            source = new ScriptSource.Text(text, 0, baseDir);
        }

        return ExecuteScriptAsync(source, position, BuildScriptOptions(), isContinue: true, selectionEndOffset: selectionEnd);
    }

    [RelayCommand(CanExecute = nameof(IsPaused))]
    private void Retry()
    {
        if (!IsPaused || _pauseDecision is not { } decision)
            return;

        string editedText;
        if (IsPausedOnExternalFile)
        {
            editedText = PausedExternalSql;
        }
        else
        {
            editedText = ReadPausedStatementText?.Invoke() ?? FallbackReadPausedStatement();
            _offsetDelta += Text.Length - _pausedTextLength;
        }
        decision.TrySetResult(new ErrorDecision.Retry(editedText));
    }

    [RelayCommand(CanExecute = nameof(IsPaused))]
    private void Skip() => _pauseDecision?.TrySetResult(new ErrorDecision.Skip());

    [RelayCommand(CanExecute = nameof(IsPaused))]
    private void SkipAll() => _pauseDecision?.TrySetResult(new ErrorDecision.SkipAll());

    [RelayCommand(CanExecute = nameof(IsPaused))]
    private void StopPaused() => _pauseDecision?.TrySetResult(new ErrorDecision.Stop());

    private string FallbackReadPausedStatement()
    {
        var text = Text;
        var len = text.Length - _pausedPrefixLen - _pausedSuffixLen;
        if (len <= 0 || _pausedPrefixLen > text.Length)
            return string.Empty;
        return text.Substring(_pausedPrefixLen, Math.Min(len, text.Length - _pausedPrefixLen));
    }

    private async Task ExecuteScriptAsync(
        ScriptSource source,
        ScriptPosition? startAt,
        ScriptOptions options,
        bool isContinue,
        int? selectionEndOffset)
    {
        if (Connection is not { } connection)
            return;

        ErrorMessage = null;
        _offsetDelta = 0;

        if (isContinue && startAt is { Frames.Count: > 0 } resumeAt && resumeAt.Frames[0].File is null)
        {
            var resumeOffset = (int)Math.Clamp(resumeAt.Frames[0].Offset, 0, Text.Length);
            StatementMarkUpdated?.Invoke(this, new ScriptStatementMarkEventArgs(ScriptMarkAction.ClearFrom, resumeOffset));
            _scriptFailures.RemoveAll(f => f.StatementStart >= resumeOffset);
            ScriptFailuresChanged?.Invoke(this, _scriptFailures.ToList());
        }
        else
        {
            ClearScriptMarksAndFailures();
        }

        var resumeInputs = _fileResumeInputs;
        ClearContinueState();
        CloseQuery();
        ResetLogAndTabsForScriptRun();

        _stop = new CancellationTokenSource();
        IsScriptRun = true;
        IsProgressIndeterminate = true;
        ProgressValue = 0;
        ProgressText = null;
        ScriptErrorCount = 0;
        IsRunning = true;

        var changedSchemas = new HashSet<ActiveConnection>();
        var scriptConnection = new EditorScriptConnection(this, changedSchemas, isScriptMode: true);
        var host = new EditorScriptHost(this, _scriptDatabases, changedSchemas, options, isScriptMode: true);
        var runner = new ScriptRunner(host, options, _time);
        ScriptRunOutcome outcome;

        var runTcs = new TaskCompletionSource();
        _activeRun = runTcs.Task;
        var inputs = IsFileRun ? new ScriptRunFiles() : null;
        host.Inputs = inputs;
        try
        {
            using (inputs)
            {
                if (isContinue && inputs is not null && resumeInputs is { } expected)
                    await inputs.ValidateAsync(expected, _stop.Token);
                outcome = await runner.RunAsync(scriptConnection, source, startAt, _stop.Token);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            ErrorMessage = ex.Message;
            return;
        }
        finally
        {
            host.FlushLog();
            IsPaused = false;
            IsScriptRun = false;
            IsRunning = false;
            ProgressText = null;
            _stop.Dispose();
            _stop = null;
            _checker.Forget();
            ScheduleCheck();
            runTcs.TrySetResult();
        }

        LogSuccessesNotKept = outcome.SuccessesNotKept;
        ExecutedInputs = inputs?.Revisions;

        foreach (var changed in changedSchemas)
            changed.NotifySchemaChanged();

        if (outcome.DdlCommittedOnItsOwn && changedSchemas.Count == 0)
            connection.NotifySchemaChanged();

        if (outcome.EndAction == ScriptEndAction.LeftOpen && IsInTransaction && _transaction is { } openTx)
        {
            SetAutoCommit(false);
            Isolation = openTx.Isolation;
        }

        if (outcome.End == ScriptRunEnd.Declined)
        {
            Summary = Strings.SqlEditor_NotRun;
            OnPropertyChanged(nameof(ShowsResultsPlaceholder));
            return;
        }

        if (outcome.Completed + outcome.Failed == 0 && outcome.End == ScriptRunEnd.Completed)
        {
            Summary = Strings.SqlEditor_NothingToRun;
            OnPropertyChanged(nameof(ShowsResultsPlaceholder));
            return;
        }

        if (outcome.OpenCursor is { } open && !open.IsFinished && !_isDisposed && Connection is not null && host.LastResultTab is { } lastTab)
        {
            _cursor = open;
            _cursorTab = lastTab;
            lastTab.HasMoreRows = true;
        }
        else
        {
            outcome.OpenCursor?.Dispose();
        }

        if ((!IsFileRun || (outcome.End == ScriptRunEnd.Stopped &&
            outcome.EndAction != ScriptEndAction.RolledBack && outcome.FirstFailure?.Command is ScriptCommand.Sql)) &&
            outcome.End is (ScriptRunEnd.Stopped or ScriptRunEnd.Cancelled) && outcome.ContinueAt is { Frames.Count: > 0 } nextPos)
        {
            var top = nextPos.Frames[0];
            if (top.File is null)
            {
                var adjustedOffset = Math.Clamp(top.Offset + _offsetDelta, 0, Text.Length);
                var (line, col) = LineColumnAt(Text, (int)adjustedOffset);
                top = top with { Offset = adjustedOffset, Line = line, Column = col };
                var frames = nextPos.Frames.ToArray();
                frames[0] = top;
                _continueAt = new ScriptPosition(frames);
                ContinueAnchorChanged?.Invoke(this, (int)adjustedOffset);
            }
            else
            {
                _continueAt = nextPos;
                _fileResumeInputs = inputs?.Revisions;
                _fileResumeTransaction = _transaction;
                _fileResumeOptions = options;
                _fileResumeEncoding = RunFileEncoding;
            }
            _continueSelectionEnd = selectionEndOffset is { } selEnd ? Math.Clamp(selEnd + _offsetDelta, 0, Text.Length) : null;
            OnPropertyChanged(nameof(CanContinue));
            ContinueCommand.NotifyCanExecuteChanged();
        }

        if (outcome.FirstFailure is { } failure)
        {
            ErrorMessage = failure.Message;
            if (failure.ErrorOffset is { } errOffset)
            {
                var adjusted = Math.Clamp((int)errOffset + _offsetDelta, 0, Text.Length);
                ErrorPositionFound?.Invoke(this, adjusted);
            }
        }

        // Record one summary history entry for the script run itself (failures were recorded individually).
        if (outcome.Completed + outcome.Failed > 0)
        {
            var historyOutcome = outcome.End == ScriptRunEnd.Cancelled ? QueryOutcome.Cancelled
                : outcome.Failed > 0 ? QueryOutcome.Failed
                : QueryOutcome.Executed;
            var preview = ExtractScriptHistorySql(source, startAt);
            Record(preview, outcome.Elapsed, historyOutcome, outcome.Completed, outcome.FirstFailure?.Message);
        }

        // Auto-select the last result tab if all succeeded and the user didn't pick another tab mid-run.
        if (!_userPickedOutputTab)
        {
            if (outcome.Failed == 0 && host.LastResultOutputTab is { } resultOutput)
                SelectOutputTab(resultOutput);
            else
                SelectOutputTab(_logTab);
        }

        Summary = BuildScriptSummary(outcome);
        if (IsFileRun && outcome.End == ScriptRunEnd.Stopped && !CanContinue)
            Summary += " " + Strings.Script_FreshRunRequired;
        OnPropertyChanged(nameof(ShowsResultsPlaceholder));
        ScriptAttentionRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ResetLogAndTabsForScriptRun()
    {
        _userPickedOutputTab = false;
        _allLogRows.Clear();
        _pendingLogRows.Clear();
        FilteredLogRows.Clear();
        LogCount = 0;
        LogErrorCount = 0;
        LogSkippedCount = 0;
        LogSuccessesNotKept = 0;
        _logTab.UpdateCounts(0, 0);

        ResetOutputTabs();
        OutputTabs.Add(_logTab);
        SelectOutputTab(_logTab);
    }

    private void ClearScriptMarksAndFailures()
    {
        _scriptFailures.Clear();
        ScriptFailuresChanged?.Invoke(this, []);
        StatementMarkUpdated?.Invoke(this, new ScriptStatementMarkEventArgs(ScriptMarkAction.ClearAll));
    }

    private void ClearContinueState()
    {
        if (_continueAt is null && _continueSelectionEnd is null)
            return;
        _continueAt = null;
        _continueSelectionEnd = null;
        _fileResumeInputs = null;
        _fileResumeTransaction = null;
        _fileResumeOptions = null;
        _fileResumeEncoding = null;
        ContinueAnchorChanged?.Invoke(this, null);
        OnPropertyChanged(nameof(CanContinue));
        ContinueCommand.NotifyCanExecuteChanged();
    }

    private static string ExtractScriptHistorySql(ScriptSource source, ScriptPosition? startAt)
    {
        var raw = source switch
        {
            ScriptSource.Text text => startAt is { Frames.Count: > 0 } pos && pos.Frames[0].File is null
                ? text.Value[Math.Clamp((int)(pos.Frames[0].Offset - text.Offset), 0, text.Value.Length)..]
                : text.Value,
            ScriptSource.File file => file.Path,
            _ => string.Empty,
        };
        var trimmed = raw.Trim();
        return trimmed.Length <= 2000 ? trimmed : trimmed[..2000] + "…";
    }

    private static string BuildScriptSummary(ScriptRunOutcome outcome)
    {
        string body;
        if (outcome.End == ScriptRunEnd.Cancelled)
        {
            body = outcome.Total > 0
                ? string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_CancelledAfter, outcome.Completed, outcome.Total)
                : Strings.SqlEditor_Cancelled;
        }
        else if (outcome.End == ScriptRunEnd.Exited)
        {
            body = string.Format(CultureInfo.CurrentCulture, Strings.Script_SummaryExited, outcome.Completed);
        }
        else if (outcome.Failed > 0)
        {
            body = outcome.Failed == 1
                ? string.Format(CultureInfo.CurrentCulture, Strings.Script_SummaryWithOneError, outcome.Completed)
                : string.Format(CultureInfo.CurrentCulture, Strings.Script_SummaryWithErrors, outcome.Completed, outcome.Failed);
        }
        else
        {
            body = outcome.Completed == 1
                ? Strings.Script_SummaryOneCompleted
                : string.Format(CultureInfo.CurrentCulture, Strings.Script_SummaryCompleted, outcome.Completed);
        }

        var endNote = outcome.EndAction switch
        {
            ScriptEndAction.Committed => Strings.Script_Committed.ToLower(CultureInfo.CurrentCulture),
            ScriptEndAction.RolledBack => Strings.Script_RolledBack.ToLower(CultureInfo.CurrentCulture),
            ScriptEndAction.LeftOpen => Strings.Script_LeftOpenNote,
            ScriptEndAction.Unknown => Strings.Script_TransactionUnknown,
            _ => null,
        };
        if (endNote is not null)
            body = string.Format(CultureInfo.CurrentCulture, Strings.Script_SummaryEndSuffix, body, endNote);

        return string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_SummaryWithTime, body, FormatElapsed(outcome.Elapsed));
    }

    private static (int Line, int Column) LineColumnAt(string text, int offset)
    {
        var line = 1;
        var column = 1;
        for (var i = 0; i < offset && i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                column = 1;
            }
            else if (text[i] != '\r')
            {
                column++;
            }
        }
        return (line, column);
    }

    private static string DescribeEditorOutcome(ScriptRunOutcome outcome, QueryResultData? single)
    {
        if (outcome.Total == 1 && outcome.LastEntry is { Outcome: ScriptEntryOutcome.Affected, Count: { } count })
            return count == 1
                ? Strings.SqlEditor_OneRowAffected
                : string.Format(CultureInfo.CurrentCulture, Strings.SqlEditor_RowsAffected, count);
        if (outcome.Total == 1 && outcome.LastEntry is { Command: ScriptCommand.Sql, Outcome: ScriptEntryOutcome.Executed })
            return Strings.SqlEditor_Executed;
        return Describe(outcome.Completed, outcome.Total == 1 ? single : null);
    }

    private static bool IsSingleTransactionNote(ScriptRunOutcome outcome) =>
        outcome.Total == 1 && GetSingleTransactionNote(outcome) is not null;

    private static ScriptLogEntry? GetSingleTransactionNote(ScriptRunOutcome outcome) =>
        outcome.LastEntry is { Status: ScriptEntryStatus.Noted, Outcome: ScriptEntryOutcome.NothingToEnd }
            or { Status: ScriptEntryStatus.Succeeded, Outcome: ScriptEntryOutcome.Committed or ScriptEntryOutcome.RolledBack or ScriptEntryOutcome.TransactionStarted }
            ? outcome.LastEntry
            : null;

    private sealed class EditorScriptConnection(
        SqlEditorViewModel owner,
        HashSet<ActiveConnection> changedSchemas,
        bool isScriptMode) : IScriptConnection
    {
        public string DatabaseName => owner.DatabaseName;

        public bool IsProduction => owner.IsProduction;

        public ConnectionSettings Settings => owner.Connection!.Session.Settings;

        public bool InTransaction => owner.IsInTransaction;

        public TransactionIsolation? TransactionIsolation => owner._transaction?.Isolation;

        public async Task<IQueryCursor> RunAsync(string sql, int maxRows, CancellationToken cancellationToken)
        {
            var cursor = await owner.ExecutionConnection.OpenQueryAsync(sql, maxRows, cancellationToken);
            if (cursor.First.StatementType == ResultStatementType.Ddl && owner.Connection is { } connection)
                changedSchemas.Add(connection);
            return cursor;
        }

        public async Task BeginAsync(TransactionIsolation isolation, CancellationToken cancellationToken)
        {
            if (!isScriptMode)
            {
                owner.Isolation = isolation;
                owner.SetAutoCommit(false);
            }
            await owner.BeginTransactionAsync(isolation, cancellationToken);
        }

        public async Task<IQueryCursor> RunInTransactionAsync(
            string sql, int maxRows, bool ddlInOwnTransaction, CancellationToken cancellationToken)
        {
            var transaction = owner._transaction
                ?? throw new InvalidOperationException("The script transaction has not been started.");
            var cursor = await transaction.OpenQueryAsync(sql, maxRows, ddlInOwnTransaction, cancellationToken);
            var isDdl = cursor.First.StatementType == ResultStatementType.Ddl;
            var committedOnItsOwn = ddlInOwnTransaction && isDdl;
            if (committedOnItsOwn && owner.Connection is { } connection)
                changedSchemas.Add(connection);
            else
                owner._transactionHadDdl |= isDdl;

            if (!committedOnItsOwn)
                owner._transactionStatements++;
            owner.TransactionChanged();
            return cursor;
        }

        public async Task CommitAsync(bool retain, CancellationToken cancellationToken) =>
            _ = await owner.EndTransactionAsync(commit: true, retain, confirm: false);

        public async Task RollbackAsync(bool retain, CancellationToken cancellationToken) =>
            _ = await owner.EndTransactionAsync(commit: false, retain, confirm: false);
    }

    private sealed class EditorScriptHost(
        SqlEditorViewModel owner,
        IScriptDatabases? databases,
        HashSet<ActiveConnection> changedSchemas,
        ScriptOptions options,
        bool isScriptMode,
        bool productionAlreadyConfirmed = false) : IScriptHost
    {
        private readonly List<ResultOutputTab> _resultTabs = [];
        private int _queryCounter;
        private int _totalStatements;
        private int _errorsSoFar;
        private int _shownSuccesses;

        public QueryResultData? LastPlainResult { get; private set; }

        public ScriptResultTab? LastResultTab => _resultTabs.Count > 0 ? _resultTabs[^1].Result : null;

        public ResultOutputTab? LastResultOutputTab => _resultTabs.Count > 0 ? _resultTabs[^1] : null;

        public Task<bool> ConfirmProductionRunAsync(
            IScriptConnection connection, ScriptAnalysis analysis, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _totalStatements = analysis.Counts.Statements;

            if (!isScriptMode)
            {
                var confirm = productionAlreadyConfirmed || !owner.AutoCommit || analysis.Counts.ChangingData == 0
                    || owner.ConfirmProduction(Strings.SqlEditor_ProductionRunPrompt, Strings.SqlEditor_RunAndCommitChoice);
                if (confirm)
                    owner.CloseQuery();
                return Task.FromResult(confirm);
            }

            var message = string.Format(CultureInfo.CurrentCulture, Strings.Script_ProductionRunPrompt,
                connection.DatabaseName, ScriptSummaryFormatter.FormatCounts(analysis.Counts));
            var approved = owner._dialogs.Choose(Strings.SqlEditor_ProductionTitle, message,
                new DialogChoice(Strings.Script_RunOnProductionChoice, DialogChoiceKind.Danger)) == 0;
            if (approved)
                owner.CloseQuery();
            return Task.FromResult(approved);
        }

        public Task<bool> ConfirmProductionCommitAsync(IScriptConnection connection, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(owner.ConfirmProduction(
                Strings.SqlEditor_ProductionCommitPrompt, Strings.SqlEditor_CommitChoice));
        }

        public Task<OneTransactionChoice> ConfirmOneTransactionAsync(
            IReadOnlyList<DmlOnNewObject> risks, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!isScriptMode)
                return Task.FromResult(OneTransactionChoice.RunAnyway);

            const int MaxShown = 5;
            var lines = risks.Take(MaxShown)
                .Select(r => string.Format(CultureInfo.CurrentCulture, Strings.Script_OneTransactionItem,
                    r.ObjectName, r.CreatedAtLine, r.UsedAtLine))
                .ToList();
            if (risks.Count > MaxShown)
                lines.Add(string.Format(CultureInfo.CurrentCulture, Strings.Script_OneTransactionMore, risks.Count - MaxShown));

            var message = string.Format(CultureInfo.CurrentCulture, Strings.Script_OneTransactionPrompt,
                string.Join(Environment.NewLine, lines));
            var choice = owner._dialogs.Choose(
                Strings.Script_OneTransactionTitle,
                message,
                new DialogChoice(Strings.Script_UseIsqlModeChoice, DialogChoiceKind.Primary),
                new DialogChoice(Strings.Script_RunAnywayChoice));

            return Task.FromResult(choice switch
            {
                0 => OneTransactionChoice.UseIsqlCompatible,
                1 => OneTransactionChoice.RunAnyway,
                _ => OneTransactionChoice.Cancel,
            });
        }

        public async Task<ErrorDecision> DecideOnErrorAsync(ScriptLogEntry failure, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!isScriptMode)
                return new ErrorDecision.Stop();

            FlushLog();
            var tcs = new TaskCompletionSource<ErrorDecision>();
            owner._pauseDecision = tcs;

            var location = ScriptSummaryFormatter.FormatLocation(failure.Statement);
            owner.PausedErrorHeader = string.IsNullOrEmpty(location)
                ? string.Format(CultureInfo.CurrentCulture, Strings.Script_PausedHeader, failure.Ordinal)
                : string.Format(CultureInfo.CurrentCulture, Strings.Script_PausedHeaderAt, failure.Ordinal, location);
            owner.PausedErrorDetail = failure.Message;
            owner.IsPausedOnExternalFile = failure.Statement?.File is not null;
            owner.PausedExternalSql = failure.Statement?.Text ?? string.Empty;
            owner.IsPaused = true;
            owner.ProgressText = ScriptSummaryFormatter.FormatProgress(failure.Ordinal, _totalStatements > 0 ? _totalStatements : null,
                TimeSpan.Zero, _errorsSoFar + 1, paused: true);

            if (failure.Statement is { File: null } stmt)
            {
                var adjStart = Math.Clamp((int)stmt.Start + owner._offsetDelta, 0, owner.Text.Length);
                var adjLen = Math.Min(stmt.Text.Length, owner.Text.Length - adjStart);
                owner._pausedTextLength = owner.Text.Length;
                owner._pausedPrefixLen = adjStart;
                owner._pausedSuffixLen = Math.Max(0, owner.Text.Length - (adjStart + adjLen));
                owner.PauseEditChanged?.Invoke(owner, new PauseEditRange(adjStart, adjLen));

                var focusAt = failure.ErrorOffset is { } errOff
                    ? Math.Clamp((int)errOff + owner._offsetDelta, 0, owner.Text.Length)
                    : adjStart;
                owner.ErrorPositionFound?.Invoke(owner, focusAt);
            }

            owner.ScriptAttentionRequested?.Invoke(owner, EventArgs.Empty);

            using var registration = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            try
            {
                return await tcs.Task;
            }
            finally
            {
                owner._pauseDecision = null;
                owner.PauseEditChanged?.Invoke(owner, null);
                owner.IsPaused = false;
                owner.PausedErrorHeader = null;
                owner.PausedErrorDetail = null;
                owner.IsPausedOnExternalFile = false;
            }
        }

        public Task<EndChoice?> ChooseAtEndAsync(
            IScriptConnection connection, int failures, bool allowLeaveOpen, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!allowLeaveOpen)
            {
                var moveChoice = owner._dialogs.Choose(
                    Strings.SqlEditor_OpenTransactionTitle,
                    Strings.Script_EndBeforeMovePrompt,
                    new DialogChoice(Strings.SqlEditor_CommitChoice, DialogChoiceKind.Primary),
                    new DialogChoice(Strings.SqlEditor_RollbackChoice));
                return Task.FromResult<EndChoice?>(moveChoice switch
                {
                    0 => EndChoice.Commit,
                    1 => EndChoice.Rollback,
                    _ => null,
                });
            }

            if (!isScriptMode)
                return Task.FromResult<EndChoice?>(EndChoice.LeaveOpen);

            var prompt = failures switch
            {
                0 => string.Format(CultureInfo.CurrentCulture, Strings.Script_EndRunPrompt, connection.DatabaseName),
                1 => string.Format(CultureInfo.CurrentCulture, Strings.Script_EndRunOneFailurePrompt, connection.DatabaseName),
                _ => string.Format(CultureInfo.CurrentCulture, Strings.Script_EndRunFailuresPrompt, connection.DatabaseName, failures),
            };
            var commitKind = connection.IsProduction ? DialogChoiceKind.Danger
                : failures == 0 ? DialogChoiceKind.Primary
                : DialogChoiceKind.Normal;
            var rollbackKind = failures > 0 ? DialogChoiceKind.Primary : DialogChoiceKind.Normal;

            var choice = owner._dialogs.Choose(
                Strings.Script_EndRunTitle,
                prompt,
                new DialogChoice(Strings.SqlEditor_CommitChoice, commitKind),
                new DialogChoice(Strings.SqlEditor_RollbackChoice, rollbackKind),
                new DialogChoice(Strings.Script_LeaveOpenChoice));

            return Task.FromResult<EndChoice?>(choice switch
            {
                0 => EndChoice.Commit,
                1 => EndChoice.Rollback,
                _ => EndChoice.LeaveOpen,
            });
        }

        public async Task<IScriptConnection?> ConnectAsync(ScriptConnectRequest request, CancellationToken cancellationToken)
        {
            if (databases is null)
                throw NotAvailableHere();
            if (await databases.ConnectAsync(request, cancellationToken) is not { } database)
                return null;
            owner.MoveTo(database.Connection, database.Name);
            return new EditorScriptConnection(owner, changedSchemas, isScriptMode);
        }

        public async Task<IScriptConnection?> CreateDatabaseAsync(ScriptCreateRequest request, CancellationToken cancellationToken)
        {
            if (databases is null)
                throw NotAvailableHere();
            if (await databases.CreateAsync(request, cancellationToken) is not { } database)
                return null;
            owner.MoveTo(database.Connection, database.Name);
            return new EditorScriptConnection(owner, changedSchemas, isScriptMode);
        }

        public Task<bool> DropDatabaseAsync(IScriptConnection connection, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (databases is null)
                throw NotAvailableHere();
            return databases.DropAsync(owner.Connection!, owner.DatabaseName, cancellationToken);
        }

        public Task<TextWriter?> OpenOutputAsync(string fullPath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mode = FileMode.CreateNew;
            if (File.Exists(fullPath))
            {
                if (!owner._dialogs.Confirm(Strings.Script_RunFile,
                    string.Format(CultureInfo.CurrentCulture, Strings.Script_ReplaceOutput, fullPath)))
                    return Task.FromResult<TextWriter?>(null);
                mode = FileMode.Truncate;
            }
            return Task.FromResult<TextWriter?>(new ScriptOutputFile(
                new FileStream(fullPath, mode, FileAccess.ReadWrite, FileShare.Read, 65536, FileOptions.Asynchronous), fullPath));
        }

        public Task<TextWriter> ResumeOutputAsync(ScriptOutputCheckpoint checkpoint, CancellationToken cancellationToken) =>
            ScriptOutputFile.ResumeAsync(checkpoint, cancellationToken);

        internal ScriptRunFiles? Inputs { get; set; }
        public Task<TextReader> OpenInputAsync(string fullPath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var selected = string.Equals(fullPath, owner.RunFilePath, StringComparison.OrdinalIgnoreCase)
                ? owner._fileEncoding : null;
            return Inputs?.OpenAsync(fullPath, selected, cancellationToken)
                ?? Task.Run<TextReader>(() => ScriptFileEncoding.Open(fullPath, cancellationToken, selected), cancellationToken);
        }

        public void OnStatementStarting(int ordinal, ScriptStatement statement)
        {
            if (!isScriptMode)
                return;

            if (statement.File is null)
            {
                var adjStart = Math.Clamp((int)statement.Start + owner._offsetDelta, 0, owner.Text.Length);
                owner.StatementMarkUpdated?.Invoke(owner, new ScriptStatementMarkEventArgs(
                    ScriptMarkAction.Mark, adjStart, StatementMarkKind.Running));
            }

            if (owner.ProgressText is null)
            {
                owner.ProgressText = ScriptSummaryFormatter.FormatProgress(
                    ordinal, _totalStatements > 0 ? _totalStatements : null, TimeSpan.Zero, _errorsSoFar, owner.IsPaused);
            }
        }

        public void OnStatement(ScriptLogEntry entry)
        {
            if (!isScriptMode)
            {
                if (entry.Statement is not { } statement)
                    return;

                var outcome = entry.Status switch
                {
                    ScriptEntryStatus.Cancelled => QueryOutcome.Cancelled,
                    ScriptEntryStatus.Failed when entry.Error is not null => QueryOutcome.Failed,
                    ScriptEntryStatus.Succeeded when entry.Outcome == ScriptEntryOutcome.Rows => QueryOutcome.Rows,
                    ScriptEntryStatus.Succeeded when entry.Outcome == ScriptEntryOutcome.Affected => QueryOutcome.Affected,
                    ScriptEntryStatus.Succeeded when entry.Outcome is ScriptEntryOutcome.Executed
                        or ScriptEntryOutcome.Committed or ScriptEntryOutcome.RolledBack
                        or ScriptEntryOutcome.TransactionStarted or ScriptEntryOutcome.Command => QueryOutcome.Executed,
                    _ => (QueryOutcome?)null,
                };
                if (outcome is { } value)
                    owner.Record(statement.Text, entry.Elapsed, value, entry.Count,
                        value == QueryOutcome.Failed ? entry.Message : null);
                return;
            }

            int? editorOffset = null;
            if (entry.Statement is { File: null } stmt)
            {
                var adjStart = Math.Clamp((int)stmt.Start + owner._offsetDelta, 0, owner.Text.Length);
                editorOffset = entry.ErrorOffset is { } errOff
                    ? Math.Clamp((int)errOff + owner._offsetDelta, 0, owner.Text.Length)
                    : adjStart;

                var markKind = entry.Status switch
                {
                    ScriptEntryStatus.Failed => StatementMarkKind.Failed,
                    ScriptEntryStatus.Skipped or ScriptEntryStatus.Ignored or ScriptEntryStatus.Refused => StatementMarkKind.Skipped,
                    ScriptEntryStatus.Cancelled => (StatementMarkKind?)null,
                    _ => StatementMarkKind.Succeeded,
                };
                if (markKind is { } kind)
                {
                    owner.StatementMarkUpdated?.Invoke(owner, new ScriptStatementMarkEventArgs(
                        ScriptMarkAction.Mark, adjStart, kind, entry.Message));
                }

                if (entry.Status is ScriptEntryStatus.Failed or ScriptEntryStatus.Skipped)
                {
                    var problem = BuildScriptFailureProblem(stmt, adjStart, editorOffset.Value, entry.Message ?? string.Empty);
                    owner._scriptFailures.Add(problem);
                    owner.ScriptFailuresChanged?.Invoke(owner, owner._scriptFailures.ToList());
                }
            }

            if (entry.Status is ScriptEntryStatus.Failed or ScriptEntryStatus.Skipped)
            {
                _errorsSoFar++;
                if (entry.Statement is { } failedStmt)
                    owner.Record(failedStmt.Text, entry.Elapsed, QueryOutcome.Failed, null, entry.Message);
            }

            if (entry.Status == ScriptEntryStatus.Succeeded && ++_shownSuccesses > options.LogSuccessLimit)
                return;
            owner._pendingLogRows.Add(new ScriptLogRow(entry, editorOffset));
            if (entry.Status is ScriptEntryStatus.Failed or ScriptEntryStatus.Skipped or ScriptEntryStatus.Cancelled
                || owner._pendingLogRows.Count >= 200)
            {
                FlushLog();
            }
        }

        public void OnResult(ScriptResultSet result)
        {
            if (!isScriptMode)
            {
                LastPlainResult = result.Data;
                return;
            }

            _queryCounter++;
            var header = _queryCounter == 1
                ? Strings.SqlEditor_Results
                : string.Format(CultureInfo.CurrentCulture, Strings.Script_ResultsTabNumbered, _queryCounter);
            if (_resultTabs.Count == 1 && _resultTabs[0].Result.QueryNumber == 1)
                _resultTabs[0].Result.Header = string.Format(CultureInfo.CurrentCulture, Strings.Script_ResultsTabNumbered, 1);

            var tip = string.Format(CultureInfo.CurrentCulture, Strings.Script_ResultsTabTip,
                result.Statement.Line, ScriptSummaryFormatter.FormatOneLine(result.Statement.Text, 120));
            var tab = new ScriptResultTab(_queryCounter, header, tip, result.Data);
            var outputTab = new ResultOutputTab(tab);

            if (options.MaxResults > 0 && _resultTabs.Count >= options.MaxResults)
            {
                var oldest = _resultTabs[0];
                _resultTabs.RemoveAt(0);
                owner.OutputTabs.Remove(oldest);
            }

            _resultTabs.Add(outputTab);
            var logIndex = owner.OutputTabs.IndexOf(owner._logTab);
            if (logIndex >= 0)
                owner.OutputTabs.Insert(logIndex, outputTab);
            else
                owner.OutputTabs.Add(outputTab);
        }

        public void OnProgress(ScriptProgress progress)
        {
            if (!isScriptMode)
                return;

            if (progress.Total is { } total && total > 0)
            {
                _totalStatements = total;
                owner.IsProgressIndeterminate = false;
                owner.ProgressValue = Math.Clamp((progress.Done + progress.Failed) / (double)total, 0, 1);
            }
            else
            {
                owner.IsProgressIndeterminate = true;
                owner.ProgressValue = 0;
            }

            owner.ScriptErrorCount = progress.Failed;
            owner.ProgressText = ScriptSummaryFormatter.FormatProgress(progress, owner.IsPaused);
            if (owner.IsFileRun && progress.RootBytesConsumed is { } bytes && owner.RunFileSize > 0)
            {
                owner.IsProgressIndeterminate = false;
                owner.ProgressValue = Math.Clamp((double)bytes / owner.RunFileSize, 0, 1);
                owner.ProgressText += string.Format(CultureInfo.CurrentCulture, Strings.Script_FileProgress, bytes, owner.RunFileSize);
            }
            FlushLog();
        }

        public void FlushLog()
        {
            if (owner._pendingLogRows.Count == 0)
                return;

            var filter = owner.LogFilter;
            var added = 0;
            var errors = 0;
            var skipped = 0;

            foreach (var row in owner._pendingLogRows)
            {
                owner._allLogRows.Add(row);
                added++;
                if (row.Status is ScriptEntryStatus.Failed or ScriptEntryStatus.Skipped)
                    errors++;
                if (row.Status is ScriptEntryStatus.Skipped or ScriptEntryStatus.Ignored)
                    skipped++;
                if (row.Matches(filter))
                    owner.FilteredLogRows.Add(row);
            }
            owner._pendingLogRows.Clear();

            owner.LogCount += added;
            owner.LogErrorCount += errors;
            owner.LogSkippedCount += skipped;
            owner._logTab.UpdateCounts(owner.LogCount, owner.LogErrorCount);
        }

        private static SqlCheckProblem BuildScriptFailureProblem(
            ScriptStatement stmt, int adjStart, int adjErrorOffset, string message)
        {
            var tokens = SqlLexer.Tokenize(stmt.Text).Where(t => t.Kind != SqlTokenKind.Comment).ToList();
            var relError = Math.Clamp(adjErrorOffset - adjStart, 0, stmt.Text.Length);
            var token = tokens.FirstOrDefault(t => t.Start <= relError && relError < t.End);
            if (token.Length == 0)
                token = tokens.FirstOrDefault(t => t.Start >= relError);
            if (token.Length == 0 && tokens.Count > 0)
                token = tokens[0];

            var start = adjStart + (token.Length > 0 ? token.Start : 0);
            var length = Math.Max(1, token.Length > 0 ? token.Length : stmt.Text.Length);
            var stmtEnd = adjStart + stmt.Text.Length;
            return new SqlCheckProblem(start, length, adjStart, stmtEnd, SqlProblemKind.Other, SqlChecker.CleanMessage(message));
        }

        private static CoreException NotAvailableHere() =>
            new(Strings.Script_NotAvailableHere, CoreErrorKind.InvalidArgument);
    }
}
