using System.IO;
using System.Text;

namespace FireStudio.App.Connections;

// Replaces a file in one step using a unique temporary file in the same folder:
// a crash mid-write or concurrent writer leaves the previous version intact.
internal static class AtomicFile
{
    public static void WriteAllText(string path, string text, Encoding? encoding = null, bool createDirectory = true)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)!;
        if (createDirectory)
            Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            if (encoding is null)
                File.WriteAllText(temporary, text);
            else
                File.WriteAllText(temporary, text, encoding);
            File.Move(temporary, fullPath, overwrite: true);
        }
        finally
        {
            DeleteQuietly(temporary);
        }
    }

    public static void WriteAllLines(string path, IEnumerable<string> lines, Encoding encoding)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllLines(temporary, lines, encoding);
            File.Move(temporary, fullPath, overwrite: true);
        }
        finally
        {
            DeleteQuietly(temporary);
        }
    }

    public static async Task WriteAllTextAsync(
        string path, string text, CancellationToken cancellationToken = default, bool createDirectory = true)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)!;
        if (createDirectory)
            Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(temporary, text, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, fullPath, overwrite: true);
        }
        finally
        {
            DeleteQuietly(temporary);
        }
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
