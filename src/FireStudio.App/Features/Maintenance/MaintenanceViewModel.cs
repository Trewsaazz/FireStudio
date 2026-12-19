using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Maintenance;

public sealed partial class MaintenanceViewModel(string contentId, string name, ConnectionSettings settings,
    Func<ActiveConnection?> current, Func<ActiveConnection, Task<bool>> disconnect, IDialogService dialogs)
    : DocumentViewModel(contentId, string.Format(CultureInfo.CurrentCulture, Strings.Maintenance_Tab, name)), IDisposable
{
    private CancellationTokenSource? _operation;
    private TaskCompletionSource? _finished;
    private bool _disposed;

    public override DocumentIcon Icon => DocumentIcon.Properties;
    public string Database => settings.Database;
    public bool HasDatabase => !string.IsNullOrWhiteSpace(Database);
    public string DestinationLabel => HasDatabase ? Database : Strings.Maintenance_ChooseRestoreTarget;
    public bool IsLocal => FirebirdMaintenance.IsLocal(settings);
    public bool RequiresPasswordEntry { get; } = !FirebirdMaintenance.IsLocal(settings) && string.IsNullOrEmpty(settings.Password);
    internal void SetPassword(string value) => settings.Password = value;
    public string Location => IsLocal ? Strings.Explorer_Local :
        string.Create(CultureInfo.CurrentCulture, $"{settings.Host}:{settings.Port}");

    [ObservableProperty]
    public partial string? BackupPath { get; set; }
    [ObservableProperty]
    public partial int NbackupLevel { get; set; }
    public IReadOnlyList<int> NbackupLevels { get; } = [0, 1, 2];
    [ObservableProperty]
    public partial string? NbackupBackupPath { get; set; }
    [ObservableProperty]
    public partial string NbackupRestoreFilesText { get; set; } = string.Empty;
    [ObservableProperty]
    public partial string? NbackupRestoreTarget { get; set; }
    [ObservableProperty]
    public partial string? NbackupFixupPath { get; set; }
    [ObservableProperty]
    public partial string? RestoreBackup { get; set; }
    [ObservableProperty]
    public partial string? RestoreDatabase { get; set; }
    [ObservableProperty]
    public partial bool MetadataOnly { get; set; }
    [ObservableProperty]
    public partial bool ReplaceDatabase { get; set; }
    [ObservableProperty]
    public partial bool ForceShutdown { get; set; }
    [ObservableProperty]
    public partial string ShutdownWait { get; set; } = "10";
    [ObservableProperty]
    public partial string? FilePath { get; set; }
    [ObservableProperty]
    public partial string StartingPage { get; set; } = "";
    [ObservableProperty]
    public partial string LengthPages { get; set; } = "";
    [ObservableProperty]
    public partial IReadOnlyList<SecondaryDatabaseFile> Files { get; private set; } = [];
    [ObservableProperty]
    public partial bool IsBusy { get; private set; }
    [ObservableProperty]
    public partial string? Status { get; private set; }
    [ObservableProperty]
    public partial string? Error { get; private set; }

    public ObservableCollection<string> Output { get; } = [];

    [RelayCommand]
    private void PickBackup()
    {
        BackupPath = dialogs.PickFileToSave(Strings.Maintenance_Backup, name + ".fbk", Strings.Maintenance_BackupFilter) ?? BackupPath;
    }

    [RelayCommand]
    private void PickNbackupBackup()
    {
        NbackupBackupPath = dialogs.PickFileToSave(
            Strings.Maintenance_NbackupBackup,
            $"{name}-L{NbackupLevel}.nbk",
            Strings.Maintenance_NbackupFilter) ?? NbackupBackupPath;
    }

    [RelayCommand]
    private void AddNbackupRestoreFile()
    {
        var picked = dialogs.PickFileToOpen(Strings.Maintenance_NbackupRestore, Strings.Maintenance_NbackupFilter);
        if (picked is null)
            return;
        NbackupRestoreFilesText = string.IsNullOrWhiteSpace(NbackupRestoreFilesText)
            ? picked
            : NbackupRestoreFilesText.TrimEnd() + Environment.NewLine + picked;
    }

    [RelayCommand]
    private void ClearNbackupRestoreFiles() => NbackupRestoreFilesText = string.Empty;

    [RelayCommand]
    private void PickNbackupRestoreTarget()
    {
        if (IsLocal)
            NbackupRestoreTarget = dialogs.PickFileToSave(
                Strings.Maintenance_RestoreTarget,
                name + "-nbackup-restored.fdb",
                Strings.Maintenance_DatabaseFilter) ?? NbackupRestoreTarget;
    }

    [RelayCommand]
    private void PickNbackupFixupFile()
    {
        NbackupFixupPath = dialogs.PickFileToOpen(Strings.Maintenance_NbackupFixup, Strings.Maintenance_DatabaseFilter) ?? NbackupFixupPath;
    }

    [RelayCommand]
    private Task NbackupBackupAsync()
    {
        if (string.IsNullOrWhiteSpace(NbackupBackupPath))
            return SetError(Strings.Maintenance_BackupRequired);
        var path = NbackupBackupPath;
        var level = NbackupLevel;
        return RunAsync((tool, output, token) => tool.NbackupBackupAsync(level, path, output, token));
    }

    [RelayCommand]
    private Task NbackupRestoreAsync()
    {
        var files = NbackupRestoreFilesText
            .Split(['\r', '\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToArray();
        if (files.Length == 0 || string.IsNullOrWhiteSpace(NbackupRestoreTarget))
            return SetError(Strings.Maintenance_RestoreRequired);
        var target = NbackupRestoreTarget;
        return RunAsync((tool, output, token) => tool.NbackupRestoreAsync(target, files, output, token));
    }

    [RelayCommand]
    private Task NbackupLockAsync()
    {
        if (!dialogs.Confirm(Strings.Maintenance_NbackupLock, Strings.Maintenance_NbackupLockPrompt))
            return Task.CompletedTask;
        return RunAsync((tool, output, token) => tool.NbackupLockAsync(output, token));
    }

    [RelayCommand]
    private Task NbackupUnlockAsync() =>
        RunAsync((tool, output, token) => tool.NbackupUnlockAsync(output, token));

    [RelayCommand]
    private Task NbackupFixupAsync()
    {
        if (string.IsNullOrWhiteSpace(NbackupFixupPath))
            return SetError(Strings.Maintenance_InvalidFile);
        var file = NbackupFixupPath;
        if (!dialogs.Confirm(Strings.Maintenance_NbackupFixup, string.Format(CultureInfo.CurrentCulture, Strings.Maintenance_NbackupFixupPrompt, file)))
            return Task.CompletedTask;
        return RunAsync((tool, output, token) => tool.NbackupFixupAsync(file, output, token));
    }

    [RelayCommand]
    private void PickRestoreFile()
    {
        RestoreBackup = dialogs.PickFileToOpen(Strings.Maintenance_Restore, Strings.Maintenance_BackupFilter) ?? RestoreBackup;
    }

    [RelayCommand]
    private void PickRestoreDatabase()
    {
        if (IsLocal)
            RestoreDatabase = dialogs.PickFileToSave(Strings.Maintenance_RestoreTarget, name + "-restored.fdb",
                Strings.Maintenance_DatabaseFilter) ?? RestoreDatabase;
    }

    [RelayCommand]
    private Task BackupAsync()
    {
        if (string.IsNullOrWhiteSpace(BackupPath))
            return SetError(Strings.Maintenance_BackupRequired);
        var path = BackupPath;
        return RunAsync((tool, output, token) => tool.BackupAsync(path, MetadataOnly, output, token));
    }

    [RelayCommand]
    private Task RestoreAsync()
    {
        if (string.IsNullOrWhiteSpace(RestoreBackup) || string.IsNullOrWhiteSpace(RestoreDatabase))
            return SetError(Strings.Maintenance_RestoreRequired);
        var backup = RestoreBackup;
        var target = RestoreDatabase;
        var replace = ReplaceDatabase;
        if (replace && !dialogs.ConfirmTyped(Strings.Maintenance_Restore,
            string.Format(CultureInfo.CurrentCulture, Strings.Maintenance_ReplacePrompt, target), target, Strings.Maintenance_Restore))
            return Task.CompletedTask;
        return RunAsync(async (tool, output, token) =>
        {
            if (replace && HasDatabase && (IsLocal ? FirebirdMaintenance.SameLocalPath(target, Database) : target == Database)
                && !await DetachAsync())
                throw new OperationCanceledException();
            await tool.RestoreAsync(backup, target, replace, output, token);
        });
    }

    [RelayCommand]
    private Task ValidateAsync() => RunAsync(async (tool, output, token) =>
    {
        if (!await DetachAsync())
            throw new OperationCanceledException();
        await tool.ValidateAsync(output, token);
    });

    [RelayCommand]
    private Task RepairAsync()
    {
        if (!dialogs.ConfirmTyped(Strings.Maintenance_Repair, Strings.Maintenance_RepairPrompt, Database, Strings.Maintenance_Repair))
            return Task.CompletedTask;
        return RunAsync(async (tool, output, token) =>
        {
            if (!await DetachAsync())
                throw new OperationCanceledException();
            await tool.RepairAsync(output, token);
        });
    }

    [RelayCommand]
    private Task ShutdownAsync()
    {
        if (!int.TryParse(ShutdownWait, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds < 0)
            return SetError(Strings.Maintenance_InvalidWait);
        if (!dialogs.ConfirmTyped(Strings.Maintenance_Shutdown,
            ForceShutdown ? Strings.Maintenance_ForcePrompt : Strings.Maintenance_ShutdownPrompt, Database, Strings.Maintenance_Shutdown))
            return Task.CompletedTask;
        return RunAsync(async (tool, output, token) =>
        {
            if (!await DetachAsync())
                throw new OperationCanceledException();
            await tool.ShutdownAsync(seconds, ForceShutdown, output, token);
        });
    }

    [RelayCommand]
    private Task BringOnlineAsync() => RunAsync((tool, output, token) => tool.BringOnlineAsync(output, token));

    [RelayCommand]
    private Task ServerPropertiesAsync() => RunAsync((tool, output, token) => tool.ReadServerAsync(false, output, token));

    [RelayCommand]
    private Task ServerLogAsync() => RunAsync((tool, output, token) => tool.ReadServerAsync(true, output, token));

    [RelayCommand]
    private Task ReadFilesAsync() => RunAsync(async (_, _, token) =>
    {
        if (current() is { } connected)
            Files = await FirebirdMaintenance.ReadFilesAsync(connected.Session, token);
        else
            throw new IOException(Strings.Maintenance_ConnectFirst);
    });

    [RelayCommand]
    private Task AddFileAsync()
    {
        if (string.IsNullOrWhiteSpace(FilePath) || !TryPage(StartingPage, out var start) || !TryPage(LengthPages, out var length))
            return SetError(Strings.Maintenance_InvalidFile);
        var path = FilePath;
        if (!dialogs.ConfirmTyped(Strings.Maintenance_AddFile,
            string.Format(CultureInfo.CurrentCulture, Strings.Maintenance_AddPrompt, path), Database, Strings.Maintenance_AddFile))
            return Task.CompletedTask;
        return RunAsync(async (_, _, token) =>
        {
            if (current() is not { } connected)
                throw new IOException(Strings.Maintenance_ConnectFirst);
            var file = IsLocal ? Path.GetFullPath(path) : path;
            if (IsLocal && FirebirdMaintenance.SameLocalPath(file, Database))
                throw new IOException(Strings.Maintenance_SameSource);
            using (var transaction = await connected.Session.BeginTransactionAsync(token))
            {
                await transaction.ExecuteAsync(FirebirdMaintenance.AddFileSql(file, start, length), cancellationToken: token);
                await transaction.CommitAsync();
            }
            Files = await FirebirdMaintenance.ReadFilesAsync(connected.Session, token);
        });
    }

    private static bool TryPage(string text, out int? number)
    {
        number = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var page) || page <= 0)
            return false;
        number = page;
        return true;
    }

    private Task<bool> DetachAsync() => current() is { } connected ? disconnect(connected) : Task.FromResult(true);

    private Task SetError(string message)
    {
        Error = message;
        return Task.CompletedTask;
    }

    [RelayCommand]
    private void Cancel() => _operation?.Cancel();

    private async Task RunAsync(Func<FirebirdMaintenance, IProgress<string>, CancellationToken, Task> action)
    {
        if (_disposed || IsBusy)
            return;
        using var operation = new CancellationTokenSource();
        _operation = operation;
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _finished = finished;
        IsBusy = true;
        Error = null;
        Status = Strings.Maintenance_Working;
        Output.Clear();
        var progress = new Progress<string>(line =>
        {
            if (!_disposed && _operation == operation)
            {
                Output.Add(line);
                if (Output.Count > 10_000)
                    Output.RemoveAt(0);
            }
        });
        try
        {
            var target = current()?.Session.Settings ?? settings;
            using var transport = await ConnectionTransport.OpenAsync(target, operation.Token);
            await action(new FirebirdMaintenance(transport.Effective, AppContext.BaseDirectory), progress, operation.Token);
            Status = Strings.Maintenance_Finished;
        }
        catch (OperationCanceledException) { Status = Strings.Maintenance_Cancelled; }
        catch (Exception error) when (error is CoreException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Error = error.Message;
            Status = null;
        }
        finally
        {
            _operation = null;
            IsBusy = false;
            finished.SetResult();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _operation?.Cancel();
        settings.Password = "";
    }

    public async Task StopAsync()
    {
        _operation?.Cancel();
        if (_finished is { } finished)
            await finished.Task;
    }
}
