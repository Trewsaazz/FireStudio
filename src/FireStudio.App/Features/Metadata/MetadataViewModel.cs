using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Metadata;

public sealed partial class MetadataViewModel(IDialogService dialogs, IDatabaseSession session, string name, DatabaseObjectType? type) : ObservableObject, IDisposable
{
    private readonly CancellationTokenSource _stop = new();

    public string Title { get; } = string.Format(CultureInfo.CurrentCulture, Strings.Metadata_Title, name);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveAsCommand))]
    public partial string? Sql { get; private set; }

    [ObservableProperty]
    public partial string? Status { get; private set; } = Strings.Metadata_Loading;

    [ObservableProperty]
    public partial string? Error { get; private set; }

    internal async Task LoadAsync()
    {
        var token = _stop.Token;
        try
        {
            var sql = await session.ExtractMetadataAsync(token);
            if (type is { } objectType)
                sql = await Task.Run(() => MetadataScript.ForObject(sql, objectType, name, token), token);
            token.ThrowIfCancellationRequested();
            Sql = sql;
            Status = null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CoreException)
        {
            if (!token.IsCancellationRequested)
            {
                Status = null;
                Error = ex.Message;
            }
        }
    }

    internal void Cancel()
    {
        _stop.Cancel();
        Sql = null;
        Error = null;
        Status = Strings.Metadata_Cancelled;
    }

    private bool CanSaveAs() => !string.IsNullOrEmpty(Sql);

    [RelayCommand(CanExecute = nameof(CanSaveAs))]
    private async Task SaveAsAsync()
    {
        var token = _stop.Token;
        if (Sql is not { Length: > 0 } sql || token.IsCancellationRequested ||
            dialogs.PickFileToSave(Strings.Metadata_SaveTitle, "metadata.sql", Strings.SqlEditor_FileFilter) is not { } path)
            return;

        var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".firestudio-{Guid.NewGuid():N}.tmp");
        Error = null;
        try
        {
            await File.WriteAllTextAsync(temporary, sql, token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
            Status = Strings.Metadata_Saved;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!token.IsCancellationRequested)
                Error = ex.Message;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Dispose() => _stop.Dispose();
}
