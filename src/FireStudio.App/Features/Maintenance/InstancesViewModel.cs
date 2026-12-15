using System.ComponentModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Resources;
using FireStudio.App.Shell;

namespace FireStudio.App.Features.Maintenance;

public sealed partial class InstancesViewModel(IDialogService dialogs)
    : DocumentViewModel(DocumentId, Strings.Instances_Title), IDisposable
{
    public const string DocumentId = "firebird.instances";
    public override DocumentIcon Icon => DocumentIcon.Properties;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _disposed;

    [ObservableProperty]
    public partial IReadOnlyList<FirebirdInstance> Instances { get; private set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand))]
    public partial FirebirdInstance? Selected { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(RefreshCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string? Error { get; private set; }

    private bool CanStart() => !IsBusy && Selected is { State: 1, Service.Length: > 0 };
    private bool CanStop() => !IsBusy && Selected is { State: 4 or 7, Service.Length: > 0 };
    private bool CanRefresh() => !IsBusy && !_disposed;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync() => await RunAsync(ReadAsync);

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        if (Selected is { } instance)
            await ChangeAsync(instance, true);
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    private async Task StopAsync()
    {
        if (Selected is { } instance && dialogs.Confirm(Strings.Instances_Stop,
            string.Format(CultureInfo.CurrentCulture, Strings.Instances_StopPrompt, instance.Name)))
            await ChangeAsync(instance, false);
    }

    private Task ChangeAsync(FirebirdInstance instance, bool running) => RunAsync(async token =>
    {
        try
        {
            await FirebirdInstances.SetRunningAsync(instance.Service, running, token);
        }
        finally
        {
            if (!token.IsCancellationRequested)
                await ReadAsync(token);
        }
    });

    private async Task ReadAsync(CancellationToken token)
    {
        var previous = Selected;
        Instances = await Task.Run(FirebirdInstances.Read, token);
        token.ThrowIfCancellationRequested();
        Selected = Instances.FirstOrDefault(instance => instance.Service == previous?.Service && instance.Path == previous.Path);
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (!CanRefresh())
            return;
        IsBusy = true;
        Error = null;
        try { await action(_lifetime.Token); }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException or TimeoutException)
        {
            Error = error.Message;
        }
        finally
        {
            IsBusy = false;
            if (_disposed)
                _lifetime.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _lifetime.Cancel();
        if (!IsBusy)
            _lifetime.Dispose();
    }
}
