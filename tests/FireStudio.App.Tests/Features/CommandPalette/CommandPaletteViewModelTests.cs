using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.CommandPalette;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.CommandPalette;

public sealed class CommandPaletteViewModelTests : IDisposable
{
    private readonly TempSavedConnections _temp = new();
    private readonly ConnectionManager _connections = new(NullLogger<ConnectionManager>.Instance);

    public void Dispose()
    {
        _connections.Dispose();
        _temp.Dispose();
    }

    [Fact]
    public async Task CommandPalette_IndexesCommandsObjectsConnectionsAndRecent_AndDeduplicates()
    {
        var commands = new CommandRegistry();
        var ran = false;
        commands.Register("sql.new", "_New SQL Editor", new RelayCommand(() => ran = true),
            new KeyGesture(Key.N, ModifierKeys.Control));
        commands.Register("disabled.cmd", "Disabled Command", new RelayCommand(() => { }, () => false));
        commands.Register("shell.commandPalette", "Command Palette", new RelayCommand(() => { }));
        commands.Register("shell.quickOpen", "Quick Open", new RelayCommand(() => { }));

        var savedOne = new SavedConnection { Name = "SalesDB", IsLocal = true, Database = "C:/data/sales.fdb" };
        var savedTwo = new SavedConnection { Name = "ArchiveDB", IsLocal = true, Database = "C:/data/archive.fdb" };
        _temp.Saved.Add(savedOne);
        _temp.Saved.Add(savedTwo);

        var recent = _temp.CreateRecent(_connections);
        // Same DB as savedOne -> should be deduplicated out of Recent; other.fdb -> stays in Recent.
        recent.Items.Add(new RecentConnection
        {
            Name = "SalesDB",
            IsLocal = true,
            Database = "C:/data/sales.fdb",
            SavedConnectionId = savedOne.Id,
        });
        recent.Items.Add(new RecentConnection
        {
            Name = "other.fdb",
            IsLocal = true,
            Database = "C:/data/other.fdb",
        });

        var coordinator = TestData.Coordinator(new FakeDialogService(), _connections, _temp.Saved);
        var explorer = new ExplorerViewModel(_connections, _temp.Saved, coordinator);

        var session = new FakeSession("C:/data/sales.fdb")
        {
            Outline = new SchemaOutline
            {
                Relations =
                [
                    new() { Name = "CUSTOMERS", IsView = false, IsSystem = false, Columns = [], PrimaryKey = [] },
                    new() { Name = "ACTIVE_CUSTOMERS", IsView = true, IsSystem = false, Columns = [], PrimaryKey = [] },
                    new() { Name = "RDB$RELATIONS", IsView = false, IsSystem = true, Columns = [], PrimaryKey = [] },
                ],
                Routines =
                [
                    new() { Kind = OutlineRoutineKind.Procedure, Name = "CALC_TOTAL", Package = "", IsSystem = false, Inputs = [], Outputs = [] },
                ],
                Packages = [],
                ForeignKeys = [],
            },
        };
        session.Objects[DatabaseObjectType.Trigger] = [new() { Type = DatabaseObjectType.Trigger, Name = "TRG_CUST_BI" }];
        _connections.Add(session, savedOne.Id);

        (DatabaseNodeViewModel Db, DatabaseObjectType Type, string Name)? openedObject = null;
        DatabaseNodeViewModel? focusedDb = null;
        SavedConnection? openedSaved = null;
        RecentConnection? openedRecent = null;

        var palette = new CommandPaletteViewModel(
            commands,
            _connections,
            explorer,
            _temp.Saved,
            recent,
            (db, type, name) => openedObject = (db, type, name),
            db => focusedDb = db,
            s => openedSaved = s,
            r => openedRecent = r);

        palette.Open(CommandPaletteMode.All);
        await WaitUntilAsync(() => !palette.IsLoadingObjects);

        // Self commands and disabled commands are excluded; mnemonics stripped.
        Assert.Contains(palette.Results, r => r.Group == CommandPaletteGroup.Commands && r.Title == "New SQL Editor" && r.ShortcutText == "Ctrl+N");
        Assert.DoesNotContain(palette.Results, r => r.Title is "Disabled Command" or "Command Palette" or "Quick Open");

        // Objects indexed (non-system only) and cached on reopen.
        Assert.Contains(palette.Results, r => r.Group == CommandPaletteGroup.Objects && r.Title == "CUSTOMERS" && r.Type == DatabaseObjectType.Table);
        Assert.Contains(palette.Results, r => r.Group == CommandPaletteGroup.Objects && r.Title == "TRG_CUST_BI" && r.Type == DatabaseObjectType.Trigger);
        Assert.DoesNotContain(palette.Results, r => r.Title == "RDB$RELATIONS");

        // Recent excludes savedOne duplicate, keeps other.fdb.
        Assert.Contains(palette.Results, r => r.Group == CommandPaletteGroup.Connections && r.Title == "SalesDB");
        Assert.Contains(palette.Results, r => r.Group == CommandPaletteGroup.Connections && r.Title == "ArchiveDB");
        Assert.DoesNotContain(palette.Results, r => r.Group == CommandPaletteGroup.Recent && r.Title == "sales.fdb");
        Assert.Contains(palette.Results, r => r.Group == CommandPaletteGroup.Recent && r.Title == "other.fdb");

        // Reopening does not re-query outline.
        var outlineCallsBefore = session.OutlineCalls;
        palette.CloseCommand.Execute(null);
        palette.Open(CommandPaletteMode.All);
        await WaitUntilAsync(() => !palette.IsLoadingObjects);
        Assert.Equal(outlineCallsBefore, session.OutlineCalls);

        // Prefix > filters to commands only.
        palette.SearchText = ">new sql";
        Assert.All(palette.Results, r => Assert.Equal(CommandPaletteGroup.Commands, r.Group));
        palette.ExecuteSelectedCommand.Execute(null);
        Assert.True(ran);
        Assert.False(palette.IsOpen);

        // QuickOpen (Objects mode) shows only objects, and executes object callback.
        palette.Open(CommandPaletteMode.Objects);
        Assert.All(palette.Results, r => Assert.Equal(CommandPaletteGroup.Objects, r.Group));
        palette.SearchText = "cust";
        var cust = Assert.Single(palette.Results, r => r.Title == "CUSTOMERS");
        palette.ExecuteItemCommand.Execute(cust);
        Assert.Equal((DatabaseObjectType.Table, "CUSTOMERS"), (openedObject!.Value.Type, openedObject.Value.Name));

        // Prefix @ in All mode filters to objects only.
        palette.Open(CommandPaletteMode.All);
        palette.SearchText = "@trg";
        Assert.Single(palette.Results, r => r.Title == "TRG_CUST_BI");

        // Saved connections: connected focuses Explorer, disconnected opens saved.
        palette.SearchText = "SalesDB";
        palette.ExecuteItemCommand.Execute(palette.Results.First(r => r.Group == CommandPaletteGroup.Connections && r.Title == "SalesDB"));
        Assert.NotNull(focusedDb);

        palette.Open(CommandPaletteMode.All);
        palette.SearchText = "ArchiveDB";
        palette.ExecuteItemCommand.Execute(palette.Results.First(r => r.Group == CommandPaletteGroup.Connections && r.Title == "ArchiveDB"));
        Assert.Same(savedTwo, openedSaved);

        // Recent execution.
        palette.Open(CommandPaletteMode.All);
        palette.SearchText = "other.fdb";
        palette.ExecuteItemCommand.Execute(palette.Results.First(r => r.Group == CommandPaletteGroup.Recent));
        Assert.NotNull(openedRecent);
    }

