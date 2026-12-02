using System.Windows.Input;
using FireStudio.App.Connections;
using FireStudio.App.Resources;
using FireStudio.App.Shell;

namespace FireStudio.App.Features.Welcome;

// Start page shown when FireStudio opens: a way to connect, and the recently used databases.
public sealed class WelcomeViewModel : DocumentViewModel
{
    public WelcomeViewModel(string coreVersion, RecentConnections recent, ICommand openRecent, ICommand connect)
        : base("welcome", Strings.Welcome_Title)
    {
        CoreVersion = coreVersion;
        Recent = recent;
        OpenRecentCommand = openRecent;
        ConnectCommand = connect;
    }

    public string CoreVersion { get; }

    public RecentConnections Recent { get; }

    // Takes the RecentConnection to open as parameter.
    public ICommand OpenRecentCommand { get; }

    public ICommand ConnectCommand { get; }
}
