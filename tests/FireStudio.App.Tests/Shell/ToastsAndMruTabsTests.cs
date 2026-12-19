using System.IO;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.Output;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Features.Welcome;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FireStudio.App.Tests.Shell;

public sealed class ToastsAndMruTabsTests : IDisposable
{
    private readonly TempSavedConnections _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void ToastService_CapsAtThreeDismissesAndRespectsSetting()
    {
        var toasts = new ToastService(_temp.Settings, TimeProvider.System, enableAutoDismissTimer: false);

        toasts.Show("T1", "M1", ToastSeverity.Info);
        toasts.Show("T2", "M2", ToastSeverity.Success);
        toasts.Show("T3", "M3", ToastSeverity.Warning);
        toasts.Show("T4", "M4", ToastSeverity.Error);

        Assert.Equal(3, toasts.ActiveToasts.Count);
        Assert.DoesNotContain(toasts.ActiveToasts, t => t.Title == "T1");
        Assert.Equal("T4", toasts.ActiveToasts[^1].Title);

        var t2Id = toasts.ActiveToasts.First(t => t.Title == "T2").Id;
        toasts.Dismiss(t2Id);
        Assert.Equal(2, toasts.ActiveToasts.Count);
        Assert.DoesNotContain(toasts.ActiveToasts, t => t.Id == t2Id);

        _temp.Settings.Update(s => s with { ShowToastNotifications = false });
        toasts.Show("Suppressed", "Should not appear", ToastSeverity.Info);
        Assert.Equal(2, toasts.ActiveToasts.Count);
    }

    [Fact]
    public void SetupWizard_ShowToastNotifications_PersistsAndResetsOnStep4Default()
    {
        var wizard = new SetupWizardViewModel(_temp.Settings);

        Assert.True(wizard.ShowToastNotifications);

        wizard.ShowToastNotifications = false;
        Assert.False(_temp.Settings.Current.ShowToastNotifications);

        wizard.CurrentStep = 4;
        wizard.UseDefaultCommand.Execute(null);
        Assert.True(wizard.ShowToastNotifications);
        Assert.True(_temp.Settings.Current.ShowToastNotifications);
    }

    [Fact]
    public void WelcomeViewModel_ExposesSetupWizardCommandWhenProvided()
    {
        var commands = new CommandRegistry();
        commands.Register("file.connect", "Connect", new RelayCommand(() => { }));
        commands.Register("sql.new", "New SQL", new RelayCommand(() => { }));
        commands.Register("query.newBuilder", "New Query", new RelayCommand(() => { }));
        commands.Register("tools.preferences", "Preferences", new RelayCommand(() => { }));
        var setupCommand = new RelayCommand(() => { });

        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var welcome = new WelcomeViewModel(
            "1.2.0",
            _temp.CreateRecent(connections),
            _temp.Saved,
            new RelayCommand(() => { }),
            new RelayCommand(() => { }),
            commands["file.connect"],
            new RelayCommand(() => { }),
            commands,
            _temp.License(),
            TimeProvider.System,
            setupCommand);

        Assert.True(welcome.HasSetupWizardCommand);
        Assert.Same(setupCommand, welcome.SetupWizardCommand);
    }

    [Fact]
    public async Task Shell_ReopenClosedTab_And_SwitchRecentTab_Work()
    {
        var dialogs = new FakeDialogService { ConfirmAnswer = true };
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var coordinator = TestData.Coordinator(dialogs, connections, _temp.Saved);
        var explorer = new ExplorerViewModel(connections, _temp.Saved, coordinator);
        var commands = new CommandRegistry();

        var shell = new ShellViewModel(
            commands,
            coordinator,
            connections,
            _temp.CreateRecent(connections),
            explorer,
            new OutputViewModel(),
            new DependenciesViewModel(connections),
            new DebuggerViewModel(new DebuggerService(), dialogs, new BreakpointStore(null), _temp.Settings),
            dialogs,
            _temp.History,
            _temp.Session,
            _temp.Builders,
            _temp.Settings,
            _temp.Saved,
            _temp.License(),
            TimeProvider.System,
            NullLogger<ShellViewModel>.Instance);

        var target = new SqlEditorTarget(null, "localhost", 3050, "test.fdb", "SYSDBA", "test");
        var tab1 = new SqlEditorViewModel(connections, target, 1, dialogs) { Text = "SELECT 1 FROM RDB$DATABASE" };
        var tab2 = new SqlEditorViewModel(connections, target, 2, dialogs) { Text = "SELECT 2 FROM RDB$DATABASE" };
        var tab3 = new SqlEditorViewModel(connections, target, 3, dialogs) { Text = "SELECT 3 FROM RDB$DATABASE" };

        shell.Documents.Add(tab1);
        shell.Documents.Add(tab2);
        shell.Documents.Add(tab3);

        shell.ActiveDocument = tab1;
        shell.ActiveDocument = tab2;
        shell.ActiveDocument = tab3;

        shell.Commands["shell.mruTabSwitcher"].Execute(null);
        Assert.Same(tab2, shell.ActiveDocument);

        shell.Commands["shell.mruTabSwitcher"].Execute(null);
        Assert.Same(tab3, shell.ActiveDocument);

        await shell.CloseDocumentAsync(tab2);
        Assert.DoesNotContain(tab2, shell.Documents);

        shell.Commands["shell.reopenClosedTab"].Execute(null);
        var reopened = shell.Documents.OfType<SqlEditorViewModel>().FirstOrDefault(d => d.Text == "SELECT 2 FROM RDB$DATABASE");
        Assert.NotNull(reopened);
        Assert.Same(reopened, shell.ActiveDocument);
    }
}
