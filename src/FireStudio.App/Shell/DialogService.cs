using System.Windows;
using FireStudio.App.Connections;
using FireStudio.App.Features.BlobEditor;
using FireStudio.App.Features.Connect;
using FireStudio.App.Features.DataTransfer;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Metadata;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.SavedQueries;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Features.Welcome;
using FireStudio.App.Resources;
using FireStudio.App.Theming;
using Microsoft.Win32;

namespace FireStudio.App.Shell;

public sealed class DialogService(IDatabaseConnector connector, ICredentialProtector protector, IThemeService themes) : IDialogService
{
    public ConnectResult? ShowConnectDialog(SavedConnection? prefill, string? error = null, bool prefillIsSaved = true)
    {
        var viewModel = new ConnectDialogViewModel(connector, protector);
        if (prefill is not null)
            viewModel.LoadFrom(prefill, prefillIsSaved);
        viewModel.ErrorMessage = error;

        var dialog = new ConnectDialog(viewModel) { Owner = Application.Current.MainWindow };
        if (dialog.ShowDialog() != true || viewModel.Session is null)
            return null;

        return new ConnectResult(viewModel.Session, viewModel.CreateSavedConnection());
    }

    public void ShowPreferences(PreferencesViewModel preferences) =>
        new PreferencesDialog(preferences, themes) { Owner = Application.Current.MainWindow }.ShowDialog();

    public void ShowConnectionManager(ConnectionManagerViewModel manager) =>
        new ConnectionManagerDialog(manager) { Owner = Application.Current.MainWindow }.ShowDialog();

    public bool ShowDebugLaunch(DebugLaunchViewModel launch) =>
        new DebugLaunchDialog(launch) { Owner = Application.Current.MainWindow }.ShowDialog() == true;

    public Breakpoint? EditBreakpoint(Breakpoint current, int line)
    {
        var dialog = new BreakpointDialog(current, line) { Owner = Application.Current?.MainWindow };
        return dialog.ShowDialog() == true ? dialog.Result : null;
    }

    public (string Value, bool IsNull)? PromptSetValue(string variableName, string typeName, string currentValue, int hitNumber, int line)
    {
        var dialog = new SetValueDialog(variableName, typeName, currentValue, hitNumber, line) { Owner = Application.Current?.MainWindow };
        return dialog.ShowDialog() == true ? dialog.Result : null;
    }

    public void ShowGeneratedSql(string title, string sql) =>
        new GeneratedSqlDialog(title, sql) { Owner = Application.Current?.MainWindow }.ShowDialog();

    public IReadOnlyDictionary<string, SqlParameterValue>? PromptSqlParameters(IReadOnlyList<SqlParameterInput> parameters)
    {
        var dialog = new ParameterPromptDialog(parameters) { Owner = Application.Current?.MainWindow };
        return dialog.ShowDialog() == true ? dialog.Result : null;
    }

    public void ShowExecutionPlan(ExecutionPlanViewModel plan) =>
        new ExecutionPlanDialog(plan) { Owner = Application.Current?.MainWindow }.ShowDialog();

    public void ShowMetadata(MetadataViewModel preview) =>
        new MetadataDialog(preview) { Owner = Application.Current?.MainWindow }.ShowDialog();

    public void CopyText(string text) => Clipboard.SetText(text);

    public void ShowMetadataSearch(MetadataSearchViewModel search) =>
        new MetadataSearchDialog(search) { Owner = Application.Current?.MainWindow }.ShowDialog();

    public bool ShowBlobEditor(BlobEditorViewModel editor) =>
        new BlobEditorDialog(editor) { Owner = Application.Current.MainWindow }.ShowDialog() == true;

