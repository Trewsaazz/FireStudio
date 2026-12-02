using System.IO;

namespace FireStudio.App.Diagnostics;

// Where FireStudio writes its log files: %LOCALAPPDATA%\FireStudio\logs, one file per day.
public sealed class LogFiles
{
    public LogFiles()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FireStudio", "logs"))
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
