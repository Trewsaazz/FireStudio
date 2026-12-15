using FireStudio.App.Features.ObjectEditor;

namespace FireStudio.App.Features.Security;

internal static class SecuritySql
{
    internal static string? Account(SecurityPrincipal? original, string name, string plugin, string first,
        string middle, string last, bool active, bool administrator, string? password)
    {
        name = original?.Name ?? Ddl.StoredName(name);
        if (name.Length == 0 || (original is null && string.IsNullOrEmpty(password)))
            return null;

        var clauses = new List<string>();
        if (!string.IsNullOrEmpty(password))
            clauses.Add($"password {Ddl.Literal(password)}");
        AddName("firstname", first, original?.First);
        AddName("middlename", middle, original?.Middle);
        AddName("lastname", last, original?.Last);
        if (active != (original?.Active ?? true))
            clauses.Add(active ? "active" : "inactive");
        if (administrator != (original?.Administrator ?? false))
            clauses.Add(administrator ? "grant admin role" : "revoke admin role");
        if (clauses.Count == 0)
            return null;

        return $"{(original is null ? "create" : "alter")} user {Ddl.Quote(name)} {string.Join(" ", clauses)}" +
            Plugin(original?.Plugin ?? plugin.Trim());

        void AddName(string keyword, string value, string? previous)
        {
            if (value != (previous ?? ""))
                clauses.Add($"{keyword} {Ddl.Literal(value)}");
        }
    }

    internal static string DropAccount(SecurityPrincipal account) =>
        $"drop user {Ddl.Quote(account.Name)}{Plugin(account.Plugin)}";

    private static string Plugin(string name) => name.Length > 0 ? $" using plugin {Ddl.Quote(name)}" : "";

    internal static IReadOnlyList<string> SaveRole(SecurityPrincipal? original, string name, string comment,
        IReadOnlyList<string> systemPrivileges)
    {
        var stored = original?.Name ?? Ddl.StoredName(name);
        if (stored.Length == 0)
            return [];
        var quoted = Ddl.Quote(stored);
        var systemClause = systemPrivileges.Count > 0
            ? "set system privileges to " + string.Join(", ", systemPrivileges) : "drop system privileges";
        var changes = new List<string>();
        if (original is null)
            changes.Add($"create role {quoted}" + (systemPrivileges.Count > 0 ? " " + systemClause : ""));
        else if (!(original.SystemPrivileges ?? []).ToHashSet(StringComparer.Ordinal).SetEquals(systemPrivileges))
            changes.Add($"alter role {quoted} {systemClause}");
        if (comment != (original?.Comment ?? ""))
            changes.Add(Ddl.Comment("role", stored, comment));
        return changes;
    }

    internal static string? Grant(SecurityPrincipal recipient, SecurityTarget target, string privilege,
        string? column, bool option, bool defaultRole)
    {
        if (!target.Privileges.Contains(privilege))
            return null;
        if (target.Type == 13)
            return $"grant {(defaultRole ? "default " : "")}{Ddl.Quote(target.Name)} to {recipient.Recipient}"
                + (option ? " with admin option" : "");
        var scope = target.Type >= 21 ? DdlScope(target.Type, privilege) :
            ObjectScope(target.Type, target.Name, privilege, column);
        return scope is null ? null : $"grant {scope} to {recipient.Recipient}" + (option ? " with grant option" : "");
    }

    internal static string? Revoke(SecurityGrant grant, string currentUser, bool optionOnly = false, bool defaultOnly = false)
    {
        var recipient = new SecurityPrincipal(grant.Grantee, grant.GranteeKind);
        var scope = grant.IsMembership ? Ddl.Quote(grant.Object) : grant.ObjectType >= 21
            ? DdlScope(grant.ObjectType, grant.Privilege) : ObjectScope(grant.ObjectType, grant.Object, grant.Privilege, grant.Field);
        if (scope is null)
            return null;
        var prefix = optionOnly ? (grant.IsMembership ? "admin option for " : "grant option for ") : defaultOnly ? "default " : "";
        var grantor = grant.Grantor.Length > 0 && !string.Equals(grant.Grantor, currentUser, StringComparison.Ordinal)
            ? $" granted by {Ddl.Quote(grant.Grantor)}" : "";
        return $"revoke {prefix}{scope} from {recipient.Recipient}{grantor}";
    }

    private static string? ObjectScope(int type, string name, string privilege, string? column)
    {
        if (type is 0 or 1 && SecurityCatalog.TablePrivileges.Contains(privilege))
        {
            // Firebird uses ON [TABLE] for both tables and views.
            var field = !string.IsNullOrEmpty(column) && SecurityCatalog.ColumnPrivileges.Contains(privilege)
                ? $" ({Ddl.Quote(column)})" : "";
            if (!string.IsNullOrEmpty(column) && field.Length == 0)
                return null;
            return $"{privilege}{field} on {Ddl.Quote(name)}";
        }
        var keyword = SecurityCatalog.ObjectKeyword(type);
        var expected = type is 7 or 14 ? "USAGE" : "EXECUTE";
        return keyword is not null && privilege == expected ? $"{privilege} on {keyword} {Ddl.Quote(name)}" : null;
    }

    private static string? DdlScope(int type, string privilege)
    {
        var kind = SecurityCatalog.DdlKind(type);
        if (kind is null || privilege is not ("CREATE" or "ALTER" or "DROP" or "ALL"))
            return null;
        return $"{privilege}{(type != 21 && (privilege is "ALTER" or "DROP") ? " ANY" : "")} {kind}";
    }
}
