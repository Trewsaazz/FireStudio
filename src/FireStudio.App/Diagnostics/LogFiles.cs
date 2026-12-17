using System.IO;
using FireStudio.App.Connections;

namespace FireStudio.App.Diagnostics;

// One file per day, in the local profile or under the portable data directory.
public sealed class LogFiles
{
    public LogFiles()
        : this(Path.Combine(AppDataFolder.PortablePath ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FireStudio"), "logs"))
    {
    }

    public LogFiles(string directory)
    {
        Directory = directory;
    }

    public string Directory { get; }

    // Serilog adds the date before the extension: firestudio-20260923.log.
    public string FilePattern => Path.Combine(Directory, "firestudio-.log");

    public const int RetainedDays = 14;
}
