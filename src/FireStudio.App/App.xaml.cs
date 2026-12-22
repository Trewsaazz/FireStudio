using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Diagnostics;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.History;
using FireStudio.App.Features.Launcher;
using FireStudio.App.Features.LicenseGate;
using FireStudio.App.Features.Output;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.QueryBuilder;
using FireStudio.App.Features.SavedQueries;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Features.TableData;
using FireStudio.App.Features.Welcome;
using FireStudio.App.Licensing;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.App.Theming;
using FireStudio.App.Updates;
using FireStudio.Bridge;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;

namespace FireStudio.App;

public partial class App : Application
{
    private ServiceProvider? _services;
    private WindowsThemeMonitor? _windowsThemeMonitor;
    private SingleInstanceCoordinator? _singleInstance;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (AppDataFolder.PortablePath is { } portablePath)
        {
            try
            {
                AppDataFolder.PreparePortableDirectory(portablePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var message = string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Startup_PortableFolderError, portablePath, ex.Message);
                MessageBox.Show(message, Strings.Error_Title, MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
                return;
            }
        }

        var safeMode = IsSafeModeRequested(e.Args);
        if (!safeMode
            && !e.Args.Any(a => string.Equals(a, "--allow-multiple", StringComparison.OrdinalIgnoreCase))
            && SettingsStore.ReadSingleInstanceMode(SettingsStore.DefaultPath))
        {
            _singleInstance = new SingleInstanceCoordinator();
            if (!_singleInstance.IsPrimaryInstance)
            {
                if (!SingleInstanceCoordinator.TryForwardArguments(_singleInstance.ChannelName, e.Args))
                    MessageBox.Show(Strings.Startup_ForwardFailed, Strings.Error_Title, MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown(0);
                return;
            }

            // Start listening right away so files opened during license check or launcher are queued.
            _singleInstance.StartListening();
        }

        // Before anything reads the connection files.
        Exception? migrationError = null;
        var migrated = false;
        try
        {
            migrated = AppDataFolder.MigrateLegacyData();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            migrationError = ex;
        }

        _services = ConfigureServices();

        var errorHandler = _services.GetRequiredService<ErrorHandler>();
        errorHandler.Install(this);

        var logger = _services.GetRequiredService<ILogger<App>>();
        logger.LogInformation("FireStudio starting, logging to {LogDirectory}", _services.GetRequiredService<LogFiles>().Directory);
        if (migrated)
            logger.LogInformation("Moved the data of the previous version to {DataFolder}", AppDataFolder.Path);
        if (migrationError is not null)
            logger.LogWarning(migrationError, "Could not move the data of the previous version to {DataFolder}", AppDataFolder.Path);

        try
        {
            CoreRuntime.Initialize(_services.GetRequiredService<CoreLogForwarder>().Log);
        }
        catch (CoreException ex)
        {
            errorHandler.Report(ex);
            Shutdown(1);
            return;
        }

        // The appearance and language chosen in Preferences, now and whenever they change.
        var settings = _services.GetRequiredService<SettingsStore>();
        AppLocalization.Apply(settings.Current.Language);
        var themes = _services.GetRequiredService<IThemeService>();
        AppearanceSettings.Apply(settings.Current, previous: null, themes, Resources);
        _windowsThemeMonitor = new WindowsThemeMonitor(Dispatcher, () => settings.Current, themes);
        settings.Changed += (_, e) =>
        {
            if (e.Current.Language != e.Previous.Language)
                AppLocalization.Apply(e.Current.Language);
            AppearanceSettings.Apply(e.Current, e.Previous, themes, Resources);
        };

        // FIRESTUDIO_THEME=Linen shows another theme for this session (not saved).
        if (ThemeService.Parse(Environment.GetEnvironmentVariable(ThemeService.PreviewVariable)) is { } previewTheme)
        {
            _services.GetRequiredService<IThemeService>().Apply(previewTheme);
            logger.LogInformation("Theme {Theme} from {Variable}", previewTheme, ThemeService.PreviewVariable);
        }

        // A copy whose trial or license is over gets nothing but a place to enter a key (LicenseLock).
        // Check silently with the server before showing LicenseGateWindow so a first launch starting
        // its 14-day trial never flashes the gate window for a split second.
        var license = _services.GetRequiredService<ILicenseService>();
        var previousShutdownMode = ShutdownMode;
        ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
        bool allowed;
        bool refreshedOnStartup;
        try
        {
            using var startupLicenseCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            (allowed, refreshedOnStartup) = await ResolveStartupLicenseAsync(
                license,
                logger,
                () => EnsureLicensed(license, owner: null, checkOnLoad: false),
                startupLicenseCts.Token);
        }
        finally
        {
            ShutdownMode = previousShutdownMode;
        }
        if (!allowed)
        {
            Shutdown(0);
            return;
        }

        ShowStartupWelcomeIfFirstRun(settings, () => _services.GetRequiredService<StartupWelcomeWindow>().ShowDialog());

        var startupFile = e.Args.FirstOrDefault(arg => !string.IsNullOrWhiteSpace(arg) && File.Exists(arg));
        var startupBehavior = safeMode ? StartupBehavior.OpenWelcomePage : settings.Current.StartupBehavior;
        LauncherResult? launcherResult = null;
        if (startupFile is null && startupBehavior == StartupBehavior.ShowLauncher)
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            var launcher = _services.GetRequiredService<LauncherWindow>();
            launcher.ShowDialog();
            launcherResult = launcher.Result;
            ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose;
        }

        var shell = _services.GetRequiredService<ShellViewModel>();
        if (safeMode)
        {
            shell.EnterSafeMode();
            logger.LogInformation("Safe mode: saved workspace restoration and session writes are disabled");
        }
        var window = _services.GetRequiredService<MainWindow>();
        MainWindow = window;
        window.Show();
        _singleInstance?.AttachHandler(args => Dispatcher.InvokeAsync(() => HandleForwardedArguments(shell, window, args)));

        if (!refreshedOnStartup)
            _ = RefreshLicenseAsync(license, logger);
        license.Changed += (_, status) => Dispatcher.InvokeAsync(() =>
        {
            // A check-in found the license revoked or the trial over while FireStudio was open.
            if (LicenseLock.IsLocked(status.State) && !EnsureLicensed(license, MainWindow))
                Shutdown(0);
        });

        // Offers a newer release in the background; the app is usable meanwhile.
        if (settings.Current.CheckForUpdatesAtStartup && !AppPackage.IsPackaged)
            _ = _services.GetRequiredService<UpdateCoordinator>().RunAsync();

        if (startupFile is not null)
        {
            OpenStartupFile(shell, startupFile);
        }
        else
        {
            switch (startupBehavior)
            {
                case StartupBehavior.RestoreLastSession:
                    shell.RestoreSession();
                    break;
                case StartupBehavior.OpenWelcomePage:
                    shell.OpenWelcomePage();
                    break;
                case StartupBehavior.AutoReconnectConnections:
                    _ = shell.AutoReconnectAsync(settings.Current.AutoReconnectConnectionIds);
                    break;
                case StartupBehavior.ShowLauncher when launcherResult is not null:
                    switch (launcherResult.Kind)
                    {
                        case LauncherActionKind.NewConnection:
                            shell.Commands["file.connect"].Execute(null);
                            break;
                        case LauncherActionKind.OpenLocalFile:
                            shell.OpenLocalFileCommand.Execute(null);
                            break;
                        case LauncherActionKind.OpenRecent when launcherResult.Recent is { } recent:
                            shell.OpenRecentCommand.Execute(recent);
                            break;
                    }
                    break;
            }
        }
    }

