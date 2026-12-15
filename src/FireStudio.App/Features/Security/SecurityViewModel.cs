using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Security;

public sealed partial class SystemPrivilegeChoice(string name, bool enabled) : ObservableObject
{
    public string Name { get; } = name;
    [ObservableProperty]
    public partial bool Enabled { get; set; } = enabled;
}

public sealed partial class SecurityViewModel(ActiveConnection connection, string databaseName, IDialogService dialogs)
    : DocumentViewModel(ContentIdFor(connection), string.Format(CultureInfo.CurrentCulture, Strings.Security_Tab, databaseName)),
        IDatabaseDocument, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private SecurityCatalog _catalog = new();
    private SecurityPrincipal? _editing;
    private bool _disposed;

    public static string ContentIdFor(ActiveConnection connection) => $"database.security:{connection.Id}";
    public ActiveConnection Connection => connection;
    public override DocumentIcon Icon => DocumentIcon.Role;
    public bool HasChanges => false;

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<SecurityPrincipal> Principals { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRoleSelected), nameof(RoleMembers))]
    public partial SecurityPrincipal? Selected { get; set; }

    [ObservableProperty]
    public partial SecurityGrant? SelectedGrant { get; set; }

    [ObservableProperty]
    public partial bool OnlyDirect { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<SecurityGrant> Grants { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<SecurityMapNode> AccessMap { get; private set; } = [];

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string? Error { get; private set; }

    [ObservableProperty]
    public partial string? Status { get; private set; }

    public string? AccountsError => _catalog.AccountsError;
    public bool SupportsSystemPrivileges => _catalog.SupportsSystemPrivileges;
    public bool SupportsCumulativeRoles => _catalog.SupportsCumulativeRoles;
    public bool IsRoleSelected => Selected?.Kind == PrincipalKind.Role;
    public IReadOnlyList<SecurityGrant> RoleMembers => IsRoleSelected
        ? _catalog.Grants.Where(grant => grant.IsMembership && grant.Object == Selected!.Name).ToArray() : [];

    [ObservableProperty]
    public partial bool IsAccountForm { get; private set; }
    [ObservableProperty]
    public partial bool IsRoleForm { get; private set; }
    [ObservableProperty]
    public partial bool IsNew { get; private set; }
    [ObservableProperty]
    public partial string FormName { get; set; } = "";
    [ObservableProperty]
    public partial string Plugin { get; set; } = "";
    [ObservableProperty]
    public partial string First { get; set; } = "";
    [ObservableProperty]
    public partial string Middle { get; set; } = "";
    [ObservableProperty]
    public partial string Last { get; set; } = "";
    [ObservableProperty]
    public partial bool AccountActive { get; set; } = true;
    [ObservableProperty]
    public partial bool AccountAdministrator { get; set; }
    [ObservableProperty]
    public partial string RoleComment { get; set; } = "";
    [ObservableProperty]
    public partial IReadOnlyList<SystemPrivilegeChoice> SystemPrivileges { get; private set; } = [];

    [ObservableProperty]
    public partial SecurityTarget? Target { get; set; }
    [ObservableProperty]
    public partial string? Privilege { get; set; }
    [ObservableProperty]
    public partial string? Column { get; set; }
    [ObservableProperty]
    public partial bool WithOption { get; set; }
    [ObservableProperty]
    public partial bool DefaultRole { get; set; }
    [ObservableProperty]
    public partial IReadOnlyList<string> TargetColumns { get; private set; } = [];

    public IReadOnlyList<SecurityTarget> Targets => _catalog.Targets;
    public IReadOnlyList<string> PrivilegeChoices => Target?.Privileges ?? [];
    public bool IsMembershipTarget => Target?.Type == 13;
    public bool CanChooseDefault => SupportsCumulativeRoles && IsMembershipTarget;
    public bool SupportsColumn => Privilege is { } privilege && SecurityCatalog.ColumnPrivileges.Contains(privilege);
    public bool CanGrantOption => IsMembershipTarget || Selected is { Kind: PrincipalKind.User } &&
        (Target?.Type != 21 || Privilege != "CREATE");
    public string OptionLabel => IsMembershipTarget ? Strings.Security_AdminOption : Strings.Security_GrantOption;

    public string? GrantPreview => Selected is { } recipient && Target is { } target && Privilege is { } privilege &&
        (recipient.Kind != PrincipalKind.Role || target.Type != 13 ||
            SupportsCumulativeRoles && recipient.Name != target.Name)
        ? SecuritySql.Grant(recipient, target, privilege, SupportsColumn ? Column : null,
            CanGrantOption && WithOption, CanChooseDefault && DefaultRole) : null;

    partial void OnSearchChanged(string value) => FilterPrincipals();
    partial void OnSelectedChanged(SecurityPrincipal? value)
    {
        SelectedGrant = null;
        UpdatePermissions();
        ClearForm();
        OnPropertyChanged(nameof(CanGrantOption));
        UpdateGrantPreview();
        UpdateCommands();
    }

    partial void OnOnlyDirectChanged(bool value)
    {
        SelectedGrant = null;
        UpdatePermissions();
    }
    partial void OnSelectedGrantChanged(SecurityGrant? value) => UpdateCommands();
    partial void OnIsBusyChanged(bool value) => UpdateCommands();
    partial void OnPrivilegeChanged(string? value)
    {
        Column = null;
        OnPropertyChanged(nameof(SupportsColumn));
        OnPropertyChanged(nameof(CanGrantOption));
        UpdateGrantPreview();
    }
    partial void OnColumnChanged(string? value) => UpdateGrantPreview();
    partial void OnWithOptionChanged(bool value) => UpdateGrantPreview();
    partial void OnDefaultRoleChanged(bool value) => UpdateGrantPreview();
    partial void OnTargetChanged(SecurityTarget? value)
    {
        Column = null;
        TargetColumns = [];
        DefaultRole = false;
        OnPropertyChanged(nameof(PrivilegeChoices));
        Privilege = value?.Privileges.FirstOrDefault();
        OnPropertyChanged(nameof(IsMembershipTarget));
        OnPropertyChanged(nameof(CanChooseDefault));
        OnPropertyChanged(nameof(CanGrantOption));
        OnPropertyChanged(nameof(OptionLabel));
        UpdateGrantPreview();
        if (value?.Type is 0 or 1)
            _ = LoadColumnsAsync(value);
    }

    private async Task LoadColumnsAsync(SecurityTarget target)
    {
        try
        {
            var outline = await connection.Schema.GetAsync().WaitAsync(_lifetime.Token);
            if (!_disposed && Target == target)
                TargetColumns = outline.Relations.SingleOrDefault(relation => relation.Name == target.Name)?
                    .Columns.Select(column => column.Name).Prepend("").ToArray() ?? [];
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (CoreException error) { if (!_disposed && Target == target) Error = error.Message; }
    }

    private bool Ready() => !IsBusy && !_disposed;
    private bool CanEdit() => Ready() && Selected is { } principal &&
        (principal.CanEditAccount || (principal.Kind == PrincipalKind.Role && !principal.IsSystem));
    private bool CanDrop() => CanEdit() && Selected?.Name is not ("SYSDBA" or "RDB$ADMIN");
    private bool CanGrant() => Ready() && GrantPreview is not null;
    private bool CanRevoke() => Ready() && SelectedGrant is { } grant && SecuritySql.Revoke(grant, CurrentUser) is not null;
    private bool CanRevokeOption() => CanRevoke() && SelectedGrant!.HasOption;
    private bool CanRemoveDefault() => CanRevoke() && SelectedGrant!.IsDefaultRole;
    private bool CanInspectGrantee(SecurityGrant? grant) => Ready() && (grant ?? SelectedGrant) is { } source &&
        _catalog.Principals.Any(principal => principal.Key == source.Recipient);
    private string CurrentUser => connection.Session.Settings.User ?? "";

    private void UpdateGrantPreview()
    {
        OnPropertyChanged(nameof(GrantPreview));
        GrantCommand.NotifyCanExecuteChanged();
    }

    private void UpdateCommands()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        NewAccountCommand.NotifyCanExecuteChanged();
        NewRoleCommand.NotifyCanExecuteChanged();
        EditCommand.NotifyCanExecuteChanged();
        DropCommand.NotifyCanExecuteChanged();
        GrantCommand.NotifyCanExecuteChanged();
        RevokeCommand.NotifyCanExecuteChanged();
        RevokeOptionCommand.NotifyCanExecuteChanged();
        RemoveDefaultCommand.NotifyCanExecuteChanged();
        InspectGranteeCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(Ready))]
    private async Task RefreshAsync() => await RunAsync(ReadAsync);

    private async Task ReadAsync(CancellationToken token)
    {
        var previous = Selected;
        _catalog = await SecurityCatalog.LoadAsync(connection.Session, token);
        token.ThrowIfCancellationRequested();
        FilterPrincipals();
        Selected = previous is null ? Principals.FirstOrDefault() :
            Principals.FirstOrDefault(item => item.Key == previous.Key && item.Plugin == previous.Plugin)
            ?? Principals.FirstOrDefault(item => item.Key == previous.Key) ?? Principals.FirstOrDefault();
        Target = null;
        OnPropertyChanged(nameof(Targets));
        OnPropertyChanged(nameof(AccountsError));
        OnPropertyChanged(nameof(SupportsSystemPrivileges));
        OnPropertyChanged(nameof(SupportsCumulativeRoles));
        OnPropertyChanged(nameof(RoleMembers));
        UpdatePermissions();
    }

    private void FilterPrincipals()
    {
        var previous = Selected;
        var filtered = _catalog.Principals.Where(item => item.Name.Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase) ||
            $"{item.First} {item.Middle} {item.Last}".Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        Principals = filtered;
        if (previous is not null && filtered.Contains(previous))
            Selected = previous;
    }

    private void UpdatePermissions()
    {
        if (Selected is not { } principal)
        {
            Grants = [];
            AccessMap = [];
            return;
        }
        var permissions = _catalog.Permissions(principal);
        Grants = OnlyDirect ? permissions.Rows.Where(grant => grant.Recipient == principal.Key).ToArray() : permissions.Rows;
        AccessMap = permissions.Map;
    }

    [RelayCommand(CanExecute = nameof(Ready))]
    private void NewAccount() => OpenForm(PrincipalKind.User, null);

    [RelayCommand(CanExecute = nameof(Ready))]
    private void NewRole() => OpenForm(PrincipalKind.Role, null);

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void Edit()
    {
        if (Selected is { } principal)
            OpenForm(principal.Kind, principal);
    }

    private void OpenForm(PrincipalKind kind, SecurityPrincipal? principal)
    {
        ClearForm();
        _editing = principal;
        IsNew = principal is null;
        FormName = principal is null ? "" : Ddl.TypedName(principal.Name);
        Plugin = principal?.Plugin ?? "";
        First = principal?.First ?? "";
        Middle = principal?.Middle ?? "";
        Last = principal?.Last ?? "";
        AccountActive = principal?.Active ?? true;
        AccountAdministrator = principal?.Administrator ?? false;
        RoleComment = principal?.Comment ?? "";
        SystemPrivileges = _catalog.SupportsSystemPrivileges
            ? SecurityCatalog.SystemPrivilegeNames.Where(name => name.Length > 0 &&
                (name != "PROFILE_ANY_ATTACHMENT" || _catalog.SupportsProfiling))
                .Select(name => new SystemPrivilegeChoice(name, principal?.SystemPrivileges?.Contains(name) == true)).ToArray()
            : [];
        IsAccountForm = kind == PrincipalKind.User;
        IsRoleForm = kind == PrincipalKind.Role;
    }

    [RelayCommand]
    private void ClearForm()
    {
        _editing = null;
        IsAccountForm = IsRoleForm = false;
    }

    public async Task SaveAccountAsync(string password)
    {
        if (!Ready() || !IsAccountForm)
            return;
        if (Ddl.StoredName(FormName).Length == 0 || IsNew && password.Length == 0)
        {
            Error = Strings.Security_AccountRequired;
            return;
        }
        var sql = SecuritySql.Account(_editing, FormName, Plugin, First, Middle, Last,
            AccountActive, AccountAdministrator, password);
        if (sql is not null && ConfirmProduction())
            await WriteAsync([sql], redact: password.Length > 0);
    }

    [RelayCommand]
    private async Task SaveRoleAsync()
    {
        if (!Ready() || !IsRoleForm)
            return;
        if (Ddl.StoredName(FormName).Length == 0)
        {
            Error = Strings.Security_RoleRequired;
            return;
        }
        var sql = SecuritySql.SaveRole(_editing, FormName, RoleComment,
            SystemPrivileges.Where(item => item.Enabled).Select(item => item.Name).ToArray());
        if (sql.Count > 0 && ConfirmProduction())
            await WriteAsync(sql, schemaChanged: true);
    }

    [RelayCommand(CanExecute = nameof(CanDrop))]
    private async Task DropAsync()
    {
        if (Selected is not { } principal || !dialogs.ConfirmTyped(Strings.Security_Drop,
            string.Format(CultureInfo.CurrentCulture, Strings.Security_DropPrompt, principal.Label), principal.Name, Strings.Security_Drop))
            return;
        var sql = principal.Kind == PrincipalKind.Role
            ? $"drop role {Ddl.Quote(principal.Name)}" : SecuritySql.DropAccount(principal);
        await WriteAsync([sql], schemaChanged: principal.Kind == PrincipalKind.Role);
    }

    [RelayCommand(CanExecute = nameof(CanGrant))]
    private async Task GrantAsync()
    {
        if (GrantPreview is { } sql && dialogs.Confirm(Strings.Security_Grant, sql))
            await WriteAsync([sql]);
    }

    [RelayCommand(CanExecute = nameof(CanRevoke))]
    private Task RevokeAsync() => RevokeAsync(optionOnly: false, defaultOnly: false);

    [RelayCommand(CanExecute = nameof(CanRevokeOption))]
    private Task RevokeOptionAsync() => RevokeAsync(optionOnly: true, defaultOnly: false);

    [RelayCommand(CanExecute = nameof(CanRemoveDefault))]
    private Task RemoveDefaultAsync() => RevokeAsync(optionOnly: false, defaultOnly: true);

    [RelayCommand(CanExecute = nameof(CanInspectGrantee))]
    private void InspectGrantee(SecurityGrant? grant)
    {
        if ((grant ?? SelectedGrant) is not { } source ||
            _catalog.Principals.FirstOrDefault(principal => principal.Key == source.Recipient) is not { } principal)
            return;
        if (!Principals.Contains(principal))
            Search = "";
        Selected = principal;
        SelectedGrant = Grants.FirstOrDefault(item => item == source);
    }

    private async Task RevokeAsync(bool optionOnly, bool defaultOnly)
    {
        if (SelectedGrant is { } grant && SecuritySql.Revoke(grant, CurrentUser, optionOnly, defaultOnly) is { } sql &&
            dialogs.Confirm(Strings.Security_Revoke, sql))
            await WriteAsync([sql]);
    }

    private bool ConfirmProduction() => !connection.IsProduction || dialogs.Confirm(Strings.Security_Title, Strings.Security_Production);

    private Task WriteAsync(IReadOnlyList<string> statements, bool redact = false, bool schemaChanged = false) =>
        RunAsync(async token =>
        {
            try
            {
                using var transaction = await connection.Session.BeginTransactionAsync(token);
                foreach (var statement in statements)
                    await transaction.ExecuteAsync(statement, cancellationToken: token);
                await transaction.CommitAsync();
            }
            catch (CoreException error) when (redact)
            {
                Error = string.Format(CultureInfo.CurrentCulture, Strings.Security_PasswordError, error.SqlState, error.SqlCode);
                return;
            }
            if (schemaChanged)
                connection.NotifySchemaChanged(DatabaseObjectType.Role);
            ClearForm();
            Status = Strings.Security_Applied;
            await ReadAsync(token);
        });

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (!Ready())
            return;
        IsBusy = true;
        Error = Status = null;
        try { await action(_lifetime.Token); }
        catch (OperationCanceledException) when (_disposed) { }
        catch (CoreException error) { Error = error.Message; }
        finally
        {
            IsBusy = false;
            if (_disposed)
                _lifetime.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _lifetime.Cancel();
        if (!IsBusy)
            _lifetime.Dispose();
    }
}
