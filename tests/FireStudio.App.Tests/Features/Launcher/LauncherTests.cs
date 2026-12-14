using System.IO;
using System.Windows.Input;
using FireStudio.App.Connections;
using FireStudio.App.Features.Launcher;
using FireStudio.App.Licensing;
using FireStudio.App.Tests.Features.Welcome;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.Launcher;

[Collection(nameof(MotionSettings))]
public sealed class LauncherTests : IDisposable
{
    private readonly TempSavedConnections _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void RecentItems_AreCappedAtEight_AndMarkProductionConnections()
    {
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var saved = _temp.Saved;
        var prod = new SavedConnection
        {
            Id = Guid.NewGuid(),
            Name = "Prod DB",
            Database = "C:/data/prod.fdb",
            IsLocal = true,
            IsProduction = true,
        };
        saved.Add(prod);

        var recent = _temp.CreateRecent(connections);
        for (var i = 0; i < 10; i++)
        {
            recent.Items.Add(new RecentConnection
            {
                Name = $"DB {i}",
                Database = $"C:/data/db{i}.fdb",
                IsLocal = true,
                SavedConnectionId = i == 0 ? prod.Id : null,
                LastUsed = DateTimeOffset.UtcNow.AddMinutes(-i),
            });
        }

        var vm = new LauncherViewModel("0.1.0", recent, saved, _temp.License(), TimeProvider.System);

        Assert.Equal(LauncherViewModel.MaxRecentItems, vm.RecentItems.Count);
        Assert.True(vm.RecentItems[0].IsProduction);
        Assert.All(vm.RecentItems.Skip(1), item => Assert.False(item.IsProduction));
    }

    [Fact]
    public void KeyboardAndActions_RaiseExpectedLauncherResult()
    {
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var recent = _temp.CreateRecent(connections);
        recent.Items.Add(new RecentConnection { Name = "Second", Database = "C:/data/second.fdb", IsLocal = true, LastUsed = DateTimeOffset.UtcNow });
        recent.Items.Add(new RecentConnection { Name = "First", Database = "C:/data/first.fdb", IsLocal = true, LastUsed = DateTimeOffset.UtcNow.AddMinutes(-5) });

        var vm = new LauncherViewModel("0.1.0", recent, _temp.Saved, _temp.License(), TimeProvider.System);
        LauncherResult? result = null;
        vm.Completed += (_, r) => result = r;

        Assert.Equal("Second", vm.SelectedRecent?.Name);
        vm.MoveSelection(1);
        Assert.Equal("First", vm.SelectedRecent?.Name);
        vm.ChooseSelected();
        Assert.Equal(LauncherActionKind.OpenRecent, result?.Kind);
        Assert.Equal("First", result?.Recent?.Name);

        vm.ChooseNewConnection();
        Assert.Equal(LauncherActionKind.NewConnection, result?.Kind);

        vm.ChooseOpenFile();
        Assert.Equal(LauncherActionKind.OpenLocalFile, result?.Kind);

        vm.Dismiss();
        Assert.Equal(LauncherActionKind.OpenMainWindow, result?.Kind);
    }

    [Fact]
    public void LauncherWindow_ReducedMotion_SkipsEntranceAnimation_AndHandlesEscape() => Sta.Run(() =>
    {
        using var motion = MotionSettings.Current.OverrideForTest(false);
        using var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var vm = new LauncherViewModel("0.1.0", _temp.CreateRecent(connections), _temp.Saved, _temp.License(), TimeProvider.System);
        var window = new LauncherWindow(vm);
        window.Show();
        try
        {
            var brand = (System.Windows.FrameworkElement)window.FindName("BrandColumn");
            Assert.Equal(1, brand.Opacity);

            vm.Dismiss();
            Assert.Equal(LauncherActionKind.OpenMainWindow, window.Result.Kind);
        }
        finally
        {
            if (window.IsVisible)
                window.Close();
        }
    });
}