    public string? PickFileToOpen(string title, string? filter = null)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter ?? Strings.Blob_FileFilter, CheckFileExists = true };
        return dialog.ShowDialog(Application.Current.MainWindow) == true ? dialog.FileName : null;
    }

    public string? PickFileToSave(string title, string suggestedName, string? filter = null)
    {
        var dialog = new SaveFileDialog { Title = title, Filter = filter ?? Strings.Blob_FileFilter, FileName = suggestedName };
        var owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? Application.Current.MainWindow;
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    public string? PickFolder(string title, string? initialDirectory = null)
    {
        var dialog = new OpenFolderDialog { Title = title, InitialDirectory = initialDirectory ?? string.Empty };
        var owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? Application.Current.MainWindow;
        return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
    }

    public SaveQueryResult? ShowSaveQuery(SaveQueryRequest request)
    {
        var dialog = new SaveQueryDialog(request) { Owner = Application.Current?.MainWindow };
        return dialog.ShowDialog() == true ? dialog.Result : null;
    }

    public bool ShowSharedLibraries(SharedLibrariesDialogViewModel model) =>
        new SharedLibrariesDialog(model) { Owner = Application.Current?.MainWindow }.ShowDialog() == true;

    public SavedQueryRevision? ShowQueryRevisions(string title, string currentSql, IReadOnlyList<SavedQueryRevision> revisions)
    {
        var dialog = new SavedQueryRevisionDialog(title, currentSql, revisions) { Owner = Application.Current?.MainWindow };
        return dialog.ShowDialog() == true ? dialog.RestoredRevision : null;
    }

    public IReadOnlyList<ActiveConnection>? PickMultiDbConnections(string queryTitle, IReadOnlyList<ActiveConnection> connected)
    {
        var dialog = new MultiDbRunDialog(queryTitle, connected) { Owner = Application.Current?.MainWindow };
        return dialog.ShowDialog() == true ? dialog.SelectedConnections : null;
    }

    public void ShowSetupWizard(SettingsStore settings)
    {
        var wizard = new StartupWelcomeWindow(settings) { Owner = Application.Current?.MainWindow };
        wizard.ShowDialog();
    }

    public void ShowResultSetCompare(IReadOnlyList<ScriptResultTab> tabs, ScriptResultTab? left = null, ScriptResultTab? right = null)
    {
        var dialog = new ResultSetCompareDialog(new ResultSetCompareViewModel(tabs, left, right))
        {
            Owner = Application.Current?.MainWindow,
        };
        dialog.ShowDialog();
    }

    public void ShowDataPump(DataPumpViewModel model)
    {
        var dialog = new DataPumpDialog(model)
        {
            Owner = Application.Current?.MainWindow,
        };
        dialog.ShowDialog();
    }

    public void ShowObjectHistory(ObjectHistoryViewModel history)
    {
        var dialog = new ObjectHistoryDialog(history)
        {
            Owner = Application.Current?.MainWindow,
        };
        dialog.ShowDialog();
    }

    public void ShowSqlCompare(SqlTextCompareViewModel compare)
    {
        var dialog = new SqlTextCompareDialog(compare)
        {
            Owner = Application.Current?.MainWindow,
        };
        dialog.ShowDialog();
    }

    public int? Choose(string title, string message, params IReadOnlyList<DialogChoice> choices)
    {
        var dialog = new ChoiceDialog(title, message, choices) { Owner = Application.Current?.MainWindow };
        dialog.ShowDialog();
        return dialog.Chosen;
    }

    public bool Confirm(string title, string message)
    {
        var dialog = new ChoiceDialog(title, message, [new DialogChoice(Strings.Common_Yes, DialogChoiceKind.Danger)], Strings.Common_No)
        {
            Owner = Application.Current?.MainWindow,
        };
        dialog.ShowDialog();
        return dialog.Chosen == 0;
    }

    public bool ConfirmTyped(string title, string message, string expected, string confirmLabel)
    {
        var dialog = new ChoiceDialog(title, message, [new DialogChoice(confirmLabel, DialogChoiceKind.Danger)], expectedToType: expected)
        {
            Owner = Application.Current?.MainWindow,
        };
        dialog.ShowDialog();
        return dialog.Chosen == 0;
    }
}
