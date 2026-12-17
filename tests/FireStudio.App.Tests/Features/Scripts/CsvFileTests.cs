using System.IO;
using FireStudio.App.Features.Scripts;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Scripts;

public sealed class CsvFileTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterruptedExport_PreservesDestinationAndCleansUpTemporaryFile(bool cancel)
    {
        var folder = Directory.CreateTempSubdirectory("firestudio-csv-");
        var path = Path.Combine(folder.FullName, "data.csv");
        File.WriteAllText(path, "old");
        using var cts = new CancellationTokenSource();
        try
        {
            async Task Write(TextWriter writer)
            {
                await ScriptOutput.WriteAsync(writer, [new ResultColumn { Name = "NAME" }],
                    [["new"]], cts.Token);
                if (!cancel)
                    throw new IOException("Write failed.");
                cts.Cancel();
            }

            if (cancel)
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ScriptOutput.SaveCsvAsync(path, Write, cts.Token));
            else
                await Assert.ThrowsAsync<IOException>(() => ScriptOutput.SaveCsvAsync(path, Write, cts.Token));

            Assert.Equal("old", File.ReadAllText(path));
            Assert.Equal(path, Assert.Single(Directory.GetFiles(folder.FullName)));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Csv_DistinguishesNullEmptyAndQuotedMultilineText()
    {
        using var writer = new StringWriter { NewLine = "\r\n" };
        await ScriptOutput.WriteAsync(writer, [new ResultColumn { Name = "Full,name" }],
            [[null], [""], ["NULL"], ["Díaz, \"A\"\nMadrid"]], TestContext.Current.CancellationToken);

        Assert.Equal("\"Full,name\"\r\nNULL\r\n\"\"\r\n\"NULL\"\r\n\"Díaz, \"\"A\"\"\nMadrid\"\r\n", writer.ToString());
    }
}
