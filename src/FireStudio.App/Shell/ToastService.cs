using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using FireStudio.App.Features.Preferences;

namespace FireStudio.App.Shell;

public enum ToastSeverity
{
    Info,
    Success,
    Warning,
    Error,
}

public sealed record ToastNotification(
    Guid Id,
    string Title,
    string Message,
    ToastSeverity Severity,
    DateTimeOffset CreatedAt)
{
    public bool IsInfo => Severity == ToastSeverity.Info;

    public bool IsSuccess => Severity == ToastSeverity.Success;

    public bool IsWarning => Severity == ToastSeverity.Warning;

    public bool IsError => Severity == ToastSeverity.Error;
}

public interface IToastService
{
    ObservableCollection<ToastNotification> ActiveToasts { get; }

    void Show(string title, string message, ToastSeverity severity = ToastSeverity.Info);

    void Dismiss(Guid id);

    void DismissAll();
}

public sealed class ToastService : IToastService
{
    public const int MaxVisibleToasts = 3;
    public static readonly TimeSpan AutoDismissDuration = TimeSpan.FromSeconds(5);

    private readonly SettingsStore _settings;
    private readonly TimeProvider _clock;
    private readonly bool _enableAutoDismissTimer;

    public ToastService(SettingsStore settings, TimeProvider? clock = null, bool enableAutoDismissTimer = true)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _clock = clock ?? TimeProvider.System;
        _enableAutoDismissTimer = enableAutoDismissTimer;
    }

    public ObservableCollection<ToastNotification> ActiveToasts { get; } = [];

    public void Show(string title, string message, ToastSeverity severity = ToastSeverity.Info)
    {
        if (!_settings.Current.ShowToastNotifications)
            return;

        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(message))
            return;

        RunOnUiThread(() =>
        {
            while (ActiveToasts.Count >= MaxVisibleToasts)
                ActiveToasts.RemoveAt(0);

            var toast = new ToastNotification(
                Guid.NewGuid(),
                title,
                message,
                severity,
                _clock.GetUtcNow());

            ActiveToasts.Add(toast);

            if (severity != ToastSeverity.Error
                && _enableAutoDismissTimer
                && Application.Current?.Dispatcher is { } dispatcher)
            {
                var timer = new DispatcherTimer(AutoDismissDuration, DispatcherPriority.Background, (_, _) => { }, dispatcher);
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    Dismiss(toast.Id);
                };
                timer.Start();
            }
        });
    }

    public void Dismiss(Guid id)
    {
        RunOnUiThread(() =>
        {
            for (var i = 0; i < ActiveToasts.Count; i++)
            {
                if (ActiveToasts[i].Id == id)
                {
                    ActiveToasts.RemoveAt(i);
                    break;
                }
            }
        });
    }

    public void DismissAll() => RunOnUiThread(() => ActiveToasts.Clear());

    private static void RunOnUiThread(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        _ = dispatcher.BeginInvoke(action);
    }
}
