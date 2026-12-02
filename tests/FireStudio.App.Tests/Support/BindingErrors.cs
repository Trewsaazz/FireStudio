using System.Diagnostics;

namespace FireStudio.App.Tests.Support;

// Collects WPF binding errors raised on the current thread while it is alive. Other tests run
// in parallel, so errors from other threads are ignored.
public sealed class BindingErrors : TraceListener
{
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private readonly List<string> _messages = [];

    public BindingErrors()
    {
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        PresentationTraceSources.DataBindingSource.Listeners.Add(this);
    }

    public IReadOnlyList<string> Messages
    {
        get
        {
            lock (_messages)
                return [.. _messages];
        }
    }

    public override void Write(string? message)
    {
    }

    public override void WriteLine(string? message)
    {
        if (message is not null && Environment.CurrentManagedThreadId == _threadId)
        {
            lock (_messages)
                _messages.Add(message);
        }
    }

    protected override void Dispose(bool disposing)
    {
        PresentationTraceSources.DataBindingSource.Listeners.Remove(this);
        base.Dispose(disposing);
    }
}
