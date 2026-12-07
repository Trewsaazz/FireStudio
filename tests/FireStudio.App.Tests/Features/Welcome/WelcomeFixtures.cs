using System.Windows.Input;
using FireStudio.App.Commands;
using FireStudio.App.Connections;
using FireStudio.App.Features.Welcome;
using FireStudio.App.Licensing;
using FireStudio.App.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.Welcome;

// Builds a WelcomeViewModel on temporary stores, with commands that do nothing and the shortcuts the
// shell registers.
internal static class WelcomeFixtures
{
    public static WelcomeViewModel Create(TempSavedConnections temp, ILicenseService? license = null, TimeProvider? clock = null)
    {
        var connections = new ConnectionManager(NullLogger<ConnectionManager>.Instance);
        var commands = new CommandRegistry();
        commands.Register("file.connect", "Connect", NoOpCommand.Instance, new KeyGesture(Key.O, ModifierKeys.Control | ModifierKeys.Shift));
        commands.Register("sql.new", "New SQL", NoOpCommand.Instance, new KeyGesture(Key.N, ModifierKeys.Control));
        commands.Register("query.newBuilder", "New Query", NoOpCommand.Instance, new KeyGesture(Key.N, ModifierKeys.Control | ModifierKeys.Shift));
        commands.Register("tools.preferences", "Preferences", NoOpCommand.Instance, new KeyGesture(Key.OemComma, ModifierKeys.Control, "Ctrl+,"));

        return new WelcomeViewModel(
            "0.1.0",
            temp.CreateRecent(connections),
            temp.Saved,
            NoOpCommand.Instance,
            NoOpCommand.Instance,
            NoOpCommand.Instance,
            NoOpCommand.Instance,
            commands,
            license ?? new LocalLicenseService(),
            clock ?? TimeProvider.System);
    }

    private sealed class NoOpCommand : ICommand
    {
        public static NoOpCommand Instance { get; } = new();
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) { }
    }
}
