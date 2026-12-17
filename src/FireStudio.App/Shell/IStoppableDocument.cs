namespace FireStudio.App.Shell;

// A document with background work (a refresh, a running utility) that the shell stops, and waits for,
// before it closes the tab or the app.
public interface IStoppableDocument : IDisposable
{
    Task StopAsync();
}
