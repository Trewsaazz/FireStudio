using System.IO;

namespace FireStudio.App.Connections;

// The data root used by saved connections, settings, sessions and other user stores.
public static class AppDataFolder
{
    // The folder name used before the project was renamed to FireStudio.
    private const string LegacyName = "Brezee";

    private static readonly string Root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    internal static string? PortablePath { get; } = FindPortablePath(AppContext.BaseDirectory);

    public static string Path { get; } = PortablePath ?? System.IO.Path.Combine(Root, "FireStudio");

    internal static string? FindPortablePath(string executableDirectory) =>
        File.Exists(System.IO.Path.Combine(executableDirectory, "FireStudio.portable"))
            ? System.IO.Path.Combine(executableDirectory, "FireStudioData")
            : null;

    internal static void PreparePortableDirectory(string directory)
    {
        Directory.CreateDirectory(directory);
        using var probe = new FileStream(System.IO.Path.Combine(directory, System.IO.Path.GetRandomFileName()),
            FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    // Moves %APPDATA%\Brezee to %APPDATA%\FireStudio once, so saved connections (and their
    // encrypted passwords) survive the rename. Must run before the connection stores load.
    public static bool MigrateLegacyData() => PortablePath is null &&
        MigrateLegacyData(System.IO.Path.Combine(Root, LegacyName), Path);

    // Returns true if it moved the legacy folder; does nothing if there is none or the new one
    // already exists (it never merges or overwrites).
    public static bool MigrateLegacyData(string legacyPath, string currentPath)
    {
        if (!Directory.Exists(legacyPath) || Directory.Exists(currentPath))
            return false;

        Directory.Move(legacyPath, currentPath);
        return true;
    }
}
