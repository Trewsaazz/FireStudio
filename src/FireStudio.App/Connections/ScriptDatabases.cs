using System.Globalization;
using System.IO;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Connections;

// A database a script moved to, and the name to show for it.
public sealed record ScriptDatabase(ActiveConnection Connection, string Name);

// CONNECT, CREATE DATABASE and DROP DATABASE for scripts, through the app's own connections.
public interface IScriptDatabases
{
    // Asks first; reuses an open connection to the same database and user, or a saved connection
    // (its remembered password when the script gives none); asks through the Connect dialog when a
    // remote password is missing. Null if declined. Throws CoreException when Firebird refuses.
    Task<ScriptDatabase?> ConnectAsync(ScriptConnectRequest request, CancellationToken ct);

    // Asks first, creates and connects, then offers to save the connection: "Save", "Save with
    // password", "Don't save" (a script's password is never saved silently). Null if declined.
    Task<ScriptDatabase?> CreateAsync(ScriptCreateRequest request, CancellationToken ct);

    // Asks for the database name to be typed; disconnects it everywhere in the app (other tabs are
    // asked through ConnectionManager's usual disconnect confirmation; false if any says no); drops
    // it through a fresh session with the same settings. On CoreException it reconnects the database
    // as it was (same saved id and production flag) and rethrows.
    Task<bool> DropAsync(ActiveConnection connection, string name, CancellationToken ct);
}