    [Fact]
    public async Task ObjectIndex_InvalidatesOnSchemaChanged_AndClearsOnDisconnect()
    {
        var commands = new CommandRegistry();
        var coordinator = TestData.Coordinator(new FakeDialogService(), _connections, _temp.Saved);
        var explorer = new ExplorerViewModel(_connections, _temp.Saved, coordinator);
        var recent = _temp.CreateRecent(_connections);

        var session = new FakeSession("C:/data/one.fdb")
        {
            Outline = new SchemaOutline
            {
                Relations = [new() { Name = "T1", IsView = false, IsSystem = false, Columns = [], PrimaryKey = [] }],
                Routines = [],
                Packages = [],
                ForeignKeys = [],
            },
        };
        var active = _connections.Add(session);

        var palette = new CommandPaletteViewModel(
            commands, _connections, explorer, _temp.Saved, recent,
            (_, _, _) => { }, _ => { }, _ => { }, _ => { });

        palette.Open(CommandPaletteMode.Objects);
        await WaitUntilAsync(() => !palette.IsLoadingObjects);
        Assert.Contains(palette.Results, r => r.Title == "T1");

        session.Outline = new SchemaOutline
        {
            Relations = [new() { Name = "T2", IsView = false, IsSystem = false, Columns = [], PrimaryKey = [] }],
            Routines = [],
            Packages = [],
            ForeignKeys = [],
        };
        active.NotifySchemaChanged(DatabaseObjectType.Table);

        palette.Open(CommandPaletteMode.Objects);
        await WaitUntilAsync(() => !palette.IsLoadingObjects);
        Assert.Contains(palette.Results, r => r.Title == "T2");
        Assert.DoesNotContain(palette.Results, r => r.Title == "T1");

        _connections.Disconnect(active);
        palette.Open(CommandPaletteMode.Objects);
        Assert.Empty(palette.Results);
    }

    [Fact]
    public void MoveSelection_WrapsOnStepOne_AndClampsOnPageStep()
    {
        var commands = new CommandRegistry();
        commands.Register("c1", "Alpha", new RelayCommand(() => { }));
        commands.Register("c2", "Beta", new RelayCommand(() => { }));
        commands.Register("c3", "Gamma", new RelayCommand(() => { }));

        var coordinator = TestData.Coordinator(new FakeDialogService(), _connections, _temp.Saved);
        var explorer = new ExplorerViewModel(_connections, _temp.Saved, coordinator);
        var palette = new CommandPaletteViewModel(
            commands, _connections, explorer, _temp.Saved, _temp.CreateRecent(_connections),
            (_, _, _) => { }, _ => { }, _ => { }, _ => { });

        palette.Open(CommandPaletteMode.All);
        Assert.Equal("Alpha", palette.SelectedItem?.Title);

        palette.MoveSelection(-1);
        Assert.Equal("Gamma", palette.SelectedItem?.Title);

        palette.MoveSelection(1);
        Assert.Equal("Alpha", palette.SelectedItem?.Title);

        palette.MoveSelection(8);
        Assert.Equal("Gamma", palette.SelectedItem?.Title);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
            await Task.Delay(10);
        Assert.True(condition());
    }
}
