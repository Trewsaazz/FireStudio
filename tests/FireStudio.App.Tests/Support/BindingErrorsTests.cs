using System.Windows.Controls;
using System.Windows.Data;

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
                    Assert.NotEmpty(Sta.Run(BrokenBinding));
            }
            catch (Exception ex)
            {
                lock (failures)
                    failures.Add(ex);
            }
        })).ToList();

        threads.ForEach(thread => thread.Start());
        threads.ForEach(thread => thread.Join());

        Assert.Empty(failures);
    }
}
