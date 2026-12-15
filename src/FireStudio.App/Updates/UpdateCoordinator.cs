using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using Microsoft.Extensions.Logging;

namespace FireStudio.App.Updates;

// Runs a downloaded installer and closes FireStudio so it can replace the files.
public interface IUpdateInstaller
{
    // True when the installer started (FireStudio is closing); false when it could not, e.g. the user declined the
    // administrator prompt.
    bool Launch(string installerPath);
}

public sealed class ProcessUpdateInstaller(ILogger<ProcessUpdateInstaller> logger) : IUpdateInstaller
{
    // Installs silently over the existing install, then starts FireStudio again (see eng/installer/FireStudio.iss).
    private const string Arguments = "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RELAUNCH=1";

    public bool Launch(string installerPath)
    {
        try
        {
            // The shell asks for administrator rights (Program Files) itself.
            Process.Start(new ProcessStartInfo(installerPath, Arguments) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            logger.LogWarning(ex, "Could not start the update installer {Path}", installerPath);
            return false;
        }

        Application.Current.Dispatcher.InvokeAsync(Application.Current.Shutdown);
        return true;
    }
}

// Checks for an update when FireStudio starts and, if the user agrees, installs it.
public sealed class UpdateCoordinator(
    UpdateService updates, IDialogService dialogs, IUpdateInstaller installer, ILogger<UpdateCoordinator> logger)
{
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var manifest = await updates.CheckAsync(cancellationToken);
            if (manifest is null)
                return;

            var message = string.Format(CultureInfo.CurrentCulture, Strings.Update_Message, manifest.Version, updates.CurrentVersion);
            if (manifest.Notes is not null)
                message += Environment.NewLine + Environment.NewLine + manifest.Notes;

            if (dialogs.Choose(Strings.Update_Title, message, new DialogChoice(Strings.Update_Install, DialogChoiceKind.Primary)) != 0)
                return;

            string path;
            try
            {
                path = await updates.DownloadAsync(manifest, cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException)
            {
                logger.LogWarning(ex, "Could not download the update {Version}", manifest.Version);
                Fail(ex.Message);
                return;
            }

            if (!installer.Launch(path))
                Fail(Strings.Update_NotStarted);
        }
        catch (OperationCanceledException)
        {
            // Closed while checking.
        }
    }

    private void Fail(string reason) =>
        dialogs.Choose(
            Strings.Update_FailedTitle,
            string.Format(CultureInfo.CurrentCulture, Strings.Update_FailedMessage, reason),
            new DialogChoice(Strings.Common_Ok, DialogChoiceKind.Primary));
}
