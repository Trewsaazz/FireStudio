using System.Globalization;
using FireStudio.App.Connections;
using FireStudio.App.Features.DatabaseProperties;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.DatabaseProperties;

public sealed class DatabasePropertiesViewModelTests
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    private static Dictionary<string, string> Rows(IReadOnlyList<PropertySection> sections, string section) =>
        sections.Single(s => s.Title == section).Rows.ToDictionary(r => r.Label, r => r.Value);

    private static Bridge.DatabaseProperties Firebird3() => new()
    {
        EngineVersion = "3.0.14",
        ServerVersion = "WI-V3.0.14.33856 Firebird 3.0",
        OdsMajor = 12,
        OdsMinor = 0,
        SqlDialect = 3,
        CharacterSet = "WIN1252",
        Owner = "SYSDBA",
        Created = null,
        Description = string.Empty,
        Guid = null,
        SqlSecurityDefiner = null,
        File = @"C:\DATA\OLD.FDB",
        PageSize = 8192,
        Pages = 232,
        Size = 232L * 8192,
        PageBuffers = 2048,
        ReserveSpace = true,
        ForcedWrites = false,
        ReadOnly = true,
        SecondaryFiles = [new SecondaryFileInfo { Name = @"C:\DATA\OLD.FD2", StartPage = 50000, Length = 0 }],
        Shutdown = ShutdownMode.Single,
        Backup = BackupState.Stalled,
        Replica = null,
        Linger = 30,
        NextTransaction = 1_000_000,
        OldestActive = 999_990,
        OldestSnapshot = 999_990,
        OldestInteresting = 17,
        SweepInterval = 0,
    };

    [Fact]
    public void Describe_AFirebird5Database()
    {
        var sections = DatabasePropertiesViewModel.Describe(new FakeSession().Properties, isLocal: true, Culture);

        Assert.Equal([Strings.Properties_General, Strings.Properties_Storage, Strings.Properties_State, Strings.Properties_Transactions],
            sections.Select(s => s.Title));

        var general = Rows(sections, Strings.Properties_General);
        Assert.Equal("Firebird 5.0.4, built-in engine", general[Strings.Properties_Engine]);
        Assert.Equal("13.1 (Firebird 5.0)", general[Strings.Properties_Ods]);
        Assert.Equal("UTF8", general[Strings.Properties_CharacterSet]);
        Assert.Equal("03/01/2026 09:30", general[Strings.Properties_Created]);
        Assert.Equal("INVOKER", general[Strings.Properties_SqlSecurity]);
        Assert.Equal("{17ACA2CD-3841-4513-BF69-09DE1B657BF6}", general[Strings.Properties_Guid]);
        Assert.False(general.ContainsKey(Strings.Properties_Description)); // Empty: left out

        var storage = Rows(sections, Strings.Properties_Storage);
        Assert.Equal("20 MB (1,280 pages)", storage[Strings.Properties_Size]);
        Assert.Equal("16 KB", storage[Strings.Properties_PageSize]);
        Assert.Equal("2,048 pages (32 MB)", storage[Strings.Properties_PageBuffers]);
        Assert.Equal(Strings.Properties_Yes, storage[Strings.Properties_ForcedWrites]);
        Assert.Equal(Strings.Properties_No, storage[Strings.Properties_ReadOnly]);
        Assert.False(storage.ContainsKey(Strings.Properties_SecondaryFile));

        var state = Rows(sections, Strings.Properties_State);
        Assert.Equal(Strings.Properties_ShutdownOnline, state[Strings.Properties_Shutdown]);
        Assert.Equal(Strings.Properties_ReplicaNone, state[Strings.Properties_Replica]);
        Assert.Equal(Strings.Properties_Off, state[Strings.Properties_Linger]);

        var transactions = Rows(sections, Strings.Properties_Transactions);
        Assert.Equal("1,234", transactions[Strings.Properties_NextTransaction]);
        Assert.Equal("Every 20,000 transactions", transactions[Strings.Properties_SweepInterval]);
    }

    [Fact]
    public void Describe_ALocalFirebird3Database_NamesTheBundledEngineAndLeavesOutWhatItLacks()
    {
        var sections = DatabasePropertiesViewModel.Describe(Firebird3(), isLocal: true, Culture);

        var general = Rows(sections, Strings.Properties_General);
        Assert.Equal("Firebird 3.0.14, bundled engine for Firebird 3.0 databases", general[Strings.Properties_Engine]);
        Assert.Equal("12.0 (Firebird 3.0)", general[Strings.Properties_Ods]);
        Assert.False(general.ContainsKey(Strings.Properties_Guid));
        Assert.False(general.ContainsKey(Strings.Properties_SqlSecurity));
        Assert.False(general.ContainsKey(Strings.Properties_Created));
        Assert.False(Rows(sections, Strings.Properties_State).ContainsKey(Strings.Properties_Replica));
    }

    [Fact]
    public void Describe_StatesAndOptionalRows()
    {
        var properties = Firebird3();
        properties.Description = "Old stock";

        var sections = DatabasePropertiesViewModel.Describe(properties, isLocal: false, Culture);

        var general = Rows(sections, Strings.Properties_General);
        Assert.Equal("Firebird 3.0.14, server", general[Strings.Properties_Engine]);
        Assert.Equal("Old stock", general[Strings.Properties_Description]);

        var storage = Rows(sections, Strings.Properties_Storage);
        Assert.Equal(@"C:\DATA\OLD.FD2 (from page 50,000)", storage[Strings.Properties_SecondaryFile]);
        Assert.Equal(Strings.Properties_No, storage[Strings.Properties_ForcedWrites]);
        Assert.Equal(Strings.Properties_Yes, storage[Strings.Properties_ReadOnly]);

        var state = Rows(sections, Strings.Properties_State);
        Assert.Equal(Strings.Properties_ShutdownSingle, state[Strings.Properties_Shutdown]);
        Assert.Equal(Strings.Properties_BackupStalled, state[Strings.Properties_Backup]);
        Assert.Equal("30 s", state[Strings.Properties_Linger]);

        Assert.Equal(Strings.Properties_SweepOff, Rows(sections, Strings.Properties_Transactions)[Strings.Properties_SweepInterval]);
    }

    [Fact]
    public async Task Load_ReadsTheProperties_AndRefreshReadsThemAgain()
    {
        var session = new FakeSession();
        var properties = new DatabasePropertiesViewModel(new ActiveConnection(session, null), "employee.fdb");

        await properties.LoadAsync();
        Assert.Equal(4, properties.Sections.Count);
        Assert.Null(properties.ErrorMessage);
        Assert.False(properties.IsBusy);
        Assert.False(properties.HasChanges);
        Assert.Equal("Properties (employee.fdb)", properties.Title);

        await properties.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(2, session.PropertiesCalls);
    }

    [Fact]
    public async Task Load_Failure_ShowsTheMessage_AndKeepsWhatWasShown()
    {
        var session = new FakeSession();
        var properties = new DatabasePropertiesViewModel(new ActiveConnection(session, null), "employee.fdb");
        await properties.LoadAsync();

        session.PropertiesFailure = new CoreException("Connection lost", CoreErrorKind.Connection);
        await properties.LoadAsync();

        Assert.Equal("Connection lost", properties.ErrorMessage);
        Assert.Equal(4, properties.Sections.Count);
    }
}
