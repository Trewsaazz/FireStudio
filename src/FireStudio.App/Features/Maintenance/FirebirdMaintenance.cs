using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using FireStudio.App.Connections;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Resources;
using FireStudio.Bridge;

namespace FireStudio.App.Features.Maintenance;

public sealed record SecondaryDatabaseFile(string Path, int StartPage, int LengthPages);

internal sealed class FirebirdMaintenance(ConnectionSettings settings, string runtime)
{
    internal static bool IsLocal(ConnectionSettings settings) => string.IsNullOrWhiteSpace(settings.Host);

    internal static string Target(ConnectionSettings settings, string path)
    {
        if (IsLocal(settings))
            return Path.GetFullPath(path);
        var host = settings.Host.Contains(':') && !settings.Host.StartsWith('[')
            ? $"[{settings.Host}]" : settings.Host;
        return string.Create(CultureInfo.InvariantCulture, $"inet://{host}:{settings.Port}/{path}");
    }

    internal async Task BackupAsync(string path, bool metadataOnly, IProgress<string> output, CancellationToken token)
    {
        var destination = Path.GetFullPath(path);
        if (IsLocal(settings) && SameLocalPath(settings.Database, destination))
            throw new IOException(Strings.Maintenance_SameSource);
        var directory = Path.GetDirectoryName(destination)!;
        var temporary = Path.Combine(directory, $".firestudio-{Guid.NewGuid():N}.fbk");
        try
        {
            var args = new List<string> { "-backup_database", "-verbose" };
            if (metadataOnly)
                args.Add("-meta_data");
            args.Add(Target(settings, settings.Database));
            args.Add(temporary);
            await RunAsync("gbak", args, output, token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    internal Task RestoreAsync(string backup, string database, bool overwrite, IProgress<string> output, CancellationToken token)
    {
        if (IsLocal(settings) && SameLocalPath(backup, database))
            throw new IOException(Strings.Maintenance_SameSource);
        return RunAsync("gbak",
            [overwrite ? "-replace_database" : "-create_database", "-verbose", Path.GetFullPath(backup), Target(settings, database)],
            output, token);
    }

    internal Task ValidateAsync(IProgress<string> output, CancellationToken token) =>
        RunAsync("gfix", ["-validate", "-full", "-no_update", Target(settings, settings.Database)], output, token);

    internal Task RepairAsync(IProgress<string> output, CancellationToken token) =>
        RunAsync("gfix", ["-mend", "-full", Target(settings, settings.Database)], output, token);

    internal Task ShutdownAsync(int timeoutSeconds, bool force, IProgress<string> output, CancellationToken token) =>
        RunAsync("gfix", ["-shutdown", "full", force ? "-force_shutdown" : "-attach",
            timeoutSeconds.ToString(CultureInfo.InvariantCulture), Target(settings, settings.Database)], output, token);

    internal Task BringOnlineAsync(IProgress<string> output, CancellationToken token) =>
        RunAsync("gfix", ["-online", "normal", Target(settings, settings.Database)], output, token);

    internal Task ReadServerAsync(bool log, IProgress<string> output, CancellationToken token) =>
        RunAsync("fbsvcmgr", log ? ["action_get_fb_log"] :
            ["info_server_version", "info_implementation", "info_version", "info_capabilities", "info_get_env",
             "info_get_env_lock", "info_get_env_msg", "info_svr_db_info"], output, token);

    // Firebird's physical statistics (gstat) through the Services Manager, so it works embedded and remote:
    // header, then every user table with its data pages and record versions, and its indexes.
    internal Task StatisticsAsync(IProgress<string> output, CancellationToken token) =>
        RunAsync("fbsvcmgr", ["action_db_stats", "dbname", IsLocal(settings) ? Path.GetFullPath(settings.Database) : settings.Database,
            "sts_data_pages", "sts_idx_pages", "sts_record_versions"], output, token);

    // A user trace session through the Services Manager: it streams events until the process is stopped,
    // which ends the session on the server (cancelling the token kills the process).
    internal Task TraceAsync(string configFile, IProgress<string> output, CancellationToken token) =>
        RunAsync("fbsvcmgr", ["action_trace_start", "trc_name", "FireStudio", "trc_cfg", configFile], output, token);

    internal Task NbackupBackupAsync(int level, string path, IProgress<string> output, CancellationToken token)
    {
        if (level is < 0 or > 2)
            throw new ArgumentOutOfRangeException(nameof(level), "nbackup level must be 0, 1, or 2.");
        var destination = Path.GetFullPath(path);
        if (IsLocal(settings) && SameLocalPath(settings.Database, destination))
            throw new IOException(Strings.Maintenance_SameSource);
        return RunAsync("nbackup",
            ["-B", level.ToString(CultureInfo.InvariantCulture), Target(settings, settings.Database), destination],
            output, token);
    }

    internal Task NbackupRestoreAsync(string targetDatabase, IReadOnlyList<string> backupFiles, IProgress<string> output, CancellationToken token)
    {
        if (backupFiles.Count == 0)
            throw new ArgumentException("At least one backup file is required.", nameof(backupFiles));
        var args = new List<string> { "-R", Target(settings, targetDatabase) };
        foreach (var file in backupFiles)
            args.Add(Path.GetFullPath(file));
        return RunAsync("nbackup", args, output, token);
    }

    internal Task NbackupLockAsync(IProgress<string> output, CancellationToken token) =>
        RunAsync("nbackup", ["-L", Target(settings, settings.Database)], output, token);

    internal Task NbackupUnlockAsync(IProgress<string> output, CancellationToken token) =>
        RunAsync("nbackup", ["-N", Target(settings, settings.Database)], output, token);

    internal Task NbackupFixupAsync(string databaseFile, IProgress<string> output, CancellationToken token) =>
        RunAsync("nbackup", ["-F", Path.GetFullPath(databaseFile)], output, token);

    internal static async Task<IReadOnlyList<SecondaryDatabaseFile>> ReadFilesAsync(IDatabaseSession session, CancellationToken token)
    {
        const string sql = """
            select RDB$FILE_NAME, RDB$FILE_START, RDB$FILE_LENGTH from RDB$FILES
            where coalesce(RDB$SHADOW_NUMBER, 0) = 0 and RDB$FILE_SEQUENCE > 0
            order by RDB$FILE_SEQUENCE
            """;
        var result = await session.ExecuteAsync(sql, cancellationToken: token);
        return result.Rows.Select(row => new SecondaryDatabaseFile((row[0] as string ?? "").TrimEnd(),
            Convert.ToInt32(row[1], CultureInfo.InvariantCulture), Convert.ToInt32(row[2], CultureInfo.InvariantCulture))).ToArray();
    }

    internal static string AddFileSql(string path, int? startPage, int? lengthPages)
    {
        if (startPage is <= 0 || lengthPages is <= 0)
            throw new ArgumentOutOfRangeException(nameof(startPage));
        var start = startPage is { } page ? string.Create(CultureInfo.InvariantCulture, $" starting at page {page}") : "";
        var length = lengthPages is { } pages ? string.Create(CultureInfo.InvariantCulture, $" length {pages} pages") : "";
        return $"alter database add file {Ddl.Literal(path)}{start}{length}";
    }

    internal static bool SameLocalPath(string left, string right) =>
        string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);

    private bool IsLegacyFile()
    {
        // The major ODS is in the first page even when Firebird cannot attach to a shut-down database.
        // See Firebird jrd/ods.h, header_page. Only select the legacy utility for a Firebird 12.x header.
        try
        {
            using var file = new FileStream(settings.Database, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> header = stackalloc byte[20];
            file.ReadExactly(header);
            return header[0] == 1 && BinaryPrimitives.ReadUInt16LittleEndian(header[18..]) == 0x800C;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private async Task RunAsync(string utility, IReadOnlyList<string> args, IProgress<string> output, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ConnectionTransport.EnsureUtilitySettings(settings);
        var toolRuntime = utility == "gfix" && IsLocal(settings) && IsLegacyFile()
            ? Path.Combine(runtime, "firebird3-tools") : runtime;
        var executable = Path.Combine(toolRuntime, utility + ".exe");
        if (!File.Exists(executable))
            throw new IOException(string.Format(CultureInfo.CurrentCulture, Strings.Maintenance_MissingTool, utility));

        var service = utility == "fbsvcmgr";
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = toolRuntime,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        start.Environment["FIREBIRD"] = toolRuntime;
        if (toolRuntime != runtime)
            start.Environment["PATH"] = runtime + Path.PathSeparator + start.Environment["PATH"];
        start.Environment.Remove("ISC_USER");
        start.Environment.Remove("ISC_PASSWORD");
        var password = settings.Password;
        if (service)
        {
            start.ArgumentList.Add(IsLocal(settings) ? "service_mgr" : Target(settings, "service_mgr"));
            if (!string.IsNullOrWhiteSpace(settings.User))
            {
                start.ArgumentList.Add("user");
                start.ArgumentList.Add(settings.User);
            }
            if (!string.IsNullOrWhiteSpace(settings.Role))
            {
                start.ArgumentList.Add("role");
                start.ArgumentList.Add(settings.Role);
            }
            if (!string.IsNullOrEmpty(password))
            {
                start.RedirectStandardInput = true;
                start.StandardInputEncoding = new UTF8Encoding(false);
                start.ArgumentList.Add("fetch_password");
                start.ArgumentList.Add("stdin");
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(settings.User))
                start.Environment["ISC_USER"] = settings.User;
            if (!string.IsNullOrEmpty(password))
                start.Environment["ISC_PASSWORD"] = password;
            if (!string.IsNullOrWhiteSpace(settings.Role))
            {
                start.ArgumentList.Add("-role");
                start.ArgumentList.Add(settings.Role);
            }
        }

        foreach (var argument in args)
            start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception error)
        {
            throw new IOException(string.Format(CultureInfo.CurrentCulture, Strings.Maintenance_MissingTool, utility), error);
        }

        var stdout = PumpAsync(process.StandardOutput);
        var stderr = PumpAsync(process.StandardError);
        try
        {
            if (start.RedirectStandardInput)
            {
                await process.StandardInput.WriteLineAsync(password.AsMemory(), token).ConfigureAwait(false);
                process.StandardInput.Close();
            }
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new IOException(string.Format(CultureInfo.CurrentCulture, Strings.Maintenance_UtilityFailed, utility, process.ExitCode));
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
            await process.WaitForExitAsync().ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            throw;
        }

        async Task PumpAsync(StreamReader reader)
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (!string.IsNullOrEmpty(password))
                    line = line.Replace(password, "…", StringComparison.Ordinal);
                output.Report(line);
            }
        }
    }
}
