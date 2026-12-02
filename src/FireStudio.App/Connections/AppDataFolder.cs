using System.IO;

namespace FireStudio.App.Connections;

// %APPDATA%\FireStudio, where saved and recent connections live.
public static class AppDataFolder
{
    // The folder name used before the project was renamed to FireStudio.
    private const string LegacyName = "Brezee";

    private static readonly string Root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    public static string Path { get; } = System.IO.Path.Combine(Root, "FireStudio");

    // Moves %APPDATA%\Brezee to %APPDATA%\FireStudio once, so saved connections (and their
    // encrypted passwords) survive the rename. Must run before the connection stores load.
    public static bool MigrateLegacyData() => MigrateLegacyData(System.IO.Path.Combine(Root, LegacyName), Path);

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
