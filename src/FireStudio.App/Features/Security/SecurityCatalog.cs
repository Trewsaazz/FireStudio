using System.Globalization;
using FireStudio.App.Connections;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Security;

public enum PrincipalKind { User, Role, Public }

public sealed record SecurityPrincipal(
    string Name, PrincipalKind Kind, string Plugin = "", string First = "", string Middle = "", string Last = "",
    bool Active = true, bool Administrator = false, string Comment = "", string Owner = "", bool IsSystem = false,
    IReadOnlyList<string>? SystemPrivileges = null)
{
    public string Label => Plugin.Length == 0 ? Name : $"{Name} · {Plugin}";
    public string KindLabel => Kind switch
    {
        PrincipalKind.Role => Strings.Security_Role,
        PrincipalKind.Public => Strings.Security_Public,
        _ => Strings.Security_User
    };
    public bool CanEditAccount => Kind == PrincipalKind.User && Plugin.Length > 0;
    internal (PrincipalKind, string) Key => (Kind, Name);
    internal string Recipient => Kind switch
    {
        PrincipalKind.Public => "public",
        PrincipalKind.Role => $"role {Ddl.Quote(Name)}",
        _ => $"user {Ddl.Quote(Name)}"
    };
}

public sealed record SecurityGrant(
    string Grantee, PrincipalKind GranteeKind, string Grantor, string Code, string Object, string Field, int ObjectType, int Option)
{
    public bool IsMembership => Code == "M";
    public bool IsDefaultRole => IsMembership && Field == "D";
    public bool HasOption => Option != 0;
    public string Privilege => Code switch
    {
        "A" => "ALL", "S" => "SELECT", "I" => "INSERT", "D" => "DELETE", "R" => "REFERENCES",
        "U" => "UPDATE", "X" => "EXECUTE", "G" => "USAGE", "M" => Strings.Security_Member,
        "C" => "CREATE", "L" => "ALTER", "O" or "0" => "DROP", _ => Code
    };
    public string Scope => ObjectType == 21 ? "DATABASE" : IsMembership || Field.Length == 0 ? Object : $"{Object}.{Field}";
    public string Options => (HasOption, IsDefaultRole) switch
    {
        (true, true) => Strings.Security_DefaultAndAdmin,
        (_, true) => Strings.Security_DefaultRole,
        (true, _) => IsMembership ? Strings.Security_AdminOption : Strings.Security_GrantOption,
        _ => ""
    };
    internal (PrincipalKind, string) Recipient => (GranteeKind, Grantee);
}

public sealed record SecurityTarget(string Name, string Keyword, int Type, IReadOnlyList<string> Privileges)
{
    public string Label => $"{Name} · {Keyword}";
}

public sealed record SecurityMapNode(string Name, string Relationship, IReadOnlyList<SecurityMapNode> Children);
public sealed record PrincipalPermissions(IReadOnlyList<SecurityGrant> Rows, IReadOnlyList<SecurityMapNode> Map);

internal sealed class SecurityCatalog
{
    internal static readonly string[] TablePrivileges = ["SELECT", "INSERT", "UPDATE", "DELETE", "REFERENCES", "ALL"];
    internal static readonly string[] ColumnPrivileges = ["UPDATE", "REFERENCES"];
    private static readonly string[] DdlKinds =
    [
        "DATABASE", "TABLE", "VIEW", "PROCEDURE", "FUNCTION", "PACKAGE", "SEQUENCE",
        "DOMAIN", "EXCEPTION", "ROLE", "CHARACTER SET", "COLLATION", "FILTER"
    ];
    // Firebird stores bit 0 as the reserved privilege.
    internal static readonly string[] SystemPrivilegeNames =
    [
        "", "USER_MANAGEMENT", "READ_RAW_PAGES", "CREATE_USER_TYPES", "USE_NBACKUP_UTILITY", "CHANGE_SHUTDOWN_MODE",
        "TRACE_ANY_ATTACHMENT", "MONITOR_ANY_ATTACHMENT", "ACCESS_SHUTDOWN_DATABASE", "CREATE_DATABASE", "DROP_DATABASE",
        "USE_GBAK_UTILITY", "USE_GSTAT_UTILITY", "USE_GFIX_UTILITY", "IGNORE_DB_TRIGGERS", "CHANGE_HEADER_SETTINGS",
        "SELECT_ANY_OBJECT_IN_DATABASE", "ACCESS_ANY_OBJECT_IN_DATABASE", "MODIFY_ANY_OBJECT_IN_DATABASE",
        "CHANGE_MAPPING_RULES", "USE_GRANTED_BY_CLAUSE", "GRANT_REVOKE_ON_ANY_OBJECT", "GRANT_REVOKE_ANY_DDL_RIGHT",
        "CREATE_PRIVILEGED_ROLES", "GET_DBCRYPT_INFO", "MODIFY_EXT_CONN_POOL", "REPLICATE_INTO_DATABASE",
        "PROFILE_ANY_ATTACHMENT"
    ];

