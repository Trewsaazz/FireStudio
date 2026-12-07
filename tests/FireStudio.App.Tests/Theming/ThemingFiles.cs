using System.IO;
using FireStudio.App.Theming;

namespace FireStudio.App.Tests.Theming;

// Where the theme sources are: the tests read the committed files in src/FireStudio.App/Theming.
internal static class ThemingFiles
{
    public static string Directory { get; } = Path.Combine(FindRepositoryRoot(), "src", "FireStudio.App", "Theming");

    public static string TokenFile => Path.Combine(Directory, "design-tokens.json");

    public static string Palette(AppTheme theme) => Path.Combine(Directory, "Palettes", $"{theme}.xaml");

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "FireStudio.sln")))
                return directory.FullName;
        throw new InvalidOperationException("FireStudio.sln was not found above the test binaries.");
    }
}
