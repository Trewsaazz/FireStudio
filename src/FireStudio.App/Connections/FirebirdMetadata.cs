using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Connections;

internal static class FirebirdMetadata
{
    internal static async Task<string> ExtractAsync(ConnectionSettings settings, string runtime, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ConnectionTransport.EnsureUtilitySettings(settings);
        var executable = Path.Combine(runtime, "isql.exe");
        if (!File.Exists(executable))
            throw new IOException(Strings.Metadata_ExtractorMissing);

        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = runtime,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.Environment["FIREBIRD"] = runtime;
        if (!string.IsNullOrEmpty(settings.User))
            start.Environment["ISC_USER"] = settings.User;
        if (!string.IsNullOrEmpty(settings.Password))
            start.Environment["ISC_PASSWORD"] = settings.Password;

        foreach (var argument in new[] { "-q", "-b", "-nod", "-ch", "UTF8", "-extract" })
            start.ArgumentList.Add(argument);
        if (!string.IsNullOrEmpty(settings.Role))
        {
            start.ArgumentList.Add("-r2");
            start.ArgumentList.Add(settings.Role);
        }
        start.ArgumentList.Add(string.IsNullOrEmpty(settings.Host)
            ? Path.GetFullPath(settings.Database)
            : string.Create(CultureInfo.InvariantCulture, $"inet://{settings.Host}:{settings.Port}/{settings.Database}"));

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new IOException(Strings.Metadata_ExtractorStartFailed, ex);
        }

        using var output = new MemoryStream();
        var readOutput = process.StandardOutput.BaseStream.CopyToAsync(output);
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception && process.HasExited) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            await Task.WhenAll(readOutput, errors).ConfigureAwait(false);
            throw;
        }

        await readOutput.ConfigureAwait(false);
        var diagnostics = (await errors.ConfigureAwait(false)).Trim();
        if (process.ExitCode != 0 || diagnostics.Length != 0)
        {
            // Firebird can report a failed metadata query even when the utility exits successfully.
            var password = settings.Password;
            if (!string.IsNullOrEmpty(password))
                diagnostics = diagnostics.Replace(password, "…", StringComparison.Ordinal);
            throw new IOException(diagnostics.Length == 0 ? Strings.Metadata_ExtractorFailed : diagnostics);
        }

        try
        {
            var sql = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(output.GetBuffer(), 0, (int)output.Length);
            return string.IsNullOrWhiteSpace(sql) ? throw new IOException(Strings.Metadata_ExtractorFailed) : sql;
        }
        catch (DecoderFallbackException ex)
        {
            throw new IOException(Strings.Metadata_InvalidEncoding, ex);
        }
    }
}
