using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

namespace FireStudio.App.Tests.Support;

public class BindingErrorsTests
{
    private static IReadOnlyList<string> BrokenBinding()
    {
        using var errors = new BindingErrors();
        var block = new TextBlock { DataContext = new object() };
        block.SetBinding(TextBlock.TextProperty, new Binding("NoSuchProperty"));
        return errors.Messages;
    }

    [Fact]
    public void CatchesABrokenBinding_OnItsOwnThread()
    {
        var messages = Sta.Run(BrokenBinding);

        Assert.Contains(messages, message => message.Contains("NoSuchProperty"));
    }

    [Fact]
    public void ManyThreadsAtOnce_DoNotBreakTracing()
    {
        var failures = new List<Exception>();
        var threads = Enumerable.Range(0, 8).Select(_ => new Thread(() =>
        {
            try
            {
                for (var i = 0; i < 50; i++)
                    Assert.NotEmpty(BrokenBinding());
            }
            catch (Exception ex)
            {
                lock (failures)
                    failures.Add(ex);
            }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        })).ToList();

        // These bindings are built in code. Keep the tracing stress test concurrent.
        foreach (var thread in threads)
        {
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        threads.ForEach(thread => thread.Join());

        Assert.Empty(failures);
    }
}
