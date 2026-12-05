using FireStudio.App.Connections;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Connections;

public sealed class SchemaCacheTests
{
    private readonly FakeSession _session = new();

    [Fact]
    public async Task GetAsync_ReadsTheOutlineOnce()
    {
        var cache = new SchemaCache(_session);
        Assert.Null(cache.Current);

        var first = await cache.GetAsync();
        var second = await cache.GetAsync();

        Assert.Same(_session.Outline, first);
        Assert.Same(first, second);
        Assert.Same(first, cache.Current);
        Assert.Equal(1, _session.OutlineCalls);
    }

    [Fact]
    public async Task GetAsync_WhileReading_SharesTheOneRead()
    {
        var cache = new SchemaCache(_session);
        _session.OutlineGate = new TaskCompletionSource();

        var first = cache.GetAsync();
        var second = cache.GetAsync();
        _session.OutlineGate.SetResult();

        Assert.Same(await first, await second);
        Assert.Equal(1, _session.OutlineCalls);
    }

    [Fact]
    public async Task Invalidate_MakesTheNextGetReadAgain()
    {
        var cache = new SchemaCache(_session);
        await cache.GetAsync();

        cache.Invalidate();

        Assert.Null(cache.Current);
        await cache.GetAsync();
        Assert.Equal(2, _session.OutlineCalls);
    }

    [Fact]
    public async Task GetAsync_AfterAFailure_ReturnsTheSameFailureForAWhile()
    {
        var cache = new SchemaCache(_session);
        _session.OutlineFailure = new CoreException("lost", CoreErrorKind.Connection);

        await Assert.ThrowsAsync<CoreException>(cache.GetAsync);
        await Assert.ThrowsAsync<CoreException>(cache.GetAsync);

        Assert.Equal(1, _session.OutlineCalls);
        Assert.Null(cache.Current);

        cache.Invalidate();
        _session.OutlineFailure = null;
        Assert.Same(_session.Outline, await cache.GetAsync());
    }

    [Fact]
    public void NotifySchemaChanged_ForgetsTheOutline_AndSaysWhichTypeChanged()
    {
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var connection = connections.Add(_session);
        _ = connection.Schema.GetAsync();
        var changes = new List<DatabaseObjectType?>();
        connection.SchemaChanged += (_, type) => changes.Add(type);

        connection.NotifySchemaChanged(DatabaseObjectType.Table);
        connection.NotifySchemaChanged();

        Assert.Equal([DatabaseObjectType.Table, null], changes);
        Assert.Null(connection.Schema.Current);
    }
}
