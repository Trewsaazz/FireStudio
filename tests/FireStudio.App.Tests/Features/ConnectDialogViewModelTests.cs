using FireStudio.App.Connections;
using FireStudio.App.Features.Connect;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features;

public class ConnectDialogViewModelTests
{
    private readonly FakeConnector _connector = new();
    private readonly ConnectDialogViewModel _dialog;

    public ConnectDialogViewModelTests()
    {
        _dialog = new ConnectDialogViewModel(_connector, new FakeProtector());
    }

    [Fact]
    public void Defaults_AreTheUsualFirebirdSettings()
    {
        Assert.Equal("localhost", _dialog.Host);
        Assert.Equal(3050, _dialog.Port);
        Assert.Equal("SYSDBA", _dialog.User);
        Assert.Equal("UTF8", _dialog.Charset);
    }

    [Fact]
    public void Connect_IsDisabledUntilADatabaseIsEntered()
    {
        Assert.False(_dialog.ConnectCommand.CanExecute(null));

        _dialog.Database = "employee";

        Assert.True(_dialog.ConnectCommand.CanExecute(null));
    }

    [Fact]
    public void ToSettings_TrimsFieldsButNotThePassword()
    {
        _dialog.Host = "  db.example.com ";
        _dialog.Port = 3051;
        _dialog.Database = " employee ";
        _dialog.Password = " secret ";

        var settings = _dialog.ToSettings();

        Assert.Equal("db.example.com", settings.Host);
        Assert.Equal(3051, settings.Port);
        Assert.Equal("employee", settings.Database);
        Assert.Equal(" secret ", settings.Password);
    }

    [Fact]
    public void LocalMode_LeavesHostEmptySoTheEmbeddedEngineIsUsed()
    {
        _dialog.IsLocal = true;
        _dialog.Host = "db.example.com"; // Ignored in local mode.
        _dialog.Database = @"C:\Data\employee.fdb";

        var settings = _dialog.ToSettings();

        Assert.Equal(string.Empty, settings.Host);
        Assert.Equal(@"C:\Data\employee.fdb", settings.Database);
    }

    [Fact]
    public async Task Connect_Success_ExposesSessionAndRaisesConnected()
    {
        _dialog.Database = "employee";
        var connected = false;
        _dialog.Connected += (_, _) => connected = true;

        await _dialog.ConnectCommand.ExecuteAsync(null);

        Assert.True(connected);
        Assert.NotNull(_dialog.Session);
        Assert.Equal("employee", _connector.LastSettings?.Database);
        Assert.Null(_dialog.ErrorMessage);
        Assert.False(_dialog.IsBusy);
    }

    // The dialog closes on Connected and refuses to close while busy, so Connected must come after.
    [Fact]
    public async Task Connect_Success_RaisesConnectedOnceNoLongerBusy()
    {
        _dialog.Database = "employee";
        bool? busyWhenConnected = null;
        _dialog.Connected += (_, _) => busyWhenConnected = _dialog.IsBusy;

        await _dialog.ConnectCommand.ExecuteAsync(null);

        Assert.False(busyWhenConnected);
    }

    [Fact]
    public async Task Connect_Failure_ShowsFirebirdMessageAndStaysOpen()
    {
        _dialog.Database = "missing.fdb";
        _connector.Failure = new CoreException("I/O error during \"open\" operation", CoreErrorKind.Connection);
        var connected = false;
        _dialog.Connected += (_, _) => connected = true;

        await _dialog.ConnectCommand.ExecuteAsync(null);

        Assert.False(connected);
        Assert.Null(_dialog.Session);
        Assert.Equal("I/O error during \"open\" operation", _dialog.ErrorMessage);
        Assert.False(_dialog.IsBusy);
        Assert.True(_dialog.ConnectCommand.CanExecute(null)); // The user can fix the form and retry.
    }

    [Fact]
    public async Task Connect_Retry_ClearsThePreviousError()
    {
        _dialog.Database = "employee";
        _connector.Failure = new CoreException("Your user name and password are not defined", CoreErrorKind.Connection);
        await _dialog.ConnectCommand.ExecuteAsync(null);

        _connector.Failure = null;
        await _dialog.ConnectCommand.ExecuteAsync(null);

        Assert.Null(_dialog.ErrorMessage);
        Assert.NotNull(_dialog.Session);
    }