    private const string AccountsQuery = """
        select SEC$USER_NAME, SEC$PLUGIN, SEC$FIRST_NAME, SEC$MIDDLE_NAME, SEC$LAST_NAME, SEC$ACTIVE, SEC$ADMIN
        from SEC$USERS order by SEC$USER_NAME, SEC$PLUGIN
        """;
    private const string GrantsQuery = """
        select RDB$USER, RDB$USER_TYPE, RDB$GRANTOR, RDB$PRIVILEGE, RDB$RELATION_NAME,
               RDB$FIELD_NAME, RDB$OBJECT_TYPE, RDB$GRANT_OPTION
        from RDB$USER_PRIVILEGES
        where RDB$USER_TYPE in (8, 13)
        order by RDB$USER, RDB$RELATION_NAME, RDB$PRIVILEGE, RDB$FIELD_NAME, RDB$GRANTOR
        """;
    private const string ObjectsQuery = """
        select RDB$RELATION_NAME, case when RDB$VIEW_BLR is null then 0 else 1 end from RDB$RELATIONS
          where coalesce(RDB$SYSTEM_FLAG, 0) = 0
        union all select RDB$PROCEDURE_NAME, 5 from RDB$PROCEDURES
          where coalesce(RDB$SYSTEM_FLAG, 0) = 0 and RDB$PACKAGE_NAME is null
        union all select RDB$FUNCTION_NAME, 15 from RDB$FUNCTIONS
          where coalesce(RDB$SYSTEM_FLAG, 0) = 0 and RDB$PACKAGE_NAME is null
        union all select RDB$PACKAGE_NAME, 18 from RDB$PACKAGES where coalesce(RDB$SYSTEM_FLAG, 0) = 0
        union all select RDB$EXCEPTION_NAME, 7 from RDB$EXCEPTIONS where coalesce(RDB$SYSTEM_FLAG, 0) = 0
        union all select RDB$GENERATOR_NAME, 14 from RDB$GENERATORS where coalesce(RDB$SYSTEM_FLAG, 0) = 0
        """;

    public IReadOnlyList<SecurityPrincipal> Principals { get; private init; } = [];
    public IReadOnlyList<SecurityGrant> Grants { get; private init; } = [];
    public IReadOnlyList<SecurityTarget> Targets { get; private init; } = [];
    public string? AccountsError { get; private init; }
    public bool SupportsCumulativeRoles { get; private init; }
    public bool SupportsSystemPrivileges { get; private init; }
    public bool SupportsProfiling { get; private init; }

    internal static async Task<SecurityCatalog> LoadAsync(IDatabaseSession session, CancellationToken token)
    {
        IReadOnlyList<SecurityPrincipal> accounts = [];
        IReadOnlyList<SecurityGrant> databaseCreators = [];
        string? accountsError = null;
        try
        {
            var result = await session.ExecuteAsync(AccountsQuery, cancellationToken: token);
            accounts = result.Rows.Select(row => new SecurityPrincipal(Text(row[0]), PrincipalKind.User, Text(row[1]),
                Text(row[2]), Text(row[3]), Text(row[4]), row[5] is true, row[6] is true)).ToArray();
            var creators = await session.ExecuteAsync("select SEC$USER, SEC$USER_TYPE from SEC$DB_CREATORS", cancellationToken: token);
            databaseCreators = creators.Rows.Select(row => new SecurityGrant(Text(row[0]),
                Number(row[1]) == 13 ? PrincipalKind.Role : PrincipalKind.User, "", "C", "DATABASE", "", 21, 0)).ToArray();
        }
        catch (CoreException error)
        {
            accountsError = string.Format(CultureInfo.CurrentCulture, Strings.Security_AccountsUnavailable, error.Message);
        }

        using var snapshot = await session.BeginReadOnlySnapshotAsync(token);
        var roleColumns = await snapshot.ExecuteAsync(
            "select count(*) from RDB$RELATION_FIELDS where RDB$RELATION_NAME = 'RDB$ROLES' and RDB$FIELD_NAME = 'RDB$SYSTEM_PRIVILEGES'",
            cancellationToken: token);
        var hasSystemPrivileges = roleColumns.Rows.Count > 0 && Number(roleColumns.Rows[0][0]) > 0;
        var hasCumulativeRoles = session.Details.OdsMajor >= 13;
        var rolesQuery = "select RDB$ROLE_NAME, RDB$OWNER_NAME, coalesce(RDB$SYSTEM_FLAG, 0), RDB$DESCRIPTION" +
            (hasSystemPrivileges ? ", RDB$SYSTEM_PRIVILEGES" : "") + " from RDB$ROLES order by RDB$ROLE_NAME";
        var roles = (await snapshot.ExecuteAsync(rolesQuery, cancellationToken: token)).Rows.Select(row =>
            new SecurityPrincipal(Text(row[0]), PrincipalKind.Role, Owner: Text(row[1]), IsSystem: Number(row[2]) != 0,
                Comment: Text(row[3]), SystemPrivileges: hasSystemPrivileges ? DecodePrivileges(row[4]) : [])).ToArray();
        var grants = (await snapshot.ExecuteAsync(GrantsQuery, cancellationToken: token)).Rows.Select(row =>
            new SecurityGrant(Text(row[0]), Number(row[1]) == 13 ? PrincipalKind.Role :
                Text(row[0]) == "PUBLIC" ? PrincipalKind.Public : PrincipalKind.User, Text(row[2]), Text(row[3]),
            Text(row[4]), Text(row[5]), Number(row[6]), Number(row[7]))).Concat(databaseCreators).ToArray();
        var targets = (await snapshot.ExecuteAsync(ObjectsQuery, cancellationToken: token)).Rows.Select(row =>
        {
            var type = Number(row[1]);
            return new SecurityTarget(Text(row[0]), ObjectKeyword(type)!, type,
                type is 0 or 1 ? TablePrivileges : type is 7 or 14 ? ["USAGE"] : ["EXECUTE"]);
        }).OrderBy(target => target.Name, StringComparer.Ordinal).ToList();
        targets.AddRange(roles.Select(role => new SecurityTarget(role.Name, "ROLE", 13, [Strings.Security_Member])));
        targets.AddRange(DdlKinds.Select((kind, index) =>
            new SecurityTarget(kind, Strings.Security_Ddl, index + 21,
                index == 0 ? ["CREATE", "ALTER", "DROP"] : ["CREATE", "ALTER", "DROP", "ALL"])));
        await snapshot.CommitAsync(token);

        var names = accounts.Select(account => account.Name).ToHashSet(StringComparer.Ordinal);
        var grantUsers = grants.Where(grant => grant.GranteeKind == PrincipalKind.User && !names.Contains(grant.Grantee))
            .Select(grant => grant.Grantee).Distinct(StringComparer.Ordinal).Select(name => new SecurityPrincipal(name, PrincipalKind.User));
        return new SecurityCatalog
        {
            Principals = accounts.Concat(grantUsers).OrderBy(account => account.Name, StringComparer.Ordinal)
                .Concat(roles).Append(new SecurityPrincipal("PUBLIC", PrincipalKind.Public)).ToArray(),
            Grants = grants, Targets = targets, AccountsError = accountsError, SupportsSystemPrivileges = hasSystemPrivileges,
            SupportsCumulativeRoles = hasCumulativeRoles, SupportsProfiling = hasCumulativeRoles && session.Details.OdsMinor >= 1
        };
    }

