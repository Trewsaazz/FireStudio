using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Shell;

/// <summary>
/// Placeholder document for a restored table data grid or object editor waiting for its database to connect.
/// </summary>
public sealed partial class PendingWorkspaceTabViewModel : DocumentViewModel
{
    private readonly Func<Task> _connectAsync;

    public PendingWorkspaceTabViewModel(WorkspaceTabState state, Func<Task> connectAsync)
        : base(ContentIdFor(state), TitleFor(state))
    {
        State = state;
        _connectAsync = connectAsync;
        IsPinned = state.IsPinned;
    }

    public WorkspaceTabState State { get; }

    public override DocumentIcon Icon => State.Kind == WorkspaceTabKind.TableData
        ? DocumentIcon.Table
        : ObjectEditorViewModel.IconFor(State.ObjectType);

    public string Subtitle => string.Format(
        CultureInfo.CurrentCulture,
        Strings.Workspace_PendingMessage,
        State.Target.DatabaseName);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    public partial bool IsConnecting { get; private set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    private bool CanConnect() => !IsConnecting;

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ConnectAsync()
    {
        IsConnecting = true;
        ErrorMessage = null;
        try
        {
            await _connectAsync();
        }
        catch (CoreException ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsConnecting = false;
        }
    }

    private static string ContentIdFor(WorkspaceTabState state)
    {
        var db = state.Target.SavedConnectionId?.ToString("N")
            ?? $"{state.Target.Host}:{state.Target.Port}:{state.Target.Database}";
        return $"pending:{state.Kind}:{db}:{state.ObjectType}:{state.ObjectName}";
    }

    private static string TitleFor(WorkspaceTabState state) =>
        state.Kind == WorkspaceTabKind.TableData
            ? $"{state.ObjectName} ({state.Target.DatabaseName})"
            : ObjectEditorViewModel.TitleFor(state.Target.DatabaseName, state.ObjectType, state.ObjectName);
}