    [Fact]
    public void CreateSavedConnection_OnlyWhenAskedAndWithoutPassword()
    {
        _dialog.Database = @"C:\Data\employee.fdb";
        _dialog.Password = "secret";

        Assert.Null(_dialog.CreateSavedConnection());

        _dialog.SaveConnection = true;
        _dialog.ConnectionName = "  Employee DB ";
        var saved = _dialog.CreateSavedConnection();

        Assert.NotNull(saved);
        Assert.Equal("Employee DB", saved.Name);
        Assert.Equal(@"C:\Data\employee.fdb", saved.Database);
        Assert.Equal("localhost", saved.Host);
    }

    [Fact]
    public void CreateSavedConnection_WithoutName_UsesTheDatabaseFileName()
    {
        _dialog.Database = @"C:\Data\employee.fdb";
        _dialog.SaveConnection = true;

        Assert.Equal("employee.fdb", _dialog.CreateSavedConnection()?.Name);
    }

    [Fact]
    public void LoadFrom_PrefillsEverythingButThePasswordAndDoesNotSaveAgain()
    {
        var saved = new SavedConnection
        {
            Name = "Stock",
            IsLocal = true,
            Database = @"C:\Data\stock.fdb",
            User = "ALICE",
            Role = "CLERK",
            Charset = "WIN1252",
        };

        _dialog.LoadFrom(saved);
        _dialog.SaveConnection = true;

        Assert.True(_dialog.IsForSavedConnection);
        Assert.True(_dialog.IsLocal);
        Assert.Equal(@"C:\Data\stock.fdb", _dialog.Database);
        Assert.Equal("ALICE", _dialog.User);
        Assert.Equal("CLERK", _dialog.Role);
        Assert.Equal("WIN1252", _dialog.Charset);
        Assert.Equal(string.Empty, _dialog.Password);
        Assert.Null(_dialog.CreateSavedConnection());
    }

    [Fact]
    public void RememberPassword_OnANewSavedConnection_StoresItEncrypted()
    {
        _dialog.Database = "employee";
        _dialog.Password = "secret";
        _dialog.SaveConnection = true;
        _dialog.RememberPassword = true;

        Assert.Equal("protected:secret", _dialog.CreateSavedConnection()?.ProtectedPassword);
    }

    [Fact]
    public void RememberPassword_OnAnExistingConnection_UpdatesIt()
    {
        var saved = new SavedConnection { Name = "Employee", Database = "employee" };
        _dialog.LoadFrom(saved);
        _dialog.Password = "new-secret";
        _dialog.RememberPassword = true;

        var updated = _dialog.CreateSavedConnection();

        Assert.Equal(saved.Id, updated?.Id);
        Assert.Equal("protected:new-secret", updated?.ProtectedPassword);
    }

    [Fact]
    public void UntickingRememberPassword_ForgetsTheStoredOne()
    {
        var saved = new SavedConnection { Name = "Employee", Database = "employee", ProtectedPassword = "protected:old" };
        _dialog.LoadFrom(saved);
        Assert.True(_dialog.RememberPassword); // Pre-ticked because a password is stored.

        _dialog.RememberPassword = false;

        Assert.Null(_dialog.CreateSavedConnection()?.ProtectedPassword);
        Assert.NotNull(_dialog.CreateSavedConnection());
    }

    [Fact]
    public void ExistingConnection_WithNothingToRemember_IsNotUpdated()
    {
        _dialog.LoadFrom(new SavedConnection { Name = "Employee", Database = "employee" });
        _dialog.Password = "typed-but-not-remembered";

        Assert.Null(_dialog.CreateSavedConnection());
    }

    [Fact]
    public void CreateSavedConnection_MarkedProduction_KeepsTheFlag()
    {
        _dialog.Database = @"C:\Data\employee.fdb";
        _dialog.SaveConnection = true;
        _dialog.IsProduction = true;

        Assert.True(_dialog.CreateSavedConnection()?.IsProduction);
    }
}
