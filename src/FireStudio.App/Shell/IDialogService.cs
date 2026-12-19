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

namespace FireStudio.App.Shell;

// What the Connect dialog produced: the open session and, if anything should be remembered, the
// saved connection to add (new) or update (same Id as the one the dialog was opened for).
public sealed record ConnectResult(IDatabaseSession Session, SavedConnection? SavedAs);

// How a DialogChoice's button looks: Primary is the default (Enter); Danger is filled with the
// error colour, for the final confirmation of something that cannot be undone, and is never the default.
public enum DialogChoiceKind
{
    Normal,
    Primary,
    Danger,
}

public sealed record DialogChoice(string Label, DialogChoiceKind Kind = DialogChoiceKind.Normal);

// Opens dialogs on behalf of view models, which must not reference windows directly.
public interface IDialogService
{
    // Shows the Connect dialog, optionally showing why an earlier attempt failed. With a prefill, the
    // form starts with its details: as that saved connection (prefillIsSaved), or as a template for a
    // new one. Returns null if the user cancelled.
    ConnectResult? ShowConnectDialog(SavedConnection? prefill, string? error = null, bool prefillIsSaved = true);

    void ShowConnectionManager(ConnectionManagerViewModel manager);

    // Asks a yes/no question, e.g. before discarding unsaved changes. True means yes.
    bool Confirm(string title, string message);

    // Asks the user to pick one of the choices, or Cancel (which is always offered, and is what Esc
    // and closing the dialog mean). Returns the index of the choice, or null for Cancel.
    int? Choose(string title, string message, params IReadOnlyList<DialogChoice> choices);

    // Asks for something that cannot be undone by having the user type expected (e.g. a database's
    // name); the Danger button is enabled only when the text matches exactly.
    bool ConfirmTyped(string title, string message, string expected, string confirmLabel);

    // Shows the Preferences window (its changes apply as they are made).
    void ShowPreferences(PreferencesViewModel preferences);

    // Shows the dialog that starts a debug run: parameter values, what a rollback cannot undo, options. True when the
    // user chose Start.
    bool ShowDebugLaunch(DebugLaunchViewModel launch);

    // Edits a breakpoint's enabled state, condition, hit count and log message. Null when cancelled.
    Breakpoint? EditBreakpoint(Breakpoint current, int line) => null;

    // Asks for a replacement variable value to re-run with at the given hit and line. Null when cancelled.
    (string Value, bool IsNull)? PromptSetValue(string variableName, string typeName, string currentValue, int hitNumber, int line) => null;

    // Shows the generated instrumented EXECUTE BLOCK SQL in a read-only copyable dialog.
    void ShowGeneratedSql(string title, string sql) { }

    IReadOnlyDictionary<string, SqlParameterValue>? PromptSqlParameters(IReadOnlyList<SqlParameterInput> parameters) => null;

    void ShowExecutionPlan(ExecutionPlanViewModel plan);

    void ShowMetadata(MetadataViewModel preview);

    void CopyText(string text);

    void ShowMetadataSearch(MetadataSearchViewModel search);

    // Shows the blob viewer/editor. True when closed with OK after a change.
    bool ShowBlobEditor(BlobEditorViewModel editor);

    // Asks for a file to read, of the types in filter (an OpenFileDialog filter; all files when
    // null). Null if cancelled.
    string? PickFileToOpen(string title, string? filter = null);

    // Asks where to save a file, suggesting a name. Null if cancelled.
    string? PickFileToSave(string title, string suggestedName, string? filter = null);

    // Asks the user to choose a folder. Null if cancelled.
    string? PickFolder(string title, string? initialDirectory = null) => null;

    SaveQueryResult? ShowSaveQuery(SaveQueryRequest request) => null;

    bool ShowSharedLibraries(SharedLibrariesDialogViewModel model) => false;

    SavedQueryRevision? ShowQueryRevisions(string title, string currentSql, IReadOnlyList<SavedQueryRevision> revisions) => null;

    IReadOnlyList<ActiveConnection>? PickMultiDbConnections(string queryTitle, IReadOnlyList<ActiveConnection> connected) => null;

    void ShowSetupWizard(SettingsStore settings) { }

    void ShowResultSetCompare(IReadOnlyList<ScriptResultTab> tabs, ScriptResultTab? left = null, ScriptResultTab? right = null) { }

    void ShowDataPump(DataPumpViewModel model) { }

    void ShowObjectHistory(ObjectHistoryViewModel history) { }

    void ShowSqlCompare(SqlTextCompareViewModel compare) { }
}
