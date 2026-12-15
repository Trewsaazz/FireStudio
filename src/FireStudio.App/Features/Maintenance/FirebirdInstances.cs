using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FireStudio.App.Resources;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace FireStudio.App.Features.Maintenance;

public sealed record FirebirdInstance(string Name, string Service, string Version, string Path, uint State)
{
    public string Status => State switch
    {
        1 => Strings.Instances_Stopped,
        2 => Strings.Instances_Starting,
        3 => Strings.Instances_Stopping,
        4 => Strings.Instances_Running,
        7 => Strings.Instances_Paused,
        _ => Strings.Instances_Unknown
    };
}

internal static partial class FirebirdInstances
{
    internal static IReadOnlyList<FirebirdInstance> Read()
    {
        var instances = new List<FirebirdInstance>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var manager = OpenSCManager(null, null, 1);
        using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        foreach (var name in services?.GetSubKeyNames() ?? [])
        {
            using var key = services!.OpenSubKey(name);
            if (key?.GetValue("ImagePath") is not string command || Executable(command) is not { } executable)
                continue;
            using var service = manager.IsInvalid ? null : OpenService(manager, name, 4);
            var state = service is { IsInvalid: false } && QueryServiceStatus(service, out var status) ? status.CurrentState : 0;
            var folder = Path.GetDirectoryName(executable) ?? "";
            paths.Add(folder.TrimEnd(Path.DirectorySeparatorChar));
            var label = key.GetValue("DisplayName") as string;
            instances.Add(new FirebirdInstance(string.IsNullOrEmpty(label) ? name : label, name, Version(executable), folder, state));
        }

        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var installed = root.OpenSubKey(@"SOFTWARE\Firebird Project\Firebird Server\Instances");
            foreach (var name in installed?.GetValueNames() ?? [])
            {
                if (installed!.GetValue(name) is not string directory || string.IsNullOrWhiteSpace(directory))
                    continue;
                var path = directory.TrimEnd(Path.DirectorySeparatorChar);
                if (paths.Contains(path) || paths.Contains(Path.Combine(path, "bin")))
                    continue;
                paths.Add(path);
                var executable = new[] { "firebird.exe", "bin\\fbserver.exe", "bin\\fb_inet_server.exe" }
                    .Select(file => Path.Combine(path, file)).FirstOrDefault(File.Exists);
                instances.Add(new FirebirdInstance(name, "", executable is null ? "" : Version(executable), path, 0));
            }
        }
        return instances.OrderBy(instance => instance.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    internal static string? Executable(string command)
    {
        var match = ServiceExecutable().Match(Environment.ExpandEnvironmentVariables(command));
        var path = match.Groups["path"].Value;
        return Path.GetFileName(path).ToUpperInvariant() is "FIREBIRD.EXE" or "FBSERVER.EXE" or "FBGUARD.EXE" or "FB_INET_SERVER.EXE"
            ? path : null;
    }

    private static string Version(string executable) => File.Exists(executable)
        ? FileVersionInfo.GetVersionInfo(executable).FileVersion ?? "" : "";

    internal static async Task SetRunningAsync(string name, bool running, CancellationToken token)
    {
        using var manager = OpenSCManager(null, null, 1);
        if (manager.IsInvalid)
            throw new Win32Exception();
        // SERVICE_QUERY_STATUS plus SERVICE_START or SERVICE_STOP.
        using var service = OpenService(manager, name, running ? 0x14u : 0x24u);
        if (service.IsInvalid)
            throw new Win32Exception();
        var accepted = running ? StartService(service, 0, IntPtr.Zero) : ControlService(service, 1, out _);
        if (!accepted)
            throw new Win32Exception();

        var deadline = Stopwatch.StartNew();
        var expected = running ? 4u : 1u;
        while (deadline.Elapsed < TimeSpan.FromSeconds(15))
        {
            token.ThrowIfCancellationRequested();
            if (!QueryServiceStatus(service, out var status))
                throw new Win32Exception();
            if (status.CurrentState == expected)
                return;
            await Task.Delay(250, token).ConfigureAwait(false);
        }
        throw new TimeoutException(Strings.Instances_Pending);
    }

    [GeneratedRegex(@"^\s*(?:""(?<path>[^""]+\.exe)""|(?<path>[^""]+?\.exe))(?=\s|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ServiceExecutable();

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        internal uint Type, CurrentState, AcceptedControls, Win32ExitCode, ServiceExitCode, Checkpoint, WaitHint;
    }

    private sealed class ServiceHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        private ServiceHandle() : base(ownsHandle: true) { }
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ServiceHandle OpenSCManager(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ServiceHandle OpenService(ServiceHandle manager, string name, uint access);

    [DllImport("advapi32.dll", EntryPoint = "StartServiceW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartService(ServiceHandle service, uint count, IntPtr arguments);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ControlService(ServiceHandle service, uint control, out ServiceStatus status);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(ServiceHandle service, out ServiceStatus status);

    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
