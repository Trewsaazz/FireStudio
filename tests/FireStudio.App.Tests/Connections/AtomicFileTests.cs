using System.IO;
using FireStudio.App.Connections;

namespace FireStudio.App.Tests.Connections;

public sealed class AtomicFileTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"firestudio-atomic-{Guid.NewGuid():N}");

    public AtomicFileTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void WriteAllText_CreatesAndOverwrites_WithoutLeavingTempFiles()
    {
        var path = Path.Combine(_directory, "sub", "data.json");

        AtomicFile.WriteAllText(path, "first");
        Assert.Equal("first", File.ReadAllText(path));

        AtomicFile.WriteAllText(path, "second");
        Assert.Equal("second", File.ReadAllText(path));

        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
    }

    [Fact]
    public void WriteAllText_WhenMoveFails_DeletesTemporaryFile()
    {
        // A directory at the destination makes File.Move fail after writing the temp file.
        var destination = Path.Combine(_directory, "occupied");
        Directory.CreateDirectory(destination);

        var ex = Assert.ThrowsAny<Exception>(() => AtomicFile.WriteAllText(destination, "data"));
        Assert.True(ex is IOException or UnauthorizedAccessException);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }
}
