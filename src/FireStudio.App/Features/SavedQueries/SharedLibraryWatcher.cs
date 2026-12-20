using System.IO;

namespace FireStudio.App.Features.SavedQueries;

public sealed class SharedLibraryWatcher : IDisposable
{
    private readonly SharedQueryLibrary _library;
    private readonly Action<Action> _dispatch;
    private readonly Action _onChanged;
    private readonly int _debounceMs;
    private readonly Lock _gate = new();
    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private volatile bool _disposed;

    public SharedLibraryWatcher(
        SharedQueryLibrary library,
        Action<Action> dispatch,
        Action onChanged,
        int debounceMs = 250)
    {
        _library = library;
        _dispatch = dispatch;
        _onChanged = onChanged;
        _debounceMs = debounceMs;
        Start();
    }

    public void Restart()
    {
        StopWatcher();
        Start();
    }

    private void Start()
    {
        if (_disposed)
            return;

        var path = _library.Config.FolderPath;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return;

        try
        {
            var watcher = new FileSystemWatcher(path, "*.sql")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            watcher.Changed += OnFsEvent;
            watcher.Created += OnFsEvent;
            watcher.Deleted += OnFsEvent;
            watcher.Renamed += OnFsEvent;
            watcher.Error += OnFsError;
            _watcher = watcher;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Folder offline or inaccessible; library status handles retry.
        }
    }

    private void OnFsEvent(object sender, FileSystemEventArgs e)
    {
        if (_disposed)
            return;

        if (e.ChangeType != WatcherChangeTypes.Deleted && _library.IsSelfWrittenFile(e.FullPath))
            return;

        ScheduleReload();
    }

    private void OnFsError(object sender, ErrorEventArgs e)
    {
        if (!_disposed)
            ScheduleReload();
    }

    private void ScheduleReload()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _debounceTimer ??= new Timer(_ =>
            {
                if (!_disposed)
                    _dispatch(_onChanged);
            }, null, Timeout.Infinite, Timeout.Infinite);

            _debounceTimer.Change(_debounceMs, Timeout.Infinite);
        }
    }

    private void StopWatcher()
    {
        var watcher = Interlocked.Exchange(ref _watcher, null);
        if (watcher is not null)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Changed -= OnFsEvent;
            watcher.Created -= OnFsEvent;
            watcher.Deleted -= OnFsEvent;
            watcher.Renamed -= OnFsEvent;
            watcher.Error -= OnFsError;
            watcher.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        StopWatcher();
        lock (_gate)
        {
            _debounceTimer?.Dispose();
            _debounceTimer = null;
        }
    }
}