    private static IReadOnlyList<string> DecodePrivileges(object? value)
    {
        if (value is not byte[] mask)
            return [];
        return SystemPrivilegeNames.Where((name, bit) =>
            name.Length > 0 && bit / 8 < mask.Length && (mask[bit / 8] & (1 << (bit % 8))) != 0).ToArray();
    }

    internal PrincipalPermissions Permissions(SecurityPrincipal selected)
    {
        var roles = Principals.Where(principal => principal.Kind == PrincipalKind.Role)
            .ToDictionary(role => role.Name, StringComparer.Ordinal);
        var grants = Grants.ToLookup(grant => grant.Recipient);
        var visited = new HashSet<(PrincipalKind, string)>();
        var permissions = new List<SecurityGrant>();
        var root = Walk(selected, Strings.Security_Direct);
        return new PrincipalPermissions(permissions, [root]);

        SecurityMapNode Walk(SecurityPrincipal principal, string relationship)
        {
            if (!visited.Add(principal.Key))
                return new SecurityMapNode(principal.Label, relationship, []);
            var direct = grants[principal.Key].ToArray();
            permissions.AddRange(direct);
            var children = new List<SecurityMapNode>();
            foreach (var membership in direct.Where(grant => grant.IsMembership).GroupBy(grant => grant.Object))
            {
                if (roles.TryGetValue(membership.Key, out var role))
                    children.Add(Walk(role, membership.Any(grant => grant.IsDefaultRole)
                        ? Strings.Security_DefaultRole : Strings.Security_Member));
            }
            if (principal.Key == selected.Key && selected.Kind == PrincipalKind.User)
                children.Add(Walk(new SecurityPrincipal("PUBLIC", PrincipalKind.Public), Strings.Security_Inherited));
            children.AddRange(direct.Where(grant => !grant.IsMembership).GroupBy(grant => grant.Scope)
                .Select(group => new SecurityMapNode(group.Key,
                    string.Join(", ", group.Select(grant => grant.Privilege).Distinct()), [])));
            return new SecurityMapNode(principal.Label, relationship, children);
        }
    }

    internal static string? ObjectKeyword(int type) => type switch
    {
        0 => "TABLE", 1 => "VIEW", 5 => "PROCEDURE", 7 => "EXCEPTION", 13 => "ROLE", 14 => "SEQUENCE",
        15 => "FUNCTION", 18 => "PACKAGE", _ => null
    };

    internal static string? DdlKind(int type) => type >= 21 && type - 21 < DdlKinds.Length ? DdlKinds[type - 21] : null;

    internal static string Text(object? value) => (value as string)?.TrimEnd() ?? "";
    private static int Number(object? value) => Convert.ToInt32(value, CultureInfo.InvariantCulture);
}
