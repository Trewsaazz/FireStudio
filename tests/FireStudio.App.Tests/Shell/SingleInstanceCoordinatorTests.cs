using FireStudio.App.Shell;

namespace FireStudio.App.Tests.Shell;

public sealed class SingleInstanceCoordinatorTests
{
    [Fact]
    public async Task ArgumentsSentBeforeAttachHandler_AreBufferedAndDeliveredOnceAttached()
    {
        var channel = $"FireStudio.Test.{Guid.NewGuid():N}";
        using var coordinator = new SingleInstanceCoordinator(channel);
        Assert.True(coordinator.IsPrimaryInstance);

        coordinator.StartListening();
        Assert.True(SingleInstanceCoordinator.TryForwardArguments(channel, [@"C:\db\one.fdb"], timeoutMs: 2000));
        Assert.True(SingleInstanceCoordinator.TryForwardArguments(channel, [@"C:\db\two.sql"], timeoutMs: 2000));

        // Give the background pipe listener a moment to read and buffer both messages.
        await Task.Delay(150, TestContext.Current.CancellationToken);

        var delivered = new List<IReadOnlyList<string>>();
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.AttachHandler(args =>
        {
            delivered.Add(args);
            if (delivered.Count == 2)
                second.TrySetResult();
        });

        await second.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal([[@"C:\db\one.fdb"], [@"C:\db\two.sql"]], delivered);
    }
}
