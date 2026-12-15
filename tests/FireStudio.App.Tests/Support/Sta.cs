using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;

namespace FireStudio.App.Tests.Support;

// WPF objects (views, resource dictionaries) need an STA thread. Runs the test body on a fresh
// one and rethrows its failure on the test thread.
public static class Sta
{
    private static readonly Lock ResourceGate = new();

    public static T Run<T>(Func<T> action)
    {
        T result = default!;
        Run(() => { result = action(); });
        return result;
    }

    public static void Run(Action action)
    {
        // Application's static constructor registers the pack:// scheme that XAML resource URIs
        // use. The app always has one; tests may not have touched it yet.
        RuntimeHelpers.RunClassConstructor(typeof(Application).TypeHandle);

        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            // WPF resource loading and component descriptors share mutable state across dispatchers.
            lock (ResourceGate)
            {
                try { action(); }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
