using FireStudio.App.Connections;

namespace FireStudio.App.Shell;

// A document that works on one open database; the shell closes it when that database disconnects.
public interface IDatabaseDocument
{
    ActiveConnection Connection { get; }

    // Whether closing would lose work the user has not applied or committed.
    bool HasChanges { get; }
}
