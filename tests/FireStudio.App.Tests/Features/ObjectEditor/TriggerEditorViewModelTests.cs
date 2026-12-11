using FireStudio.App.Connections;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.ObjectEditor;

public sealed class TriggerEditorViewModelTests
{
    [Fact]
    public async Task NewDmlTrigger_LoadsTablesAndViews_AndBuildsCreateTrigger()
    {
        var session = new FakeSession()
            .WithObjects(DatabaseObjectType.Table, "ORDERS")
            .WithObjects(DatabaseObjectType.View, "ACTIVE_ORDERS");
        var editor = new TriggerEditorViewModel(new ActiveConnection(session, null), "employee.fdb", name: null);
        await editor.LoadAsync();

        Assert.Equal(["ACTIVE_ORDERS", "ORDERS"], editor.Relations);
        editor.NewName = "orders_bi";
        editor.Table = "ORDERS";
        editor.OnUpdate = true;
        editor.PositionText = "5";
        editor.Body = "begin\n  new.id = 1;\nend";

        Assert.True(editor.HasChanges);
        Assert.Contains("create trigger \"ORDERS_BI\" for \"ORDERS\"", editor.Script);
        Assert.Contains("active before insert or update position 5", editor.Script);
    }

    [Fact]
    public async Task NewDatabaseAndDdlTriggers_BuildExpectedStatements()
    {
        var editor = new TriggerEditorViewModel(new ActiveConnection(new FakeSession(), null), "employee.fdb", name: null);
        await editor.LoadAsync();

        editor.NewName = "on_tx";
        editor.Kind = TriggerKind.Database;
        editor.DatabaseEvent = "TRANSACTION START";
        editor.Body = "begin\nend";
        Assert.Contains("active on transaction start position 0", editor.Script);

        editor.Kind = TriggerKind.Ddl;
        editor.Timing = TriggerTiming.After;
        editor.DdlEvents = "CREATE TABLE OR ALTER TABLE";
        Assert.Contains("active after CREATE TABLE OR ALTER TABLE position 0", editor.Script);
    }

    [Fact]
    public async Task LoadedTrigger_TogglingActiveOnly_EmitsAlterTriggerActive()
    {
        var session = new FakeSession();
        session.Definitions["ORDERS_BI"] = new TriggerDefinition
        {
            Name = "ORDERS_BI",
            Description = string.Empty,
            Kind = TriggerKind.Dml,
            Table = "ORDERS",
            Timing = TriggerTiming.Before,
            OnInsert = true,
            OnUpdate = false,
            OnDelete = false,
            DatabaseEvent = string.Empty,
            DdlEvents = string.Empty,
            Active = true,
            Position = 0,
            Source = "begin\n  new.id = 1;\nend",
            EngineName = string.Empty,
            Entrypoint = string.Empty,
            SqlSecurity = string.Empty,
            IsSystem = false,
        };
        var editor = new TriggerEditorViewModel(new ActiveConnection(session, null), "employee.fdb", "ORDERS_BI");
        await editor.LoadAsync();

        Assert.False(editor.HasChanges);
        editor.Active = false;
        Assert.True(editor.HasChanges);
        Assert.Equal("alter trigger \"ORDERS_BI\" inactive;", editor.Script);
    }

    [Fact]
    public async Task SystemTrigger_IsReadOnly()
    {
        var session = new FakeSession();
        session.Definitions["RDB$SYS_TRG"] = new TriggerDefinition
        {
            Name = "RDB$SYS_TRG",
            Description = string.Empty,
            Kind = TriggerKind.Dml,
            Table = "RDB$RELATIONS",
            Timing = TriggerTiming.Before,
            OnInsert = true,
            Active = true,
            Position = 0,
            Source = string.Empty,
            EngineName = string.Empty,
            Entrypoint = string.Empty,
            SqlSecurity = string.Empty,
            IsSystem = true,
        };
        var editor = new TriggerEditorViewModel(new ActiveConnection(session, null), "employee.fdb", "RDB$SYS_TRG");
        await editor.LoadAsync();

        Assert.True(editor.IsSystem);
        Assert.False(editor.CanEditDefinition);
        Assert.False(editor.CanEditActive);
        editor.Active = false;
        Assert.False(editor.HasChanges);
    }
}
