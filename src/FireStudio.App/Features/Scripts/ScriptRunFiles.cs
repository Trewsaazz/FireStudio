using System.IO;
using System.Security.Cryptography;
using System.Text;
using FireStudio.App.Resources;

namespace FireStudio.App.Features.Scripts;

// Hold read-sharing handles across analysis and execution. This also protects inputs opened
// through another spelling of the same path from truncation by OUTPUT.
internal sealed class ScriptRunFiles : IDisposable
{
    internal sealed record Revision(string Digest, Encoding Encoding);
    private readonly Dictionary<string, FileStream> _handles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Revision> _revisions = new(StringComparer.OrdinalIgnoreCase);
    internal IReadOnlyDictionary<string, Revision> Revisions => _revisions;

    internal async Task ValidateAsync(IReadOnlyDictionary<string, Revision> expected, CancellationToken token)
    {
        foreach (var (path, revision) in expected)
        {
            using var reader = await OpenAsync(path, revision.Encoding, token);
            if (_revisions[path].Digest != revision.Digest)
                throw new IOException(string.Format(Strings.Script_SourceChanged, path));
        }
    }

    internal async Task<TextReader> OpenAsync(string path, Encoding? selected, CancellationToken token)
    {
        if (!_revisions.TryGetValue(path, out var revision))
        {
            var handle = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
            try
            {
                var digest = Convert.ToHexString(await SHA256.HashDataAsync(handle, token));
                using var preview = await Task.Run(() => ScriptFileEncoding.Open(path, token, selected), token);
                revision = new Revision(digest, preview.CurrentEncoding);
                _handles.Add(path, handle);
                _revisions.Add(path, revision);
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }
        return ScriptFileEncoding.Open(path, token, revision.Encoding);
    }

    public void Dispose()
    {
        foreach (var handle in _handles.Values)
            handle.Dispose();
        _handles.Clear();
    }
}