    internal static void OpenStartupFile(ShellViewModel shell, string path)
    {
        if (Path.GetExtension(path).Equals(".sql", StringComparison.OrdinalIgnoreCase))
            shell.OpenSqlFilePath(path);
        else
            shell.OpenLocalFilePath(path);
    }

    internal static void HandleForwardedArguments(ShellViewModel shell, MainWindow window, IReadOnlyList<string> args)
    {
        foreach (var arg in args)
        {
            if (!string.IsNullOrWhiteSpace(arg) && File.Exists(arg))
                OpenStartupFile(shell, arg);
        }

        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
    }

    internal static bool IsSafeModeRequested(IEnumerable<string> args) =>
        args.Any(arg => string.Equals(arg, "--safe-mode", StringComparison.OrdinalIgnoreCase));

    protected override void OnExit(ExitEventArgs e)
    {
        _windowsThemeMonitor?.Dispose();
        _singleInstance?.Dispose();
        if (_services?.GetService<ShellViewModel>() is { } shell)
        {
            foreach (var doc in shell.Documents.OfType<IDisposable>().ToList())
                doc.Dispose();
        }
        // Stop any debug run and disconnect while the core can still log, then detach the log sink.
        _services?.GetService<DebuggerViewModel>()?.Dispose();
        _services?.GetService<DebuggerService>()?.Dispose();
        _services?.GetService<ConnectionManager>()?.Dispose();
        CoreRuntime.Shutdown();
        _services?.GetService<ILogger<App>>()?.LogInformation("FireStudio exiting with code {ExitCode}", e.ApplicationExitCode);
        _services?.Dispose(); // Flushes the log files.
        base.OnExit(e);
    }

