using System.IO;
using System.Security.Cryptography;
using System.Text;
using FireStudio.App.Resources;

namespace FireStudio.App.Features.Scripts;

internal sealed class ScriptOutputFile(FileStream stream, string path)
    : StreamWriter(stream, new UTF8Encoding(false, true)), IScriptOutputCheckpointSource
{
    public async Task<ScriptOutputCheckpoint> CheckpointAsync(CancellationToken token)
    {
        await FlushAsync(token);
        return await DescribeAsync(stream, path, token);
    }

    internal static async Task<TextWriter> ResumeAsync(ScriptOutputCheckpoint checkpoint, CancellationToken token)
    {
        var stream = new FileStream(checkpoint.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read,
            65536, FileOptions.Asynchronous);
        try
        {
            if (stream.Length != checkpoint.Length || await DescribeAsync(stream, checkpoint.Path, token) != checkpoint)
                throw new IOException(string.Format(Strings.Script_OutputChanged, checkpoint.Path));
            return new ScriptOutputFile(stream, checkpoint.Path);
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    private static async Task<ScriptOutputCheckpoint> DescribeAsync(FileStream stream, string path, CancellationToken token)
    {
        stream.Position = 0;
        var digest = Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
        return new ScriptOutputCheckpoint(path, stream.Length, digest);
    }
}