public sealed class ScriptDatabases(
    IDialogService dialogs,
    IDatabaseConnector connector,
    ConnectionManager connections,
    SavedConnections saved,
    ICredentialProtector protector) : IScriptDatabases
{
    public async Task<ScriptDatabase?> ConnectAsync(ScriptConnectRequest request, CancellationToken ct)
    {
        var user = EffectiveUser(request.User, request.Current);
        var targetText = FormatTarget(request.Location);
        if (dialogs.Choose(
                Strings.Script_ConnectTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.Script_ConnectPrompt, targetText, user),
                new DialogChoice(Strings.Script_ConnectChoice, DialogChoiceKind.Primary)) != 0)
            return null;

        if (connections.Connections.FirstOrDefault(c => Matches(request.Location, user, c.Session.Settings)) is { } open)
        {
            var savedForOpen = open.SavedConnectionId is { } id ? saved.Find(id) : null;
            return new ScriptDatabase(open, DisplayName(request.Location, savedForOpen));
        }

        var savedMatch = saved.Items.FirstOrDefault(s => Matches(request.Location, user, s));
        if (savedMatch is not null)
        {
            var role = request.Role ?? (string.IsNullOrEmpty(savedMatch.Role) ? null : savedMatch.Role);
            ConnectionSettings SavedSettings(string? password)
            {
                var settings = savedMatch.ToSettings(password ?? string.Empty, protector);
                settings.Role = role ?? string.Empty;
                settings.Charset = request.Charset;
                return settings;
            }
            if (request.Password is not null)
            {
                var session = await connector.ConnectAsync(SavedSettings(request.Password), ct);
                var active = connections.Add(session, savedMatch.Id, savedMatch.IsProduction, savedMatch.ColorTag, savedMatch.IsReadOnly);
                return new ScriptDatabase(active, savedMatch.Name);
            }

            if (savedMatch.ProtectedPassword is { } encrypted && protector.Unprotect(encrypted) is { } remembered)
            {
                var session = await connector.ConnectAsync(SavedSettings(remembered), ct);
                var active = connections.Add(session, savedMatch.Id, savedMatch.IsProduction, savedMatch.ColorTag, savedMatch.IsReadOnly);
                return new ScriptDatabase(active, savedMatch.Name);
            }

            if (request.Location.IsLocal)
            {
                var session = await connector.ConnectAsync(SavedSettings(null), ct);
                var active = connections.Add(session, savedMatch.Id, savedMatch.IsProduction, savedMatch.ColorTag, savedMatch.IsReadOnly);
                return new ScriptDatabase(active, savedMatch.Name);
            }

            if (dialogs.ShowConnectDialog(savedMatch, prefillIsSaved: true) is not { } savedResult)
                return null;
            if (savedResult.SavedAs is { } updated)
                saved.Update(updated);
            var updatedConnection = connections.Add(savedResult.Session, savedMatch.Id, (savedResult.SavedAs ?? savedMatch).IsProduction);
            return new ScriptDatabase(updatedConnection, (savedResult.SavedAs ?? savedMatch).Name);
        }

        if (!request.Location.IsLocal && request.Password is null)
        {
            var template = new SavedConnection
            {
                Name = DisplayName(request.Location, null),
                IsLocal = false,
                Host = request.Location.Host,
                Port = request.Location.Port,
                Database = request.Location.Database,
                User = user,
                Role = request.Role ?? string.Empty,
                Charset = request.Charset,
            };
            if (dialogs.ShowConnectDialog(template, prefillIsSaved: false) is not { } result)
                return null;
            if (result.SavedAs is { } savedAs)
                saved.Add(savedAs);
            var active = connections.Add(result.Session, result.SavedAs?.Id, result.SavedAs?.IsProduction == true);
            return new ScriptDatabase(active, result.SavedAs?.Name ?? template.Name);
        }

        var directSession = await connector.ConnectAsync(SettingsFrom(request.Location, user, request.Password, request.Role, request.Charset), ct);
        var directActive = connections.Add(directSession);
        return new ScriptDatabase(directActive, DisplayName(request.Location, null));
    }

    public async Task<ScriptDatabase?> CreateAsync(ScriptCreateRequest request, CancellationToken ct)
    {
        var user = EffectiveUser(request.User, request.Current);
        var targetText = FormatTarget(request.Location);
        if (dialogs.Choose(
                Strings.Script_CreateTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.Script_CreatePrompt, targetText, user),
                new DialogChoice(Strings.Script_CreateChoice, DialogChoiceKind.Primary)) != 0)
            return null;

        var settings = SettingsFrom(request.Location, user, request.Password, request.Role, request.Charset);
        var session = await connector.CreateDatabaseAsync(settings, request.PageSize, request.DefaultCharset, ct);

        var defaultName = DisplayName(request.Location, null);
        var saveChoice = dialogs.Choose(
            Strings.Script_SaveConnectionTitle,
            string.Format(CultureInfo.CurrentCulture, Strings.Script_SaveConnectionPrompt, defaultName),
            new DialogChoice(Strings.Script_SaveConnection, DialogChoiceKind.Primary),
            new DialogChoice(Strings.Script_SaveConnectionWithPassword),
            new DialogChoice(Strings.Script_DontSaveConnection));

        SavedConnection? savedAs = null;
        if (saveChoice is 0 or 1)
        {
            savedAs = new SavedConnection
            {
                Name = defaultName,
                IsLocal = request.Location.IsLocal,
                Host = request.Location.Host,
                Port = request.Location.Port,
                Database = request.Location.Database,
                User = user,
                Role = request.Role ?? string.Empty,
                Charset = request.Charset,
                ProtectedPassword = saveChoice == 1 && !string.IsNullOrEmpty(request.Password)
                    ? protector.Protect(request.Password)
                    : null,
            };
            saved.Add(savedAs);
        }

        var active = connections.Add(session, savedAs?.Id, isProduction: false);
        return new ScriptDatabase(active, savedAs?.Name ?? defaultName);
    }

    public async Task<bool> DropAsync(ActiveConnection connection, string name, CancellationToken ct)
    {
        if (!dialogs.ConfirmTyped(
                Strings.Script_DropTitle,
                string.Format(CultureInfo.CurrentCulture, Strings.Script_DropPrompt, name),
                name,
                Strings.Script_DropChoice))
            return false;

        var targetLocation = DatabaseLocation.Of(connection.Session.Settings);
        var matching = connections.Connections
            .Where(c => c == connection || DatabaseLocation.Of(c.Session.Settings).SameAs(targetLocation))
            .ToList();

        foreach (var open in matching)
        {
            if (connections.ConfirmDisconnect is { } confirm && !await confirm(open))
                return false;
        }

        var settings = connection.Session.Settings;
        var savedId = connection.SavedConnectionId;
        var isProduction = connection.IsProduction;

        foreach (var open in matching)
        {
            connections.Disconnect(open);
            await open.Editor.Closed;
            await open.Checker.WhenClosed;
        }

        IDatabaseSession? dropSession = null;
        try
        {
            dropSession = await connector.ConnectAsync(settings, ct);
            await dropSession.DropDatabaseAsync(ct);
            dropSession.Dispose();
            return true;
        }
        catch (CoreException)
        {
            dropSession?.Dispose();
            var restored = await connector.ConnectAsync(settings, CancellationToken.None);
            connections.Add(restored, savedId, isProduction);
            throw;
        }
    }

    private static string EffectiveUser(string? user, IScriptConnection? current) =>
        !string.IsNullOrWhiteSpace(user) ? user
        : current?.Settings.User is { Length: > 0 } currentUser ? currentUser
        : "SYSDBA";

    private static string FormatTarget(DatabaseLocation location) =>
        location.IsLocal ? location.Database : $"{location.Host}:{location.Database}";

    private static string DisplayName(DatabaseLocation location, SavedConnection? saved)
    {
        if (saved is not null)
            return saved.Name;
        var stem = Path.GetFileNameWithoutExtension(location.Database);
        return string.IsNullOrEmpty(stem) ? location.Database : stem;
    }

    private static bool Matches(DatabaseLocation location, string user, ConnectionSettings settings) =>
        location.SameAs(DatabaseLocation.Of(settings))
        && string.Equals(user, settings.User, StringComparison.OrdinalIgnoreCase);

    private static bool Matches(DatabaseLocation location, string user, SavedConnection saved) =>
        location.SameAs(new DatabaseLocation(saved.IsLocal ? string.Empty : saved.Host, saved.Port, saved.Database))
        && string.Equals(user, saved.User, StringComparison.OrdinalIgnoreCase);

    private static ConnectionSettings SettingsFrom(
        DatabaseLocation location, string user, string? password, string? role, string charset) => new()
    {
        Host = location.Host,
        Port = location.Port,
        Database = location.Database,
        User = user,
        Password = password ?? string.Empty,
        Role = role ?? string.Empty,
        Charset = charset,
    };
}