    internal static ServiceProvider ConfigureServices(Action<IServiceCollection>? overrides = null)
    {
        var services = new ServiceCollection();

        // Diagnostics
        var logFiles = new LogFiles();
        services.AddSingleton(logFiles);
        services.AddLogging(logging =>
        {
#if DEBUG
            logging.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Debug);
#else
            logging.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Information);
#endif
            logging.AddSerilog(CreateFileLogger(logFiles), dispose: true);
        });
        services.AddSingleton<ILoggerProvider, OutputPanelLoggerProvider>();
        services.AddSingleton<CoreLogForwarder>();
        services.AddSingleton<ErrorHandler>();

        // Connections
        services.AddSingleton<IDatabaseConnector, FirebirdConnector>();
        services.AddSingleton<ICredentialProtector, DpapiCredentialProtector>();
        services.AddSingleton<ConnectionManager>();
        services.AddSingleton(provider =>
            new ConnectionStore(ConnectionStore.DefaultPath, provider.GetRequiredService<ILogger<ConnectionStore>>()));
        services.AddSingleton<SavedConnections>();
        services.AddSingleton(provider =>
            new RecentConnectionStore(RecentConnectionStore.DefaultPath, provider.GetRequiredService<ILogger<RecentConnectionStore>>()));
        services.AddSingleton<RecentConnections>();
        services.AddSingleton(provider =>
            new SqlSessionStore(SqlSessionStore.DefaultPath, provider.GetRequiredService<ILogger<SqlSessionStore>>()));
        services.AddSingleton(provider =>
            new QueryBuilderSessionStore(QueryBuilderSessionStore.DefaultPath, provider.GetRequiredService<ILogger<QueryBuilderSessionStore>>()));
        services.AddSingleton(provider =>
            new WorkspaceSessionStore(WorkspaceSessionStore.DefaultPath, provider.GetRequiredService<ILogger<WorkspaceSessionStore>>()));
        services.AddSingleton(provider =>
            new SavedQueryStore(SavedQueryStore.DefaultPath, provider.GetRequiredService<ILogger<SavedQueryStore>>()));
        services.AddSingleton(provider =>
            new ExplorerFavouritesStore(ExplorerFavouritesStore.DefaultPath, provider.GetRequiredService<ILogger<ExplorerFavouritesStore>>()));
        services.AddSingleton(provider =>
            new SavedQueryLocalStateStore(SavedQueryLocalStateStore.DefaultPath, provider.GetRequiredService<ILogger<SavedQueryLocalStateStore>>()));
        services.AddSingleton(provider => new SettingsStore(SettingsStore.DefaultPath, provider.GetRequiredService<ILogger<SettingsStore>>()));
        services.AddSingleton(_ => new TableViewStateStore());
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ConnectionCoordinator>();
        services.AddSingleton<IScriptDatabases, ScriptDatabases>();
        services.AddSingleton(CreateLicenseService);

        // Updates
        services.AddSingleton(provider => new UpdateService(
            new HttpClient { Timeout = TimeSpan.FromSeconds(30) },
            UpdateService.DefaultManifestUrl,
            InstalledVersion(),
            UpdateService.DefaultDownloadFolder,
            provider.GetRequiredService<ILogger<UpdateService>>()));
        services.AddSingleton<IUpdateInstaller, ProcessUpdateInstaller>();
        services.AddSingleton<UpdateCoordinator>();

        // Shell
        services.AddSingleton<IThemeService>(_ => new ThemeService(Current.Resources));
        services.AddSingleton<CommandRegistry>();
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<IToastService, ToastService>();
        services.AddSingleton<ShellViewModel>();
        services.AddSingleton<MainWindow>();
        services.AddTransient(provider => new LauncherViewModel(
            provider.GetRequiredService<ShellViewModel>().AppVersion,
            provider.GetRequiredService<RecentConnections>(),
            provider.GetRequiredService<SavedConnections>(),
            provider.GetRequiredService<ILicenseService>(),
            provider.GetRequiredService<TimeProvider>()));
        services.AddTransient<LauncherWindow>();
        services.AddTransient<StartupWelcomeWindow>();

        // Tool panels
        services.AddSingleton<ExplorerViewModel>();
        services.AddSingleton<OutputViewModel>();
        services.AddSingleton<DependenciesViewModel>();
        services.AddSingleton(provider => new QueryHistory(QueryHistory.DefaultPath, provider.GetRequiredService<ILogger<QueryHistory>>()));
        services.AddSingleton<QueryHistoryViewModel>();

        // Debugger
        services.AddSingleton<DebuggerService>();
        services.AddSingleton(provider => new BreakpointStore(BreakpointStore.DefaultPath, provider.GetRequiredService<ILogger<BreakpointStore>>()));
        services.AddSingleton<DebuggerViewModel>();

        overrides?.Invoke(services);

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
    }

    // The product version from the project file, e.g. 0.8.0-beta (the build adds "+commit", which is ignored).
    // The server-backed service once LicensePolicy (or the environment) says where the licensing server is;
    // until then the local trial that enforces nothing.
    private static ILicenseService CreateLicenseService(IServiceProvider provider)
    {
#if DEBUG
        Func<string, string?> environment = Environment.GetEnvironmentVariable;
#else
        Func<string, string?> environment = _ => null;
#endif
        return CreateLicenseService(
            provider.GetRequiredService<TimeProvider>(),
            environment,
            MachineIdentity.Compute,
            baseAddress => new HttpLicenseApi(new HttpClient { Timeout = TimeSpan.FromSeconds(15) }, baseAddress),
            provider.GetRequiredService<ILoggerFactory>());
    }

    internal static ILicenseService CreateLicenseService(
        TimeProvider clock,
        Func<string, string?> environment,
        Func<string> machineIdProvider,
        Func<Uri, ILicenseApi> apiFactory,
        ILoggerFactory loggers)
    {
        if (LicenseServerOptions.Resolve(environment) is { } options)
        {
            try
            {
                return new ServerLicenseService(
                    ServerLicenseService.DefaultPath, clock, machineIdProvider(), options.PublicKey,
                    apiFactory(options.BaseAddress),
                    InstalledVersion(), loggers.CreateLogger<ServerLicenseService>());
            }
            catch (InvalidOperationException ex)
            {
                loggers.CreateLogger<App>().LogWarning(ex, "Cannot identify this PC; locking as unverified");
                return new UnverifiedLicenseService(Strings.License_MachineIdMissing);
            }
        }
        return new LocalLicenseService(LocalLicenseService.DefaultPath, clock, loggers.CreateLogger<LocalLicenseService>());
    }

    // True when the app may run: already licensed, or the user entered a key in the gate window. The gate
    // is modal and also stops a second one from opening while it is up.
    private bool _gateOpen;

    internal static async Task<(bool Allowed, bool Refreshed)> ResolveStartupLicenseAsync(
        ILicenseService license,
        Microsoft.Extensions.Logging.ILogger logger,
        Func<bool> showGate,
        CancellationToken cancellationToken = default)
    {
        if (!LicenseLock.IsLocked(license))
            return (true, false);

        await RefreshLicenseAsync(license, logger, cancellationToken);
        if (!LicenseLock.IsLocked(license))
            return (true, true);

        return (showGate(), true);
    }

    private bool EnsureLicensed(ILicenseService license, Window? owner, bool checkOnLoad = true)
    {
        if (!LicenseLock.IsLocked(license))
            return true;
        if (_gateOpen)
            return true;

        _gateOpen = true;
        var previousMode = ShutdownMode;
        ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
        try
        {
            var clock = _services!.GetRequiredService<TimeProvider>();
            var gate = new LicenseGateWindow(new LicenseGateViewModel(license, new LicensePageViewModel(license, clock)), checkOnLoad);
            if (owner is { IsVisible: true })
            {
                gate.Owner = owner;
                gate.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            return gate.ShowDialog() == true;
        }
        finally
        {
            ShutdownMode = previousMode;
            _gateOpen = false;
        }
    }

    // Starts the trial or renews the license in the background; the app is usable meanwhile.
    private static async Task RefreshLicenseAsync(ILicenseService license, Microsoft.Extensions.Logging.ILogger logger, CancellationToken cancellationToken = default)
    {
        try
        {
            await license.RefreshAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "The license check failed");
        }
    }

    internal static void ShowStartupWelcomeIfFirstRun(SettingsStore settings, Action showWelcome)
    {
        if (settings.Current.HasSeenWelcomeWindow)
            return;

        if (Current is { } app)
        {
            var previousMode = app.ShutdownMode;
            app.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            try
            {
                showWelcome();
            }
            finally
            {
                app.ShutdownMode = previousMode;
            }
        }
        else
        {
            showWelcome();
        }

        settings.Update(current => current with { HasSeenWelcomeWindow = true });
    }

    // Without the "+<commit>" build metadata the SDK appends: the licensing server rejects a version over 40 characters.
    internal static string InstalledVersion() =>
        typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(App).Assembly.GetName().Version?.ToString(3)
        ?? "0.0.0";

    private static Serilog.ILogger CreateFileLogger(LogFiles logFiles) =>
        new LoggerConfiguration()
            .MinimumLevel.Verbose() // Filtering is done by Microsoft.Extensions.Logging above.
            .WriteTo.File(
                logFiles.FilePattern,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: LogFiles.RetainedDays,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
}
