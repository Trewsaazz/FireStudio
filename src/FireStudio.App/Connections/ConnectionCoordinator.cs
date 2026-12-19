using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Connections;

// The "connect" workflows shared by the menu and the explorer: ask for details, open the session,
// remember it (and its password, encrypted) if the user chose to.
public sealed class ConnectionCoordinator(
    IDialogService dialogs,
    IDatabaseConnector connector,
    ICredentialProtector protector,
    ConnectionManager connections,
    SavedConnections saved)
{
    private readonly HashSet<Guid> _connecting = [];

    // Connects to a database the user enters in the Connect dialog. Returns null if cancelled.
    public ActiveConnection? ConnectNew() => ConnectThroughDialog(template: null);

    // Opens a local .fdb file in the Connect dialog, pre-filled in local mode. Returns null if cancelled.
    public ActiveConnection? ConnectLocalFile(string databasePath) =>
        ConnectThroughDialog(new SavedConnection
        {
            Name = System.IO.Path.GetFileNameWithoutExtension(databasePath),
            IsLocal = true,
            Database = databasePath,
        });

    // Reconnects to a recently used database: through its saved connection if it still exists,
    // otherwise through the Connect dialog pre-filled with its details.
    public async Task<ActiveConnection?> ConnectRecentAsync(RecentConnection recent)
    {
        if (recent.SavedConnectionId is { } id && saved.Find(id) is { } savedConnection)
            return await ConnectAsync(savedConnection);

        return ConnectThroughDialog(recent.ToTemplate());
    }

    private ActiveConnection? ConnectThroughDialog(SavedConnection? template)
    {
        if (dialogs.ShowConnectDialog(template, prefillIsSaved: false) is not { } result)
            return null;

        if (result.SavedAs is { } savedAs)
            saved.Add(savedAs);

        return connections.Add(result.Session, result.SavedAs?.Id, result.SavedAs?.IsProduction == true, result.SavedAs?.ColorTag, result.SavedAs?.IsReadOnly ?? result.Session.Settings.ReadOnly);
    }

    // Connects to a saved database. With a remembered password it connects straight away; otherwise,
    // or if that password no longer works, it asks through the Connect dialog.
    // Returns the existing connection if it is already open, or null if cancelled.
    public async Task<ActiveConnection?> ConnectAsync(SavedConnection connection)
    {
        if (connections.FindBySavedConnection(connection.Id) is { } existing)
            return existing;

        // Ignore a second request (e.g. a double double-click) while the first is still connecting.
        if (!_connecting.Add(connection.Id))
            return null;

        try
        {
            string? error = null;
            if (connection.ProtectedPassword is { } protectedPassword && protector.Unprotect(protectedPassword) is { } password)
            {
                try
                {
                    var session = await connector.ConnectAsync(connection.ToSettings(password));
                    return connections.Add(session, connection.Id, connection.IsProduction, connection.ColorTag, connection.IsReadOnly);
                }
                catch (CoreException ex)
                {
                    // E.g. the password was changed on the server: let the user fix it.
                    error = ex.Message;
                }
            }

            if (dialogs.ShowConnectDialog(connection, error) is not { } result)
                return null;

            if (result.SavedAs is { } updated)
                saved.Update(updated);

            var effective = result.SavedAs ?? connection;
            return connections.Add(result.Session, connection.Id, effective.IsProduction, effective.ColorTag, effective.IsReadOnly);
        }
        finally
        {
            _connecting.Remove(connection.Id);
        }
    }

    // Services and offline maintenance can use the registration without opening the database.
    internal ConnectionSettings MaintenanceSettings(SavedConnection connection) =>
        connection.ToSettings(connection.ProtectedPassword is { } encrypted ? protector.Unprotect(encrypted) ?? "" : "");

    // Removes the remembered password of a saved connection.
    public void ForgetPassword(SavedConnection connection)
    {
        if (connection.HasSavedPassword)
            saved.Update(connection with { ProtectedPassword = null });
    }

    // Marks a saved database as production (or not), and its open connection with it.
    public void SetProduction(SavedConnection connection, bool isProduction)
    {
        if (connection.IsProduction != isProduction)
            saved.Update(connection with { IsProduction = isProduction });
        if (connections.FindBySavedConnection(connection.Id) is { } open)
            open.IsProduction = isProduction;
    }

    public void SetColorTag(SavedConnection connection, string? colorTag)
    {
        var normalized = string.IsNullOrWhiteSpace(colorTag) ? null : colorTag;
        if (!string.Equals(connection.ColorTag, normalized, StringComparison.Ordinal))
            saved.Update(connection with { ColorTag = normalized });
        if (connections.FindBySavedConnection(connection.Id) is { } open)
            open.ColorTag = normalized;
    }

    public void SetReadOnly(SavedConnection connection, bool isReadOnly)
    {
        if (connection.IsReadOnly != isReadOnly)
            saved.Update(connection with { IsReadOnly = isReadOnly });
        if (connections.FindBySavedConnection(connection.Id) is { } open)
            open.IsReadOnly = isReadOnly;
    }
}
