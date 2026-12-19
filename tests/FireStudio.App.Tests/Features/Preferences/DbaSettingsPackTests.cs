using System.Globalization;
using System.IO;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Dependencies;
using FireStudio.App.Features.Explorer;
using FireStudio.App.Features.Output;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.TableData;
using FireStudio.App.Features.Welcome;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FireStudio.App.Tests.Features.Preferences;

public sealed class DbaSettingsPackTests : IDisposable
{
    private readonly TempSavedConnections _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void SettingsStore_RoundTripsAndClampsDbaSettings()
    {
        var path = Path.Combine(Path.GetTempPath(), $"fs-dbaset-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SettingsStore(path, NullLogger<SettingsStore>.Instance);
            store.Update(s => s with
            {
                SingleInstanceMode = false,
                LongRunNotifySeconds = 99999,
                EditorTabSize = 1,
                EditorInsertSpaces = false,
                DefaultAutoCommit = false,
                DefaultTransactionIsolation = TransactionIsolation.Snapshot,
                GridDateFormat = GridDateFormat.Local,
                GridUseThousandsSeparator = true,
                TablePageSize = 5,
                ObjectHistoryMaxVersions = 9999,
            });

            Assert.False(SettingsStore.ReadSingleInstanceMode(path));

            var reloaded = new SettingsStore(path, NullLogger<SettingsStore>.Instance);
            Assert.False(reloaded.Current.SingleInstanceMode);
            Assert.Equal(AppSettings.MaxLongRunNotifySeconds, reloaded.Current.LongRunNotifySeconds);
            Assert.Equal(AppSettings.MinTabSize, reloaded.Current.EditorTabSize);
            Assert.False(reloaded.Current.EditorInsertSpaces);
            Assert.False(reloaded.Current.DefaultAutoCommit);
            Assert.Equal(TransactionIsolation.Snapshot, reloaded.Current.DefaultTransactionIsolation);
            Assert.Equal(GridDateFormat.Local, reloaded.Current.GridDateFormat);
            Assert.True(reloaded.Current.GridUseThousandsSeparator);
            Assert.Equal(AppSettings.MinTablePageSize, reloaded.Current.TablePageSize);
            Assert.Equal(AppSettings.MaxObjectHistoryMaxVersions, reloaded.Current.ObjectHistoryMaxVersions);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void ValueFormatter_FormatDisplay_RespectsDateAndThousandsOptions()
    {
        var dt = new DateTime(2026, 9, 23, 14, 5, 0);
        var culture = CultureInfo.GetCultureInfo("en-US");

        Assert.Equal("2026-09-23 14:05:00", ValueFormatter.FormatDisplay(dt, new GridDisplayOptions(GridDateFormat.Iso, false), culture));
        Assert.Equal(dt.ToString("g", culture), ValueFormatter.FormatDisplay(dt, new GridDisplayOptions(GridDateFormat.Local, false), culture));
        Assert.Equal("1234567", ValueFormatter.FormatDisplay(1234567L, new GridDisplayOptions(GridDateFormat.Iso, false), culture));
        Assert.Equal("1,234,567", ValueFormatter.FormatDisplay(1234567L, new GridDisplayOptions(GridDateFormat.Iso, true), culture));
        Assert.Equal("1234567", ValueFormatter.Format(1234567L));
    }

    [Fact]
    public void PreferencesViewModel_DisablesLiveKeywordCasing_WhenKeywordCaseIsAsTyped()
    {
        var vm = new PreferencesViewModel(_temp.Settings, new LicensePageViewModel(_temp.License(), TimeProvider.System));
        Assert.True(vm.CanEnableLiveKeywordCasing);

        vm.KeywordCase = vm.KeywordCases.First(c => c.Value == KeywordCase.AsTyped);
        Assert.False(vm.CanEnableLiveKeywordCasing);

        vm.KeywordCase = vm.KeywordCases.First(c => c.Value == KeywordCase.Lower);
        Assert.True(vm.CanEnableLiveKeywordCasing);
    }

    [Fact]
    public void SetupWizard_PersistsAndResetsNewDbaSettings()
    {
        var wizard = new SetupWizardViewModel(_temp.Settings);
        wizard.EditorTabSize = 2;
        wizard.DefaultAutoCommit = false;
        wizard.GridDateFormat = wizard.GridDateFormats.First(c => c.Value == GridDateFormat.Local);
        wizard.GridUseThousandsSeparator = true;
        wizard.TablePageSize = 500;
        wizard.RememberColumnLayout = false;
        wizard.SingleInstanceMode = false;
        wizard.LongRunNotifySeconds = 10;

        Assert.Equal(2, _temp.Settings.Current.EditorTabSize);
        Assert.False(_temp.Settings.Current.DefaultAutoCommit);
        Assert.Equal(GridDateFormat.Local, _temp.Settings.Current.GridDateFormat);
        Assert.True(_temp.Settings.Current.GridUseThousandsSeparator);
        Assert.Equal(500, _temp.Settings.Current.TablePageSize);
        Assert.False(_temp.Settings.Current.RememberColumnLayout);
        Assert.False(_temp.Settings.Current.SingleInstanceMode);
        Assert.Equal(10, _temp.Settings.Current.LongRunNotifySeconds);

        wizard.CurrentStep = 2;
        wizard.UseDefaultCommand.Execute(null);
        Assert.Equal(AppSettings.DefaultTabSize, wizard.EditorTabSize);
        Assert.True(wizard.DefaultAutoCommit);
        Assert.Equal(GridDateFormat.Iso, wizard.GridDateFormat.Value);
        Assert.False(wizard.GridUseThousandsSeparator);
        Assert.Equal(AppSettings.DefaultTablePageSize, wizard.TablePageSize);
        Assert.True(wizard.RememberColumnLayout);

        wizard.CurrentStep = 4;
        wizard.UseDefaultCommand.Execute(null);
        Assert.True(wizard.SingleInstanceMode);
        Assert.Equal(AppSettings.DefaultLongRunNotifySeconds, wizard.LongRunNotifySeconds);
    }

    [Fact]
    public void Shell_AppliesDefaultAutoCommitAndIsolationToNewSqlTabs()
    {
        _temp.Settings.Update(s => s with
        {
            DefaultAutoCommit = false,
            DefaultTransactionIsolation = TransactionIsolation.Snapshot,
        });

        var dialogs = new FakeDialogService();
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var coordinator = TestData.Coordinator(dialogs, connections, _temp.Saved);
        var explorer = new ExplorerViewModel(connections, _temp.Saved, coordinator);
        var shell = new ShellViewModel(
            new CommandRegistry(),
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

        var session = new FakeSession();
        connections.Add(session);
        explorer.SelectedDatabase = explorer.Databases[0];
        shell.Commands["sql.new"].Execute(null);

        var editor = Assert.Single(shell.Documents.OfType<FireStudio.App.Features.SqlEditor.SqlEditorViewModel>());
        Assert.False(editor.AutoCommit);
        Assert.Equal(TransactionIsolation.Snapshot, editor.Isolation);
    }
}
