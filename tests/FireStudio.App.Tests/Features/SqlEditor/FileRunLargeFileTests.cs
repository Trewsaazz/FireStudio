using System.IO;
using System.Text;
using FireStudio.App.Connections;
using FireStudio.App.Features.Scripts;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.SqlEditor;

[CollectionDefinition(nameof(FileRunLargeFileTests), DisableParallelization = true)]
public sealed class FileRunMemoryCollection { }

// Run Script File promises "large files streamed from disk": the run must not hold the file (or one entry per
// statement) in memory. A real ~64 MB file goes through the real encoding probe, hash, analysis and run passes.
[Collection(nameof(FileRunLargeFileTests))]
public sealed class FileRunLargeFileTests : IDisposable
{
    private const int Statements = 8_000;
    private const int PaddingChars = 8_000;

    private readonly ConnectionManager _connections = new(NullLogger<ConnectionManager>.Instance);
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"firestudio-large-{Guid.NewGuid():N}.sql");

    public void Dispose()
    {
        _connections.Dispose();
        File.Delete(_path);
    }

    [Fact]
    public async Task FileRun_OfA64MbFile_StreamsWithBoundedMemory()
    {
        var padding = "-- " + new string('x', PaddingChars) + "\n";
        await using (var writer = new StreamWriter(_path, append: false, new UTF8Encoding(false), 1 << 16))
        {
            for (var i = 1; i <= Statements; i++)
                await writer.WriteAsync($"{padding}insert into t values ({i}, 'café ünï {i}');\n");
        }

        var size = new FileInfo(_path).Length;
        Assert.InRange(size, 60L * 1024 * 1024, 80L * 1024 * 1024);

        var executed = 0;
        var baseline = 0L;
        var peak = 0L;
        var editorSession = new FakeSession();
        editorSession.Query = (sql, _) =>
        {
            // The fake keeps every executed statement; drop them so the test measures the run, not the fake.
            if (++executed % 1_000 == 0)
            {
                editorSession.ExecutedSql.Clear();
                editorSession.ExecutedParameters.Clear();
                peak = Math.Max(peak, GC.GetTotalMemory(forceFullCollection: true) - baseline);
            }
            return FakeSession.DefaultQueryResult(sql);
        };
        var connection = _connections.Add(new FakeSession { Another = editorSession });
        using var editor = new SqlEditorViewModel(_connections, connection, "employee.fdb", 1, new FakeDialogService());
        editor.ConfigureFileRun(_path, new UTF8Encoding(false, true), size);
        editor.ScriptMode = ScriptMode.EachStatement;

        // The entire process contributes to this measurement. The collection runs without other tests.
        baseline = GC.GetTotalMemory(forceFullCollection: true);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await editor.RunScriptCommand.ExecuteAsync(null);
        clock.Stop();

        TestContext.Current.TestOutputHelper!.WriteLine(
            $"{size} bytes, {Statements} statements, {clock.Elapsed.TotalSeconds:F2} s, peak retained growth {peak / 1024} KB, log rows {editor.FilteredLogRows.Count}, summary: {editor.Summary}");
        Assert.Equal(0, editor.ScriptErrorCount);
        Assert.Equal(Statements, executed);
        Assert.Equal(1.0, editor.ProgressValue, 3);
        Assert.True(editor.FilteredLogRows.Count <= new ScriptOptions().LogSuccessLimit + 10, "success log rows must be capped");
        // Retained memory must not scale with the 64 MB file: ~8,000 log rows (about 1 KB each) are the legitimate growth.
        Assert.True(peak < 25L * 1024 * 1024, $"retained growth {peak} bytes for a {size}-byte file");
    }
}
