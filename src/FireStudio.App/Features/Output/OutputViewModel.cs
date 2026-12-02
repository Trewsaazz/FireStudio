using System.Collections.ObjectModel;
using FireStudio.App.Resources;
using FireStudio.App.Shell;

namespace FireStudio.App.Features.Output;

// Output panel: a running log of what the application is doing.
public sealed class OutputViewModel : ToolViewModel
{
    public OutputViewModel()
        : base("output", Strings.Output_Title, ToolLocation.Bottom)
    {
    }

    public ObservableCollection<string> Lines { get; } = [];

    public void WriteLine(string message) =>
        Lines.Add($"[{DateTime.Now:HH:mm:ss}] {message}");
}
