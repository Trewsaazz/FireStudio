using FireStudio.App.Connections;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Connections;

public sealed class CheckerConnectionTests
{
    private readonly FakeSession _main = new();
    private readonly FakeSession _checkerSession = new();
    private readonly CheckerConnection _checker;

    public CheckerConnectionTests()
    {
        _main.Another = _checkerSession;
        _checker = new CheckerConnection(_main);
    }

    [Fact]
    public async Task TheFirstCheck_OpensItsOwnSession_AndLaterChecksReuseIt()
    {
        Assert.Equal(0, _main.OpenAnotherCalls);

        await _checker.CheckAsync("select 1 from rdb$database", TestContext.Current.CancellationToken);
        await _checker.CheckAsync("select 2 from rdb$database", TestContext.Current.CancellationToken);

        Assert.Equal(1, _main.OpenAnotherCalls);
        Assert.Equal(["select 1 from rdb$database", "select 2 from rdb$database"], _checkerSession.CheckedSql);
        Assert.Empty(_main.CheckedSql);
    }

    [Fact]
    public async Task Checks_RunOneAtATime()
    {
        _checkerSession.CheckGate = new TaskCompletionSource();
        var first = _checker.CheckAsync("select 1 from rdb$database", TestContext.Current.CancellationToken);
        var second = _checker.CheckAsync("select 2 from rdb$database", TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        Assert.Single(_checkerSession.CheckedSql);
        _checkerSession.CheckGate.SetResult();
        await Task.WhenAll(first, second);
        Assert.Equal(2, _checkerSession.CheckedSql.Count);
    }

    [Fact]
    public async Task Close_ClosesTheSession_AndTheNextCheckOpensAnother()
    {
        await _checker.CheckAsync("select 1 from rdb$database", TestContext.Current.CancellationToken);

        _checker.Close();
        await _checker.WhenClosed;
        Assert.Equal(1, _checkerSession.DisposeCount);

        await _checker.CheckAsync("select 1 from rdb$database", TestContext.Current.CancellationToken);
        Assert.Equal(2, _main.OpenAnotherCalls);
    }

    [Fact]
    public async Task ASessionThatFails_IsClosed_AndTheNextCheckOpensAnother()
    {
        _checkerSession.Check = _ => throw new CoreException("Connection lost", CoreErrorKind.Connection);

        await Assert.ThrowsAsync<CoreException>(() => _checker.CheckAsync("select 1 from rdb$database", TestContext.Current.CancellationToken));
        await _checker.WhenClosed;

        Assert.Equal(1, _checkerSession.DisposeCount);
        _checkerSession.Check = _ => null;
        await _checker.CheckAsync("select 1 from rdb$database", TestContext.Current.CancellationToken);
        Assert.Equal(2, _main.OpenAnotherCalls);
    }

    [Fact]
    public async Task WhenItCannotOpen_ItIsUnavailable_AndDoesNotTryAgainAtOnce()
    {
        _main.OpenAnotherFailure = new CoreException("too many connections", CoreErrorKind.Connection);

        await Assert.ThrowsAsync<CoreException>(() => _checker.CheckAsync("select 1 from rdb$database", TestContext.Current.CancellationToken));
        Assert.True(_checker.IsUnavailable);
        await Assert.ThrowsAsync<CoreException>(() => _checker.CheckAsync("select 1 from rdb$database", TestContext.Current.CancellationToken));

        Assert.Equal(1, _main.OpenAnotherCalls);

        // Closing (the last tab on the database closed) lets the next check try again.
        _main.OpenAnotherFailure = null;
        _checker.Close();
        await _checker.CheckAsync("select 1 from rdb$database", TestContext.Current.CancellationToken);
        Assert.False(_checker.IsUnavailable);
    }

    [Fact]
    public async Task Dispose_ClosesTheSession_AfterTheRunningCheck()
    {
        _checkerSession.CheckGate = new TaskCompletionSource();
        var running = _checker.CheckAsync("select 1 from rdb$database", TestContext.Current.CancellationToken);
        await Task.Delay(20, TestContext.Current.CancellationToken);

        _checker.Dispose();
        Assert.Equal(0, _checkerSession.DisposeCount);
        _checkerSession.CheckGate.SetResult();
        await running;
        await _checker.WhenClosed;

        Assert.Equal(1, _checkerSession.DisposeCount);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => _checker.CheckAsync("select 1", TestContext.Current.CancellationToken));
    }
}
