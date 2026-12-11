using System.IO;
using FireStudio.App.Features.Scripts;

namespace FireStudio.App.Tests.Features.Scripts;

// Scriptable IScriptHost for runner unit tests: returns configured answers and records every
// question asked, database move, opened file and event callback.
internal sealed class FakeScriptHost : IScriptHost
{
    public bool ProductionRunAnswer { get; set; } = true;
    public Func<IScriptConnection, ScriptAnalysis, bool>? ProductionRunHandler { get; set; }
    public List<(IScriptConnection Connection, ScriptAnalysis Analysis)> ProductionRunCalls { get; } = [];

    public bool ProductionCommitAnswer { get; set; } = true;
    public Func<IScriptConnection, bool>? ProductionCommitHandler { get; set; }
    public List<IScriptConnection> ProductionCommitCalls { get; } = [];

    public OneTransactionChoice OneTransactionAnswer { get; set; } = OneTransactionChoice.RunAnyway;
    public Func<IReadOnlyList<DmlOnNewObject>, OneTransactionChoice>? OneTransactionHandler { get; set; }
    public List<IReadOnlyList<DmlOnNewObject>> OneTransactionCalls { get; } = [];

    public Queue<ErrorDecision> ErrorDecisions { get; } = new();
    public ErrorDecision DefaultErrorDecision { get; set; } = new ErrorDecision.Stop();
    public Func<ScriptLogEntry, CancellationToken, Task<ErrorDecision>>? ErrorDecisionAsyncHandler { get; set; }
    public List<ScriptLogEntry> ErrorQuestions { get; } = [];

    public Queue<EndChoice?> EndChoices { get; } = new();
    public EndChoice? DefaultEndChoice { get; set; }
    public Func<IScriptConnection, int, bool, EndChoice?>? EndChoiceHandler { get; set; }
    public List<(IScriptConnection Connection, int Failures, bool AllowLeaveOpen)> EndQuestions { get; } = [];

    public Func<ScriptConnectRequest, IScriptConnection?>? ConnectHandler { get; set; }
    public List<ScriptConnectRequest> ConnectRequests { get; } = [];

    public Func<ScriptCreateRequest, IScriptConnection?>? CreateHandler { get; set; }
    public List<ScriptCreateRequest> CreateRequests { get; } = [];

    public bool DropAnswer { get; set; } = true;
    public Exception? DropFailure { get; set; }
    public List<IScriptConnection> DropCalls { get; } = [];

    public Dictionary<string, string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Func<string, Exception?>? OpenInputFailure { get; set; }
    public List<string> OpenedInputs { get; } = [];

    public List<ScriptLogEntry> Entries { get; } = [];
    public List<(int Ordinal, ScriptStatement Statement)> StartedStatements { get; } = [];
    public List<ScriptResultSet> Results { get; } = [];
    public List<ScriptProgress> ProgressUpdates { get; } = [];

    public Task<bool> ConfirmProductionRunAsync(IScriptConnection connection, ScriptAnalysis analysis, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ProductionRunCalls.Add((connection, analysis));
        return Task.FromResult(ProductionRunHandler?.Invoke(connection, analysis) ?? ProductionRunAnswer);
    }

    public Task<bool> ConfirmProductionCommitAsync(IScriptConnection connection, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ProductionCommitCalls.Add(connection);
        return Task.FromResult(ProductionCommitHandler?.Invoke(connection) ?? ProductionCommitAnswer);
    }

    public Task<OneTransactionChoice> ConfirmOneTransactionAsync(IReadOnlyList<DmlOnNewObject> risks, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        OneTransactionCalls.Add(risks);
        return Task.FromResult(OneTransactionHandler?.Invoke(risks) ?? OneTransactionAnswer);
    }

    public Task<ErrorDecision> DecideOnErrorAsync(ScriptLogEntry failure, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ErrorQuestions.Add(failure);
        if (ErrorDecisionAsyncHandler is not null)
            return ErrorDecisionAsyncHandler(failure, cancellationToken);
        return Task.FromResult(ErrorDecisions.Count > 0 ? ErrorDecisions.Dequeue() : DefaultErrorDecision);
    }

    public Task<EndChoice?> ChooseAtEndAsync(IScriptConnection connection, int failures, bool allowLeaveOpen, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EndQuestions.Add((connection, failures, allowLeaveOpen));
        if (EndChoiceHandler is not null)
            return Task.FromResult(EndChoiceHandler(connection, failures, allowLeaveOpen));
        return Task.FromResult(EndChoices.Count > 0 ? EndChoices.Dequeue() : DefaultEndChoice);
    }

    public Task<IScriptConnection?> ConnectAsync(ScriptConnectRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ConnectRequests.Add(request);
        return Task.FromResult(ConnectHandler?.Invoke(request));
    }

    public Task<IScriptConnection?> CreateDatabaseAsync(ScriptCreateRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CreateRequests.Add(request);
        return Task.FromResult(CreateHandler?.Invoke(request));
    }

    public Task<bool> DropDatabaseAsync(IScriptConnection connection, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DropCalls.Add(connection);
        if (DropFailure is not null)
            return Task.FromException<bool>(DropFailure);
        return Task.FromResult(DropAnswer);
    }

    public Dictionary<string, StringWriter> Outputs { get; } = [];

    // When true, OpenOutputAsync answers null, as if the user declined to replace the file.
    public bool OutputDeclined { get; set; }

    // When set, OpenOutputAsync fails with it; OutputFactory supplies the writer (default: a StringWriter).
    public Exception? OutputOpenFailure { get; set; }
    public Func<string, TextWriter>? OutputFactory { get; set; }

    public Task<TextWriter?> OpenOutputAsync(string fullPath, CancellationToken cancellationToken)
    {
        if (OutputOpenFailure is not null)
            return Task.FromException<TextWriter?>(OutputOpenFailure);
        if (OutputDeclined)
            return Task.FromResult<TextWriter?>(null);
        var writer = OutputFactory?.Invoke(fullPath) ?? new StringWriter();
        if (writer is StringWriter text)
            Outputs[fullPath] = text;
        return Task.FromResult<TextWriter?>(writer);
    }

    // When set, replaces the StringReader OpenInputAsync would return for a file in Files.
    public Func<string, TextReader?>? InputFactory { get; set; }

    public Task<TextReader> OpenInputAsync(string fullPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        OpenedInputs.Add(fullPath);
        if (OpenInputFailure?.Invoke(fullPath) is { } failure)
            return Task.FromException<TextReader>(failure);
        if (InputFactory?.Invoke(fullPath) is { } custom)
            return Task.FromResult(custom);
        if (Files.TryGetValue(fullPath, out var content))
            return Task.FromResult<TextReader>(new StringReader(content));
        return Task.FromException<TextReader>(new FileNotFoundException($"File not found: {fullPath}", fullPath));
    }

    public void OnStatementStarting(int ordinal, ScriptStatement statement) => StartedStatements.Add((ordinal, statement));

    public void OnStatement(ScriptLogEntry entry) => Entries.Add(entry);

    public void OnResult(ScriptResultSet result) => Results.Add(result);

    public void OnProgress(ScriptProgress progress) => ProgressUpdates.Add(progress);
}
