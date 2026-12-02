using FireStudio.App.Connections;
using FireStudio.App.Features.BlobEditor;

namespace FireStudio.App.Shell;

// What the Connect dialog produced: the open session and, if anything should be remembered, the
// saved connection to add (new) or update (same Id as the one the dialog was opened for).
public sealed record ConnectResult(IDatabaseSession Session, SavedConnection? SavedAs);

// Opens dialogs on behalf of view models, which must not reference windows directly.
public interface IDialogService
{
    // Shows the Connect dialog, optionally showing why an earlier attempt failed. With a prefill, the
    // form starts with its details: as that saved connection (prefillIsSaved), or as a template for a
    // new one. Returns null if the user cancelled.
    ConnectResult? ShowConnectDialog(SavedConnection? prefill, string? error = null, bool prefillIsSaved = true);

    // Asks a yes/no question, e.g. before discarding unsaved changes. True means yes.
    bool Confirm(string title, string message);

    // Shows the blob viewer/editor. True when closed with OK after a change.
    bool ShowBlobEditor(BlobEditorViewModel editor);

    // Asks for a file to read, of the types in filter (an OpenFileDialog filter; all files when
    // null). Null if cancelled.
    string? PickFileToOpen(string title, string? filter = null);

    // Asks where to save a file, suggesting a name. Null if cancelled.
    string? PickFileToSave(string title, string suggestedName, string? filter = null);
}
